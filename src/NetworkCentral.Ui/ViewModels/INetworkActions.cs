using System.Collections.Generic;
using System.Threading.Tasks;
using NetworkCentral.Core.Protocol;

namespace NetworkCentral.Ui.ViewModels
{
    /// <summary>What the screens can ask of their host. The plugin sends these to the Event Server.</summary>
    public interface INetworkActions
    {
        /// <summary>False when the signed-in XProtect user may not power cycle ports.</summary>
        bool MayPowerCycle { get; }

        Task<PowerCycleReply> PowerCycleAsync(PowerCycleRequest request);

        /// <summary>False when the user may not change the order of the switches, which everyone shares.</summary>
        bool MayArrange { get; }

        /// <summary>Saves a new order of the switches, by MAC address.</summary>
        Task<bool> SaveSwitchOrderAsync(IReadOnlyList<string> macs);
    }
}
