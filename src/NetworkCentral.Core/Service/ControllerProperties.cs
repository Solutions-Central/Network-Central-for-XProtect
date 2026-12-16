using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Text;
using NetworkCentral.Core.Vendors;

namespace NetworkCentral.Core.Service
{
    /// <summary>
    /// A network controller's settings as they are stored on its XProtect item: plain strings. Network Central owns
    /// the recovery and per-camera keys below; every other property is a connection setting for the controller's
    /// manufacturer, and the ones the manufacturer lists as secret are encrypted for the Event Server
    /// (see <see cref="Security.SecretBox"/>).
    /// </summary>
    public sealed class ControllerProperties
    {
        public const string AutoRecovery = "AutoRecovery";
        public const string OfflineDelay = "OfflineDelayMinutes";
        public const string StartWait = "StartWaitMinutes";
        public const string Attempts = "MaxAttempts";
        public const string OutageLimit = "OutageLimit";
        public const string HourlyLimit = "HourlyLimit";
        public const string Devices = "Devices";

        private static readonly HashSet<string> Common = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AutoRecovery, OfflineDelay, StartWait, Attempts, OutageLimit, HourlyLimit, Devices, ControllerSettings.Vendor,
        };

        /// <summary>True for the properties that belong to Network Central rather than to the manufacturer's connection settings.</summary>
        public static bool IsCommon(string key) => Common.Contains(key);

        /// <summary>Settings a new controller starts with.</summary>
        public static void ApplyDefaults(IDictionary<string, string> props)
        {
            RecoveryPolicy p = RecoveryPolicy.Default;
            props[ControllerSettings.Vendor] = NetworkVendors.DefaultId;
            props[AutoRecovery] = Bool(p.Enabled);
            props[OfflineDelay] = Int((int)p.OfflineDelay.TotalMinutes);
            props[StartWait] = Int((int)p.StartWait.TotalMinutes);
            props[Attempts] = Int(p.MaxAttempts);
            props[OutageLimit] = Int(p.OutageLimit);
            props[HourlyLimit] = Int(p.HourlyLimit);
        }

        /// <summary>The manufacturer saved on the item; items saved before Network Central have none and are UniFi.</summary>
        public static string VendorOf(IReadOnlyDictionary<string, string> props) =>
            Get(props, ControllerSettings.Vendor) is string v && v.Trim().Length > 0 ? v.Trim() : NetworkVendors.DefaultId;

        /// <summary>
        /// Builds the service's view of one controller. <paramref name="decrypt"/> turns stored secrets into text;
        /// when it fails, the controller is still listed, with a problem that tells the administrator what to do.
        /// </summary>
        public static ControllerConfig Read(Guid id, string name, IReadOnlyDictionary<string, string> props, Func<string, string> decrypt)
        {
            string vendorId = VendorOf(props);
            INetworkVendor? vendor = NetworkVendors.Find(vendorId);
            string? problem = vendor == null
                ? "This controller's manufacturer (" + vendorId + ") is not supported by the Network Central installed on the Event Server. Update Network Central there."
                : null;

            var values = new List<KeyValuePair<string, string?>>();
            foreach (var p in props)
            {
                if (IsCommon(p.Key)) continue;
                if (vendor != null && vendor.SecretSettings.TryGetValue(p.Key, out string? label))
                {
                    if (string.IsNullOrEmpty(p.Value)) continue;
                    try
                    {
                        values.Add(new KeyValuePair<string, string?>(p.Key, decrypt(p.Value)));
                    }
                    catch (CryptographicException)
                    {
                        problem ??= "The saved " + label + " was encrypted for a different Event Server. Enter it again in the Management Client.";
                    }
                }
                else
                {
                    values.Add(new KeyValuePair<string, string?>(p.Key, p.Value));
                }
            }

            var settings = new ControllerSettings(values);
            problem ??= vendor!.Check(settings);

            return new ControllerConfig
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? settings.AddressText : name,
                Vendor = vendor?.Id ?? vendorId,
                Settings = settings,
                Policy = ReadPolicy(props),
                Devices = ReadDevices(Get(props, Devices)),
                Problem = problem,
            };
        }

        public static RecoveryPolicy ReadPolicy(IReadOnlyDictionary<string, string> props)
        {
            RecoveryPolicy d = RecoveryPolicy.Default;
            return new RecoveryPolicy
            {
                Enabled = Get(props, AutoRecovery) is string e ? e == "true" : d.Enabled,
                OfflineDelay = TimeSpan.FromMinutes(IntOr(props, OfflineDelay, (int)d.OfflineDelay.TotalMinutes)),
                StartWait = TimeSpan.FromMinutes(IntOr(props, StartWait, (int)d.StartWait.TotalMinutes)),
                MaxAttempts = IntOr(props, Attempts, d.MaxAttempts),
                OutageLimit = IntOr(props, OutageLimit, d.OutageLimit),
                HourlyLimit = IntOr(props, HourlyLimit, d.HourlyLimit),
            }.Clamped();
        }

        public static void WritePolicy(IDictionary<string, string> props, RecoveryPolicy policy)
        {
            RecoveryPolicy p = policy.Clamped();
            props[AutoRecovery] = Bool(p.Enabled);
            props[OfflineDelay] = Int((int)p.OfflineDelay.TotalMinutes);
            props[StartWait] = Int((int)p.StartWait.TotalMinutes);
            props[Attempts] = Int(p.MaxAttempts);
            props[OutageLimit] = Int(p.OutageLimit);
            props[HourlyLimit] = Int(p.HourlyLimit);
        }

        /// <summary>Per-hardware choices as JSON: {"hardware id": {"mode": "Off", "switch": "aa:..", "port": 7}}.</summary>
        public static Dictionary<Guid, DeviceSettings> ReadDevices(string? json)
        {
            var result = new Dictionary<Guid, DeviceSettings>();
            if (string.IsNullOrWhiteSpace(json)) return result;
            Json j;
            try
            {
                j = Json.Parse(json!);
            }
            catch (FormatException)
            {
                return result;
            }

            foreach (var p in j.Properties)
            {
                if (!Guid.TryParse(p.Key, out Guid hw)) continue;
                Enum.TryParse(p.Value["mode"].Text, out RecoveryMode mode);
                string? sw = Mac.Normalize(p.Value["switch"].Text);
                int? port = p.Value["port"].Int;
                result[hw] = new DeviceSettings(mode, sw != null && port > 0 ? new ManualPort(sw, port.Value) : null);
            }

            return result;
        }

        public static string WriteDevices(IReadOnlyDictionary<Guid, DeviceSettings> devices)
        {
            Json j = Json.Obj();
            foreach (var d in devices)
            {
                if (d.Value.Mode == RecoveryMode.Default && d.Value.Port == null) continue;
                Json o = Json.Obj().Set("mode", d.Value.Mode.ToString());
                if (d.Value.Port != null) o.Set("switch", d.Value.Port.SwitchMac).Set("port", d.Value.Port.Port);
                j.Set(d.Key.ToString(), o);
            }

            return j.ToString();
        }

        private static string? Get(IReadOnlyDictionary<string, string> props, string key) => props.TryGetValue(key, out string? v) ? v : null;

        private static int IntOr(IReadOnlyDictionary<string, string> props, string key, int fallback) =>
            int.TryParse(Get(props, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

        private static string Int(int v) => v.ToString(CultureInfo.InvariantCulture);

        private static string Bool(bool v) => v ? "true" : "false";
    }
}
