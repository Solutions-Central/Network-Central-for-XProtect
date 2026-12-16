using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.Login;
using VideoOS.Platform.Util;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Ui.ViewModels;

namespace NetworkCentral.Plugin.Client
{
    /// <summary>
    /// Whether the signed-in user may power cycle, per UniFi console, from the role permission an
    /// administrator grants in the Management Client (Roles, UniFi Network, Power Cycle Ports).
    /// </summary>
    internal static class Permissions
    {
        private static readonly object Gate = new object();
        private static Dictionary<Guid, bool> _allowed = new Dictionary<Guid, bool>();
        private static bool _mayArrange;
        private static DateTime _checkedAt = DateTime.MinValue;

        public static bool MayPowerCycle(Guid? consoleId)
        {
            Refresh();
            lock (Gate)
            {
                if (consoleId == null) return _allowed.Values.Any(v => v);
                return _allowed.TryGetValue(consoleId.Value, out bool ok) && ok;
            }
        }

        public static bool MayPowerCycleAny => MayPowerCycle(null);

        /// <summary>Arranging the switches changes the order everyone sees, so it takes the Edit permission.</summary>
        public static bool MayArrange
        {
            get
            {
                Refresh();
                lock (Gate) return _mayArrange;
            }
        }

        /// <summary>The XProtect user name, for the activity log.</summary>
        public static string UserName
        {
            get
            {
                try
                {
                    LoginSettings? login = LoginSettingsCache.GetLoginSettings(EnvironmentManager.Instance.MasterSite);
                    string? name = login?.FullyQualifiedUserName;
                    if (string.IsNullOrEmpty(name)) name = login?.UserName;
                    if (!string.IsNullOrEmpty(name)) return name!;
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(UserName), ex);
                }

                return Environment.UserDomainName + "\\" + Environment.UserName;
            }
        }

        private static void Refresh()
        {
            if (DateTime.UtcNow - _checkedAt < TimeSpan.FromMinutes(1)) return;
            var allowed = new Dictionary<Guid, bool>();
            bool arrange = false;
            try
            {
                foreach (Item item in Configuration.Instance.GetItemConfigurations(Ids.Plugin, null, Ids.ControllerKind) ?? new List<Item>())
                {
                    bool ok;
                    try
                    {
                        SecurityAccess.CheckPermission(item, Ids.ActionPowerCycle);
                        ok = true;
                    }
                    catch (Exception)
                    {
                        ok = false;
                    }

                    allowed[item.FQID.ObjectId] = ok;
                    try
                    {
                        SecurityAccess.CheckPermission(item, Ids.ActionWrite);
                        arrange = true;
                    }
                    catch (Exception)
                    {
                        // Not allowed on this console.
                    }
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Permissions), ex);
            }

            lock (Gate)
            {
                _allowed = allowed;
                _mayArrange = arrange;
                _checkedAt = DateTime.UtcNow;
            }
        }
    }

    /// <summary>What the Network screens ask for, carried to the Event Server.</summary>
    internal sealed class ClientActions : INetworkActions
    {
        public bool MayPowerCycle => Permissions.MayPowerCycleAny;

        public bool MayArrange => Permissions.MayArrange;

        public Task<bool> SaveSwitchOrderAsync(IReadOnlyList<string> macs) =>
            ClientLink.Instance.SaveSwitchOrderAsync(new SwitchOrderRequest { Macs = macs, User = Permissions.UserName }, TimeSpan.FromSeconds(20));

        public async Task<PowerCycleReply> PowerCycleAsync(PowerCycleRequest request)
        {
            NetworkView? view = ClientLink.Instance.View;
            Guid? console = request.HardwareId != null
                ? view?.Device(request.HardwareId.Value)?.ControllerId
                : view?.Switch(request.SwitchMac)?.ControllerId;
            if (!Permissions.MayPowerCycle(console))
            {
                return new PowerCycleReply(request.RequestId, false, "You do not have permission to power cycle ports on this network controller.");
            }

            return await ClientLink.Instance.PowerCycleAsync(request with { User = Permissions.UserName }, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        }
    }
}
