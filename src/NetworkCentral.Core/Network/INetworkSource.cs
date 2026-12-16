using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetworkCentral.Core.Network
{
    /// <summary>
    /// A network the plugin can read and act on, through one controller of one manufacturer (see
    /// <see cref="Vendors.INetworkVendor"/>). Tests and the preview use a simulated one.
    /// </summary>
    public interface INetworkSource : IDisposable
    {
        Task<NetworkSnapshot> ReadAsync(CancellationToken cancellationToken);

        /// <summary>Turns PoE power on the port off and on again.</summary>
        Task PowerCycleAsync(NetworkDevice device, int port, CancellationToken cancellationToken);
    }

    /// <summary>
    /// A failure a source can explain: the controller is unreachable, refused the sign-in, and so on. Its message
    /// is written for an administrator and shown as it is. Anything else a source throws is reported as an
    /// unexpected error.
    /// </summary>
    public class NetworkSourceException : Exception
    {
        public NetworkSourceException(string message, Exception? inner = null)
            : base(message, inner)
        {
        }
    }
}
