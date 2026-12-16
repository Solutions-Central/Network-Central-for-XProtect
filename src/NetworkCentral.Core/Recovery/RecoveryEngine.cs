using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Core.Recovery
{
    /// <summary>
    /// Decides when to power cycle a camera that stopped responding. It holds no I/O: the service feeds it
    /// the current picture on every tick and carries out the commands it returns, so every rule can be tested
    /// with a fake clock.
    ///
    /// A camera that stays offline for the offline delay has its port power cycled; if it has not come back
    /// after the start wait, it is tried again, up to the attempt limit, then reported as failed and left
    /// alone until it responds again. Nothing is power cycled when the port is unknown, is not powered, feeds
    /// another switch, also powers a working device, when the switch or UniFi console is down, when many
    /// cameras on one switch or recorder are down together, or when the hourly limit is reached.
    /// </summary>
    public sealed class RecoveryEngine
    {
        /// <summary>A camera must be offline this long before "Stopped Responding" is logged, so brief blips stay quiet.</summary>
        public static readonly TimeSpan LogAfter = TimeSpan.FromSeconds(30);

        /// <summary>Cameras that go offline within this time of each other count as going offline together.</summary>
        public static readonly TimeSpan TogetherWindow = TimeSpan.FromMinutes(2);

        /// <summary>
        /// XProtect's states arrive every 15 seconds, so right after a power cycle "Online" may still be the old
        /// state from before the power went off. It is believed only after this long.
        /// </summary>
        public static readonly TimeSpan TrustOnlineAfter = TimeSpan.FromSeconds(45);

        /// <summary>
        /// How long a switch outage keeps every camera on it alone. After that, if most of the switch's cameras
        /// are back, the ones still offline are treated one by one: they are often the ones a power cycle fixes.
        /// </summary>
        public static readonly TimeSpan OutageHold = TimeSpan.FromMinutes(20);

        /// <summary>A camera gets at most this many times its attempt limit in automatic power cycles per day.</summary>
        public const int DailyEpisodes = 3;

        private readonly Dictionary<Guid, Track> _tracks = new Dictionary<Guid, Track>();
        private readonly List<(Guid Controller, DateTimeOffset At)> _autoCycles = new List<(Guid, DateTimeOffset)>();
        private readonly Dictionary<Guid, List<DateTimeOffset>> _cyclesByHardware = new Dictionary<Guid, List<DateTimeOffset>>();
        private readonly Dictionary<string, DateTimeOffset> _outageSince = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly object _lock = new object();

        public RecoveryResult Evaluate(DateTimeOffset now, IReadOnlyList<RecoveryInput> inputs)
        {
            var result = new RecoveryResult();
            lock (_lock)
            {
                _autoCycles.RemoveAll(c => now - c.At > TimeSpan.FromHours(1));
                foreach (List<DateTimeOffset> list in _cyclesByHardware.Values) list.RemoveAll(at => now - at > TimeSpan.FromDays(1));
                Dictionary<string, string> outageBySwitch = FindOutages(now, inputs, result);

                foreach (RecoveryInput input in inputs)
                {
                    Step(now, input, outageBySwitch, result);
                }

                // Forget hardware that is gone.
                var present = new HashSet<Guid>(inputs.Select(i => i.Hardware.Id));
                foreach (Guid id in _tracks.Keys.Where(k => !present.Contains(k)).ToList()) _tracks.Remove(id);
                foreach (Guid id in _cyclesByHardware.Keys.Where(k => !present.Contains(k) || _cyclesByHardware[k].Count == 0).ToList()) _cyclesByHardware.Remove(id);
            }

            return result;
        }

        /// <summary>
        /// What the engine knows, for the Event Server to save and give back after a restart: which cameras were
        /// responding, every camera that is offline (since when, attempts, whether recovery gave up) and the power
        /// cycles that count against the hourly and daily limits. Without it, a restart made every offline camera look
        /// as if it had just gone offline, all together.
        /// </summary>
        public Json ExportMemory()
        {
            lock (_lock)
            {
                var working = Json.Arr();
                var tracks = Json.Obj();
                foreach (var pair in _tracks.OrderBy(p => p.Key))
                {
                    Track t = pair.Value;
                    if (t.Phase == RecoveryPhase.Online)
                    {
                        if (t.SeenWorking) working.Add(Json.Str(pair.Key.ToString()));
                        continue;
                    }

                    tracks.Set(pair.Key.ToString(), Json.Obj()
                        .Set("phase", t.Phase.ToString())
                        .Set("since", Time(t.OfflineSince))
                        .Set("attempts", t.Attempts)
                        .Set("lastCycle", t.LastCycleAt == null ? null : Time(t.LastCycleAt.Value))
                        .Set("manual", t.LastCycleManual)
                        .Set("logged", t.Logged)
                        .Set("unknown", t.StartUnknown));
                }

                var cycles = Json.Obj();
                foreach (var pair in _cyclesByHardware.Where(c => c.Value.Count > 0).OrderBy(c => c.Key))
                {
                    var list = Json.Arr();
                    foreach (DateTimeOffset at in pair.Value) list.Add(Json.Str(Time(at)));
                    cycles.Set(pair.Key.ToString(), list);
                }

                var auto = Json.Arr();
                foreach (var c in _autoCycles) auto.Add(Json.Obj().Set("controller", c.Controller.ToString()).Set("at", Time(c.At)));

                return Json.Obj().Set("working", working).Set("tracks", tracks).Set("cycles", cycles).Set("auto", auto);
            }
        }

        /// <summary>Takes back what <see cref="ExportMemory"/> saved. Anything unreadable is skipped; limits older than they count are dropped.</summary>
        public void ImportMemory(Json memory, DateTimeOffset now)
        {
            lock (_lock)
            {
                foreach (Json w in memory["working"].Items)
                {
                    if (Guid.TryParse(w.Text, out Guid id)) TrackOf(id).SeenWorking = true;
                }

                foreach (var pair in memory["tracks"].Properties)
                {
                    Json j = pair.Value;
                    if (!Guid.TryParse(pair.Key, out Guid id) || !Enum.TryParse(j["phase"].Text, out RecoveryPhase phase) || phase == RecoveryPhase.Online) continue;
                    if (!TryTime(j["since"].Text, out DateTimeOffset since)) continue;
                    Track t = TrackOf(id);
                    t.Phase = phase;
                    t.OfflineSince = since;
                    t.Attempts = Math.Max(0, j["attempts"].Int ?? 0);
                    t.LastCycleAt = TryTime(j["lastCycle"].Text, out DateTimeOffset last) ? last : (DateTimeOffset?)null;
                    t.LastCycleManual = j["manual"].Bool == true;
                    t.Logged = j["logged"].Bool == true;
                    t.StartUnknown = j["unknown"].Bool == true;
                    t.SeenWorking = !t.StartUnknown;
                }

                foreach (var pair in memory["cycles"].Properties)
                {
                    if (!Guid.TryParse(pair.Key, out Guid id)) continue;
                    var list = pair.Value.Items.Select(i => TryTime(i.Text, out DateTimeOffset at) ? at : (DateTimeOffset?)null)
                        .Where(at => at != null && now - at.Value <= TimeSpan.FromDays(1)).Select(at => at!.Value).ToList();
                    if (list.Count > 0) _cyclesByHardware[id] = list;
                }

                foreach (Json c in memory["auto"].Items)
                {
                    if (Guid.TryParse(c["controller"].Text, out Guid controller) && TryTime(c["at"].Text, out DateTimeOffset at) && now - at <= TimeSpan.FromHours(1))
                    {
                        _autoCycles.Add((controller, at));
                    }
                }
            }
        }

        private static string Time(DateTimeOffset at) => at.ToString("o", CultureInfo.InvariantCulture);

        private static bool TryTime(string? text, out DateTimeOffset at) =>
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at);

        /// <summary>An operator power cycled the port. Automatic attempts wait for the camera to start first.</summary>
        public void RecordManualCycle(Guid hardwareId, DateTimeOffset now)
        {
            lock (_lock)
            {
                Track t = TrackOf(hardwareId);
                if (t.Phase == RecoveryPhase.Online) t.OfflineSince = now;
                t.Phase = RecoveryPhase.Starting;
                t.LastCycleAt = now;
                t.LastCycleManual = true;
                t.Waiting = null;
            }
        }

        /// <summary>The power cycle the engine asked for could not be carried out. It still counts as an attempt.</summary>
        public void RecordCycleFailed(Guid hardwareId, DateTimeOffset now)
        {
            lock (_lock)
            {
                if (_tracks.TryGetValue(hardwareId, out Track? t)) t.LastCycleAt = now;
            }
        }

        public RecoveryStatus StatusOf(Guid hardwareId)
        {
            lock (_lock)
            {
                if (!_tracks.TryGetValue(hardwareId, out Track? t)) return RecoveryStatus.Online;
                return new RecoveryStatus
                {
                    Phase = t.Phase,
                    OfflineSince = t.Phase == RecoveryPhase.Online ? null : t.OfflineSince,
                    Attempts = t.Attempts,
                    LastCycleAt = t.LastCycleAt,
                    LastCycleManual = t.LastCycleManual,
                    NextActionAt = t.NextActionAt,
                    Blocked = t.Phase == RecoveryPhase.Online ? null : t.Blocked,
                    AutoEnabled = t.AutoEnabled,
                };
            }
        }

        private int CyclesToday(Guid hardwareId) => _cyclesByHardware.TryGetValue(hardwareId, out List<DateTimeOffset>? list) ? list.Count : 0;

        public int AutoCyclesInLastHour(Guid controllerId)
        {
            lock (_lock) return _autoCycles.Count(c => c.Controller == controllerId);
        }

        private Track TrackOf(Guid id)
        {
            if (!_tracks.TryGetValue(id, out Track? t))
            {
                t = new Track();
                _tracks[id] = t;
            }

            return t;
        }

        private void Step(DateTimeOffset now, RecoveryInput input, Dictionary<string, string> outages, RecoveryResult result)
        {
            Guid id = input.Hardware.Id;
            Track t = TrackOf(id);
            RecoveryPolicy policy = input.Policy.Clamped();
            t.AutoEnabled = input.AutoEnabled;

            switch (input.Health)
            {
                case CameraHealth.Online:
                    if (t.Phase == RecoveryPhase.Starting && t.LastCycleAt != null && now - t.LastCycleAt.Value < TrustOnlineAfter)
                    {
                        // Probably the state from before the power went off; wait for a fresh one.
                        return;
                    }

                    if (t.Phase == RecoveryPhase.Starting || t.Phase == RecoveryPhase.Failed)
                    {
                        if (t.LastCycleAt != null)
                        {
                            result.Notices.Add(new RecoveryNotice(NoticeKind.Recovered, id, RecoveredDetail(input, t, now))
                            {
                                Attempts = t.Attempts,
                                AfterManualCycle = t.LastCycleManual,
                            });
                        }
                    }
                    else if (t.Phase == RecoveryPhase.Offline && t.Logged)
                    {
                        result.Notices.Add(new RecoveryNotice(NoticeKind.RespondingAgain, id, "Responding again after " + Duration(now - t.OfflineSince) + " without a power cycle."));
                    }

                    t.Reset();
                    t.SeenWorking = true;
                    return;

                case CameraHealth.Disabled:
                    t.Reset();
                    return;

                case CameraHealth.Unknown:
                    // XProtect cannot tell; do nothing and keep the clock where it is.
                    return;
            }

            // Offline.
            if (t.Phase == RecoveryPhase.Online)
            {
                t.Phase = RecoveryPhase.Offline;
                t.OfflineSince = now;
                t.StartUnknown = !t.SeenWorking;
                t.Attempts = 0;
                t.LastCycleAt = null;
                t.LastCycleManual = false;
            }

            if (!t.Logged && now - t.OfflineSince >= LogAfter)
            {
                t.Logged = true;
                result.Notices.Add(new RecoveryNotice(NoticeKind.StoppedResponding, id, StoppedDetail(input)));
            }

            t.Blocked = BlockReason(input, outages);

            switch (t.Phase)
            {
                case RecoveryPhase.Offline:
                    t.NextActionAt = t.OfflineSince + policy.OfflineDelay;
                    if (now >= t.NextActionAt) TryCycle(now, input, t, result);
                    break;

                case RecoveryPhase.Starting:
                    t.NextActionAt = t.LastCycleAt + policy.StartWait;
                    if (now < t.NextActionAt) break;
                    if (t.Attempts >= policy.MaxAttempts && !t.LastCycleManual)
                    {
                        t.Phase = RecoveryPhase.Failed;
                        t.NextActionAt = null;
                        result.Notices.Add(new RecoveryNotice(NoticeKind.GaveUp, id,
                            "Still offline after " + Plural(t.Attempts, "power cycle") + ". It needs a visit." + PortText(input))
                        { Attempts = t.Attempts });
                        break;
                    }

                    if (t.Attempts >= policy.MaxAttempts)
                    {
                        // The last cycle was manual and the automatic attempts are used up.
                        t.Phase = RecoveryPhase.Failed;
                        t.NextActionAt = null;
                        break;
                    }

                    TryCycle(now, input, t, result);
                    break;

                case RecoveryPhase.Failed:
                    t.NextActionAt = null;
                    break;
            }
        }

        private void TryCycle(DateTimeOffset now, RecoveryInput input, Track t, RecoveryResult result)
        {
            string? blocked = t.Blocked;
            if (blocked == null && input.AutoEnabled && _autoCycles.Count(c => c.Controller == input.ControllerId) >= input.Policy.Clamped().HourlyLimit)
            {
                blocked = "Hourly Limit Reached";
                t.Blocked = blocked;
            }

            if (blocked == null && input.AutoEnabled && CyclesToday(input.Hardware.Id) >= input.Policy.Clamped().MaxAttempts * DailyEpisodes)
            {
                // A camera that keeps failing again after each power cycle needs a person, not more power cycles.
                blocked = "Daily Limit Reached";
                t.Blocked = blocked;
            }

            if (!input.AutoEnabled)
            {
                t.Blocked = "Auto Recovery Off";
                return;
            }

            if (blocked != null)
            {
                if (t.Waiting != blocked)
                {
                    t.Waiting = blocked;
                    result.Notices.Add(new RecoveryNotice(NoticeKind.Waiting, input.Hardware.Id, "Not power cycled: " + Text.Phrases.BlockSentence(blocked) + "."));
                }

                return;
            }

            t.Waiting = null;
            t.Attempts++;
            t.Phase = RecoveryPhase.Starting;
            t.LastCycleAt = now;
            t.LastCycleManual = false;
            t.NextActionAt = now + input.Policy.Clamped().StartWait;
            _autoCycles.Add((input.ControllerId, now));
            if (!_cyclesByHardware.TryGetValue(input.Hardware.Id, out List<DateTimeOffset>? mine)) _cyclesByHardware[input.Hardware.Id] = mine = new List<DateTimeOffset>();
            mine.Add(now);
            result.Commands.Add(new PowerCycleCommand(input.ControllerId, input.Hardware.Id, input.Link.SwitchMac!, input.Link.Port!.Value, t.Attempts));
        }

        /// <summary>Why this hardware cannot be power cycled automatically, or null. Title Case, for a status line.</summary>
        public static string? BlockReason(RecoveryInput input, IReadOnlyDictionary<string, string>? outages = null)
        {
            if (!input.ControllerReachable) return "Controller Unreachable";
            if (input.Link.Wireless) return "Camera Is on Wi-Fi";
            if (!input.Link.HasPort) return input.Link.SwitchMac != null ? "Port Unknown" : "Not Found on the Network";
            if (input.Switch == null) return "Switch Not Found";
            if (!input.Switch.Online) return "Switch Offline";
            NetworkPort? port = input.Port;
            if (port == null) return "Port Not Found";
            if (port.IsUplink || port.DownstreamDeviceName != null) return "Port Feeds Another Switch";
            switch (port.Poe)
            {
                case PoeState.NotAvailable: return "Port Has No PoE";
                case PoeState.Off: return "PoE Off on Port";
                case PoeState.Unknown: return "PoE State Unknown";
            }

            if (input.SharedWithOnline.Count > 0) return "Port Shared With " + input.SharedWithOnline[0];
            if (outages != null && outages.TryGetValue(input.Link.SwitchMac!, out string? outage)) return outage;
            if (outages != null && outages.TryGetValue("rs:" + input.Hardware.RecordingServerId.ToString(), out string? rsOutage)) return rsOutage;
            return null;
        }

        /// <summary>
        /// Finds switches (and recorders) with many cameras that went down together. A power cycle would not fix
        /// those and could make a bad moment worse, so they are left alone and reported once.
        ///
        /// "Together" means within <see cref="TogetherWindow"/> of each other: cameras that died one by one over
        /// the day are separate problems, and so are cameras the engine already gave up on.
        /// </summary>
        private Dictionary<string, string> FindOutages(DateTimeOffset now, IReadOnlyList<RecoveryInput> inputs, RecoveryResult result)
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            var active = new HashSet<string>(StringComparer.Ordinal);
            // Only cameras whose going offline was seen count: one already offline when first seen (after a restart
            // with nothing remembered, or on the first start) went down at an unknown time, and a group of those is
            // not evidence that anything failed together.
            var offline = inputs
                .Where(i => i.Health == CameraHealth.Offline)
                .Select(i => (Input: i, Track: _tracks.TryGetValue(i.Hardware.Id, out Track? t) ? t : null))
                .Where(x => x.Track != null && !x.Track.StartUnknown && (x.Track.Phase != RecoveryPhase.Online || x.Track.SeenWorking))
                .Where(x => x.Track!.Phase != RecoveryPhase.Failed)
                .Select(x => (x.Input, Since: x.Track!.Phase != RecoveryPhase.Online ? x.Track.OfflineSince : now))
                .ToList();
            var working = inputs.Where(i => i.Health != CameraHealth.Disabled).ToList();

            foreach (var g in offline.Where(x => x.Input.Link.SwitchMac != null).GroupBy(x => x.Input.Link.SwitchMac!))
            {
                int limit = g.First().Input.Policy.Clamped().OutageLimit;
                int together = LargestCluster(g.Select(x => x.Since));
                if (together < limit) continue;
                active.Add(g.Key);
                string name = g.First().Input.Switch?.Name ?? g.Key;
                if (!_outageSince.TryGetValue(g.Key, out DateTimeOffset since))
                {
                    _outageSince[g.Key] = since = now;
                    result.Notices.Add(new RecoveryNotice(NoticeKind.Outage, null,
                        together.ToString(CultureInfo.InvariantCulture) + " cameras on " + name + " went offline together. That points to the switch or its uplink, so none of them is power cycled.")
                    { SwitchMac = g.Key });
                }

                int onSwitch = working.Count(i => i.Link.SwitchMac == g.Key);
                bool young = now - since < OutageHold;
                bool most = g.Count() * 2 >= onSwitch;
                if (young || most) found[g.Key] = "Many Cameras Offline on " + name;
            }

            // Most of one recording server's cameras down together, across several switches: the recorder side is the problem.
            var perRecorder = working.GroupBy(i => i.Hardware.RecordingServerId).ToDictionary(g => g.Key, g => g.Count());
            foreach (var g in offline.GroupBy(x => x.Input.Hardware.RecordingServerId))
            {
                int limit = g.First().Input.Policy.Clamped().OutageLimit;
                int switches = g.Select(x => x.Input.Link.SwitchMac).Where(m => m != null).Distinct().Count();
                int together = LargestCluster(g.Select(x => x.Since));
                int total = perRecorder.TryGetValue(g.Key, out int n) ? n : together;
                if (together < limit || switches < 2 || together * 2 < total) continue;
                string key = "rs:" + g.Key.ToString();
                active.Add(key);
                string name = g.First().Input.Hardware.RecordingServerName;
                found[key] = "Many Cameras Offline on " + (string.IsNullOrEmpty(name) ? "Recorder" : name);
                if (!_outageSince.ContainsKey(key))
                {
                    _outageSince[key] = now;
                    result.Notices.Add(new RecoveryNotice(NoticeKind.Outage, null,
                        together.ToString(CultureInfo.InvariantCulture) + " cameras recorded by " + (string.IsNullOrEmpty(name) ? "one recording server" : name)
                        + " went offline together across " + switches.ToString(CultureInfo.InvariantCulture) + " switches. That points to the recorder or its network, so none of them is power cycled.")
                    {
                        AnySwitchMac = g.Select(x => x.Input.Link.SwitchMac).Where(m => m != null).GroupBy(m => m).OrderByDescending(m => m.Count()).First().Key,
                    });
                }
            }

            foreach (string key in _outageSince.Keys.Where(k => !active.Contains(k)).ToList()) _outageSince.Remove(key);
            return found;
        }
        /// <summary>The most offline-since times that fall inside one <see cref="TogetherWindow"/>.</summary>
        private static int LargestCluster(IEnumerable<DateTimeOffset> times)
        {
            var sorted = times.OrderBy(t => t).ToList();
            int best = 0;
            for (int i = 0, j = 0; i < sorted.Count; i++)
            {
                while (sorted[i] - sorted[j] > TogetherWindow) j++;
                best = Math.Max(best, i - j + 1);
            }

            return best;
        }

        private static string StoppedDetail(RecoveryInput input)
        {
            string text = "Stopped responding to XProtect.";
            if (input.Link.HasPort && input.Port != null)
            {
                text += input.Port.Link == LinkState.Down ? " The switch port shows no link." : " The switch port still shows a link.";
            }

            return text;
        }

        private static string RecoveredDetail(RecoveryInput input, Track t, DateTimeOffset now)
        {
            string how = t.LastCycleManual ? "a manual power cycle" : Plural(t.Attempts, "automatic power cycle");
            return "Responding again after " + how + ". Offline for " + Duration(now - t.OfflineSince) + ".";
        }

        private static string PortText(RecoveryInput input) =>
            input.Switch != null && input.Link.Port != null
                ? " Port " + input.Link.Port.Value.ToString(CultureInfo.InvariantCulture) + " on " + input.Switch.Name + "."
                : string.Empty;

        public static string Duration(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            if (span.TotalMinutes < 1) return Plural((int)span.TotalSeconds, "second");
            if (span.TotalHours < 1) return Plural((int)span.TotalMinutes, "minute");
            if (span.TotalDays < 1)
            {
                int h = (int)span.TotalHours, m = span.Minutes;
                return m == 0 ? Plural(h, "hour") : Plural(h, "hour") + " " + Plural(m, "minute");
            }

            return Plural((int)span.TotalDays, "day");
        }

        private static string Plural(int n, string word) => n.ToString(CultureInfo.InvariantCulture) + " " + word + (n == 1 ? string.Empty : "s");

        private sealed class Track
        {
            public RecoveryPhase Phase;
            public DateTimeOffset OfflineSince;
            public int Attempts;
            public DateTimeOffset? LastCycleAt;
            public bool LastCycleManual;
            public DateTimeOffset? NextActionAt;
            public string? Blocked;
            public string? Waiting;
            public bool Logged;
            public bool AutoEnabled = true;

            /// <summary>Seen responding since the engine started, or remembered as responding before a restart.</summary>
            public bool SeenWorking;

            /// <summary>
            /// Offline the first time it was seen, with nothing remembered about it: when it went offline is unknown,
            /// so it cannot be said to have gone offline together with anything.
            /// </summary>
            public bool StartUnknown;

            public void Reset()
            {
                Phase = RecoveryPhase.Online;
                StartUnknown = false;
                Attempts = 0;
                LastCycleAt = null;
                LastCycleManual = false;
                NextActionAt = null;
                Blocked = null;
                Waiting = null;
                Logged = false;
            }
        }
    }
}
