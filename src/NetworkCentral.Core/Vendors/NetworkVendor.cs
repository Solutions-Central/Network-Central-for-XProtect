using System;
using System.Collections.Generic;
using System.Linq;
using NetworkCentral.Core.Network;

namespace NetworkCentral.Core.Vendors
{
    /// <summary>
    /// One manufacturer's network equipment: how to reach its controller (or a switch that manages itself), read
    /// switches, ports, PoE and clients from it, and power cycle a port. Everything else in Network Central (camera
    /// to port matching, automatic recovery, the Smart Client screens, XProtect events) works the same for every
    /// manufacturer, from the <see cref="NetworkSnapshot"/> the source returns.
    /// <para>
    /// To add a manufacturer: a project <c>NetworkCentral.Vendors.&lt;Name&gt;</c> with a class that implements this
    /// interface, registered in <c>NetworkCentral.Plugin/Vendors/VendorCatalog.cs</c> together with the
    /// Management Client panel for its connection settings. See docs/Adding-a-Manufacturer.md.
    /// </para>
    /// </summary>
    public interface INetworkVendor
    {
        /// <summary>
        /// Stored on every controller item in XProtect (property <see cref="ControllerSettings.Vendor"/>). Lower case,
        /// never changed once released, or saved controllers would no longer find their manufacturer.
        /// </summary>
        string Id { get; }

        /// <summary>Shown in the Management Client's Manufacturer list, for example "Ubiquiti UniFi".</summary>
        string Name { get; }

        /// <summary>What this manufacturer calls the thing an administrator adds, in a sentence: "UniFi console".</summary>
        string ControllerNoun { get; }

        /// <summary>
        /// Settings stored encrypted for the Event Server (API keys, passwords), with how to name each one to an
        /// administrator: <c>{ "ApiKey": "API key" }</c>. Only the Event Server can read them back.
        /// </summary>
        IReadOnlyDictionary<string, string> SecretSettings { get; }

        /// <summary>Why the settings cannot be used, written for an administrator, or null when they look complete.</summary>
        string? Check(ControllerSettings settings);

        /// <summary>
        /// Opens a source for the controller. Network Central calls it once and again only when a connection
        /// setting changes, and disposes the old source. It must not block: connect lazily in
        /// <see cref="INetworkSource.ReadAsync"/>.
        /// </summary>
        INetworkSource Connect(ControllerSettings settings);
    }

    /// <summary>A controller's connection settings as saved in XProtect, with secrets already decrypted.</summary>
    public sealed class ControllerSettings
    {
        /// <summary>Which manufacturer the controller is (<see cref="INetworkVendor.Id"/>). Missing on items saved before Network Central: those are UniFi.</summary>
        public const string Vendor = "Vendor";

        /// <summary>Host name or IP address, optionally with a port. Every manufacturer has one; it is shown on the Overview.</summary>
        public const string Address = "Address";

        private readonly Dictionary<string, string> _values;

        public ControllerSettings(IEnumerable<KeyValuePair<string, string?>> values)
        {
            _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in values)
            {
                if (v.Value != null) _values[v.Key] = v.Value;
            }
        }

        public static ControllerSettings Empty { get; } = new ControllerSettings(Array.Empty<KeyValuePair<string, string?>>());

        /// <summary>The value, or null when it is not set.</summary>
        public string? this[string key] => _values.TryGetValue(key, out string? v) ? v : null;

        public string AddressText => this[Address] ?? string.Empty;

        public bool Has(string key) => !string.IsNullOrWhiteSpace(this[key]);

        /// <summary>A string that changes whenever any setting changes, so the connection is rebuilt only then.</summary>
        public string Fingerprint() =>
            string.Join("\u001f", _values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => v.Key + "=" + v.Value));
    }

    /// <summary>The manufacturers this installation knows. The plugin registers them when it loads.</summary>
    public static class NetworkVendors
    {
        /// <summary>Controllers saved before Network Central supported more than one manufacturer have no Vendor property: they are UniFi.</summary>
        public const string DefaultId = "unifi";

        private static readonly object Gate = new object();
        private static List<INetworkVendor> _all = new List<INetworkVendor>();

        public static IReadOnlyList<INetworkVendor> All
        {
            get
            {
                lock (Gate) return _all;
            }
        }

        /// <summary>Adds a manufacturer, or replaces the one with the same id.</summary>
        public static void Register(INetworkVendor vendor)
        {
            if (vendor == null) throw new ArgumentNullException(nameof(vendor));
            lock (Gate)
            {
                var list = _all.Where(v => !string.Equals(v.Id, vendor.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                list.Add(vendor);
                _all = list;
            }
        }

        /// <summary>The manufacturer with this id (empty means <see cref="DefaultId"/>), or null when it is not installed.</summary>
        public static INetworkVendor? Find(string? id)
        {
            string key = string.IsNullOrWhiteSpace(id) ? DefaultId : id!.Trim();
            return All.FirstOrDefault(v => string.Equals(v.Id, key, StringComparison.OrdinalIgnoreCase));
        }
    }
}
