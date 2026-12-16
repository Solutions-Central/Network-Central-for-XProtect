using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Core.Activity
{
    public enum ActivityKind
    {
        /// <summary>An operator power cycled a port.</summary>
        PowerCycle,

        /// <summary>The plugin power cycled a port on its own.</summary>
        AutoPowerCycle,

        PowerCycleFailed,
        Recovered,
        RecoveryFailed,
        NotPowerCycled,
        StoppedResponding,
        RespondingAgain,
        SwitchOffline,
        SwitchOnline,
        ManyOffline,
        ControllerUnreachable,
        ControllerConnected,
    }

    public sealed record ActivityEntry
    {
        public long Id { get; init; }

        public DateTimeOffset At { get; init; }

        public ActivityKind Kind { get; init; }

        /// <summary>What happened, Title Case ("Power Cycled", "Recovery Failed").</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>The camera, switch or console it happened to.</summary>
        public string Subject { get; init; } = string.Empty;

        /// <summary>One or two plain sentences.</summary>
        public string Detail { get; init; } = string.Empty;

        public Guid? HardwareId { get; init; }

        public string? SwitchName { get; init; }

        public int? Port { get; init; }

        /// <summary>Who did it: an XProtect user name, or null when the plugin did it on its own.</summary>
        public string? User { get; init; }

        public bool IsProblem => Kind == ActivityKind.RecoveryFailed || Kind == ActivityKind.PowerCycleFailed || Kind == ActivityKind.SwitchOffline
            || Kind == ActivityKind.ManyOffline || Kind == ActivityKind.ControllerUnreachable;

        public Json ToJson() => Json.Obj()
            .Set("id", Id)
            .Set("at", At.ToString("o", CultureInfo.InvariantCulture))
            .Set("kind", Kind.ToString())
            .Set("title", Title)
            .Set("subject", Subject)
            .Set("detail", Detail)
            .Set("hw", HardwareId?.ToString())
            .Set("switch", SwitchName)
            .Set("port", Port)
            .Set("user", User);

        public static ActivityEntry? FromJson(Json j)
        {
            if (!DateTimeOffset.TryParse(j["at"].Text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at)) return null;
            // Entries written before the rename to Network Central said "Console" where they now say "Controller".
            string? kindText = j["kind"].Text?.Replace("ConsoleConnected", "ControllerConnected").Replace("ConsoleUnreachable", "ControllerUnreachable");
            if (!Enum.TryParse(kindText, out ActivityKind kind)) return null;
            return new ActivityEntry
            {
                Id = j["id"].Long ?? 0,
                At = at,
                Kind = kind,
                Title = j["title"].Text ?? string.Empty,
                Subject = j["subject"].Text ?? string.Empty,
                Detail = j["detail"].Text ?? string.Empty,
                HardwareId = Guid.TryParse(j["hw"].Text, out Guid hw) ? hw : (Guid?)null,
                SwitchName = j["switch"].Text,
                Port = j["port"].Int,
                User = j["user"].Text,
            };
        }
    }

    /// <summary>
    /// The plugin's own history: every power cycle, who asked for it and how it ended. Kept in memory for the
    /// screens and appended to a file on the Event Server so it survives restarts.
    /// </summary>
    public sealed class ActivityLog
    {
        public const int Capacity = 2000;
        private const long MaxFileBytes = 2 * 1024 * 1024;

        private readonly LinkedList<ActivityEntry> _entries = new LinkedList<ActivityEntry>();
        private readonly string? _file;
        private readonly object _lock = new object();
        private long _nextId = 1;

        /// <param name="file">Where to keep the log, or null to keep it in memory only.</param>
        public ActivityLog(string? file = null)
        {
            _file = file;
            if (_file != null) Load();
        }

        public event EventHandler<ActivityEntry>? Added;

        public ActivityEntry Add(ActivityEntry entry)
        {
            ActivityEntry stored;
            lock (_lock)
            {
                stored = entry with { Id = _nextId++ };
                _entries.AddFirst(stored);
                while (_entries.Count > Capacity) _entries.RemoveLast();
                Append(stored);
            }

            Added?.Invoke(this, stored);
            return stored;
        }

        public IReadOnlyList<ActivityEntry> Recent(int count)
        {
            lock (_lock) return _entries.Take(count).ToList();
        }

        public IReadOnlyList<ActivityEntry> ForHardware(Guid hardwareId, int count)
        {
            lock (_lock) return _entries.Where(e => e.HardwareId == hardwareId).Take(count).ToList();
        }

        private void Load()
        {
            try
            {
                foreach (string path in new[] { _file + ".1", _file! })
                {
                    if (!File.Exists(path)) continue;
                    foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        ActivityEntry? e;
                        try
                        {
                            e = ActivityEntry.FromJson(Json.Parse(line));
                        }
                        catch (FormatException)
                        {
                            continue;
                        }

                        if (e == null) continue;
                        _entries.AddFirst(e);
                        _nextId = Math.Max(_nextId, e.Id + 1);
                    }
                }

                while (_entries.Count > Capacity) _entries.RemoveLast();
            }
            catch (IOException)
            {
                // A damaged or locked log must not stop the plugin; history starts fresh in memory.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private void Append(ActivityEntry entry)
        {
            if (_file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var info = new FileInfo(_file);
                if (info.Exists && info.Length > MaxFileBytes)
                {
                    string old = _file + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(_file, old);
                }

                File.AppendAllText(_file, entry.ToJson().ToString() + "\n", Encoding.UTF8);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
