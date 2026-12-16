using System;
using System.Globalization;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;

namespace NetworkCentral.Core.Text
{
    /// <summary>
    /// The words operators see. Labels, buttons and states are Title Case; explanations are plain sentences.
    /// </summary>
    public static class Phrases
    {
        public static string Plural(int n, string word) => n.ToString(CultureInfo.InvariantCulture) + " " + word + (n == 1 ? string.Empty : "s");

        public static string Duration(TimeSpan span) => RecoveryEngine.Duration(span);

        /// <summary>"Just now", "4 minutes ago", "Yesterday at 14:02", "12 Nov at 08:15".</summary>
        public static string Ago(DateTimeOffset when, DateTimeOffset now)
        {
            TimeSpan span = now - when;
            if (span < TimeSpan.FromSeconds(45)) return "Just now";
            if (span < TimeSpan.FromHours(1)) return Plural(Math.Max(1, (int)Math.Round(span.TotalMinutes)), "minute") + " ago";
            DateTime local = when.ToLocalTime().DateTime;
            DateTime today = now.ToLocalTime().Date;
            if (span < TimeSpan.FromHours(6) || local.Date == today) return local.ToString("HH:mm", CultureInfo.CurrentCulture);
            if (local.Date == today.AddDays(-1)) return "Yesterday at " + local.ToString("HH:mm", CultureInfo.CurrentCulture);
            return local.ToString("d MMM", CultureInfo.CurrentCulture) + " at " + local.ToString("HH:mm", CultureInfo.CurrentCulture);
        }

        /// <summary>"In 2 minutes", "Now".</summary>
        public static string Until(DateTimeOffset when, DateTimeOffset now)
        {
            TimeSpan span = when - now;
            if (span <= TimeSpan.FromSeconds(30)) return "now";
            if (span < TimeSpan.FromMinutes(1.5)) return "in about a minute";
            return "in " + Plural((int)Math.Round(span.TotalMinutes), "minute");
        }

        public static string Speed(int? mbps)
        {
            if (mbps == null || mbps <= 0) return "No Link";
            if (mbps.Value >= 1000)
            {
                double g = mbps.Value / 1000.0;
                return (g % 1 == 0 ? g.ToString("0", CultureInfo.InvariantCulture) : g.ToString("0.#", CultureInfo.InvariantCulture)) + " Gbps";
            }

            return mbps.Value.ToString(CultureInfo.InvariantCulture) + " Mbps";
        }

        public static string Watts(double? watts) =>
            watts == null ? string.Empty : watts.Value.ToString(watts.Value >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + " W";

        public static string Poe(PortView p) => p.Poe switch
        {
            PoeState.NotAvailable => "No PoE",
            PoeState.Off => "PoE Off",
            PoeState.Idle => "PoE On, Not Drawing Power",
            PoeState.Delivering => p.PoeWatts != null ? Watts(p.PoeWatts) + (p.PoeStandard != null ? " (" + p.PoeStandard + ")" : string.Empty) : "Delivering Power",
            PoeState.Limited => "Limited by Power Budget",
            _ => "Unknown",
        };

        public static string Uptime(long? seconds)
        {
            if (seconds == null) return string.Empty;
            var span = TimeSpan.FromSeconds(seconds.Value);
            return span.TotalDays >= 1 ? "Up " + Plural((int)span.TotalDays, "Day") : span.TotalHours >= 1 ? "Up " + Plural((int)span.TotalHours, "Hour") : "Up " + Plural((int)Math.Max(1, span.TotalMinutes), "Minute");
        }

        public static string Found(LinkSource source) => source switch
        {
            LinkSource.MacAddress => "MAC Address",
            LinkSource.IpAddress => "IP Address",
            LinkSource.Manual => "Set by Administrator",
            LinkSource.Remembered => "Last Known Port",
            _ => "Not Found",
        };

        /// <summary>The one status word for a camera's pill.</summary>
        public static string Status(DeviceView d)
        {
            if (d.Phase == RecoveryPhase.Failed && d.Health == CameraHealth.Offline) return "Recovery Failed";
            if (d.Phase == RecoveryPhase.Starting && d.Health != CameraHealth.Online) return "Restarting";
            return d.Health switch
            {
                CameraHealth.Online => "Online",
                CameraHealth.Offline => "Offline",
                CameraHealth.Disabled => "Disabled",
                _ => "Unknown",
            };
        }

        /// <summary>One or two sentences on what is happening with a camera that is not simply online.</summary>
        public static string? StatusDetail(DeviceView d, ControllerView? console, DateTimeOffset now)
        {
            if (d.Health == CameraHealth.Disabled) return "Disabled in XProtect.";
            if (d.Health == CameraHealth.Unknown) return "XProtect cannot tell whether this camera is working right now.";
            if (d.Health == CameraHealth.Online) return null;

            string offline = d.OfflineSince != null ? "Offline for " + Duration(now - d.OfflineSince.Value) + "." : "Offline.";
            switch (d.Phase)
            {
                case RecoveryPhase.Failed:
                    return "Still offline after " + Plural(d.Attempts, "power cycle") + ". It needs a visit.";
                case RecoveryPhase.Starting:
                    string when = d.LastCycleAt != null ? Ago(d.LastCycleAt.Value, now).ToLowerInvariant().Replace("just now", "moments ago") : "recently";
                    if (d.LastCycleManual) return "Power cycled " + when + " by an operator. Waiting for it to start.";
                    int max = console?.MaxAttempts ?? 0;
                    return "Power cycled " + when + (max > 0 ? " (attempt " + d.Attempts.ToString(CultureInfo.InvariantCulture) + " of " + max.ToString(CultureInfo.InvariantCulture) + ")" : string.Empty) + ". Waiting for it to start.";
            }

            if (!d.AutoRecovery) return offline + " Automatic recovery is off for this camera.";
            if (d.Blocked != null) return offline + " It will not be power cycled: " + BlockSentence(d.Blocked) + ".";
            if (d.NextActionAt != null) return offline + " Power cycle " + Until(d.NextActionAt.Value, now) + ".";
            return offline;
        }

        /// <summary>"Port Has No PoE" becomes "the port cannot supply power", for use inside a sentence.</summary>
        public static string BlockSentence(string reason) => reason switch
        {
            "Controller Unreachable" => "the network controller is not answering",
            "Camera Is on Wi-Fi" => "the camera is on Wi-Fi",
            "Port Unknown" => "its switch port is not known",
            "Not Found on the Network" => "the network controller does not show where it is connected",
            "Switch Not Found" => "its switch was not found on the network controller",
            "Switch Offline" => "its switch is offline",
            "Port Not Found" => "the port was not found on the switch",
            "Port Feeds Another Switch" => "the port feeds another switch",
            "Port Has No PoE" => "the port cannot supply power",
            "PoE Off on Port" => "PoE is turned off on the port",
            "PoE State Unknown" => "the port's PoE state is unknown",
            "Hourly Limit Reached" => "the hourly limit of automatic power cycles was reached",
            "Daily Limit Reached" => "it was already power cycled the most times allowed in a day; it needs a visit",
            "Auto Recovery Off" => "automatic recovery is off for this camera",
            "Port Shared With Another Device" => "the port also powers another device, which is working",
            _ when reason.StartsWith("Port Shared With ", StringComparison.Ordinal) => "the port also powers " + reason.Substring("Port Shared With ".Length) + ", which is working",
            _ when reason.StartsWith("Many Cameras Offline on ", StringComparison.Ordinal) => "many cameras on " + reason.Substring("Many Cameras Offline on ".Length) + " are offline together",
            _ => reason.ToLowerInvariant(),
        };
    }
}
