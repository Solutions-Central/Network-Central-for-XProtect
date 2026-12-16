using System.Collections.Generic;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Vendors;

namespace NetworkCentral.Vendors.Unifi
{
    /// <summary>
    /// Ubiquiti UniFi: a UniFi OS console (UDM, UCG, Cloud Key) or a self-hosted UniFi Network Application.
    /// The setting names are the ones saved on controller items since the first release; never rename them.
    /// </summary>
    public sealed class UnifiVendor : INetworkVendor
    {
        public const string VendorId = NetworkVendors.DefaultId;

        public const string Address = ControllerSettings.Address;
        public const string Site = "Site";
        public const string ApiKey = "ApiKey";
        public const string Username = "Username";
        public const string Password = "Password";
        public const string Certificate = "Certificate";

        private static readonly IReadOnlyDictionary<string, string> Secrets = new Dictionary<string, string>
        {
            [ApiKey] = "API key",
            [Password] = "password",
        };

        public string Id => VendorId;

        public string Name => "Ubiquiti UniFi";

        public string ControllerNoun => "UniFi console";

        public IReadOnlyDictionary<string, string> SecretSettings => Secrets;

        public string? Check(ControllerSettings settings)
        {
            UnifiOptions o = Options(settings);
            if (string.IsNullOrWhiteSpace(o.Address)) return "Enter the address of the UniFi console in the Management Client.";
            if (!o.HasApiKey && !o.HasAccount) return "Enter an API key for the UniFi console in the Management Client.";
            return null;
        }

        public INetworkSource Connect(ControllerSettings settings) => new UnifiClient(Options(settings));

        /// <summary>The client's options from saved settings.</summary>
        public static UnifiOptions Options(ControllerSettings settings) => new UnifiOptions
        {
            Address = settings.AddressText,
            Site = settings[Site],
            ApiKey = settings[ApiKey],
            Username = settings[Username],
            Password = settings[Password],
            TrustedCertificate = settings[Certificate],
        };
    }
}
