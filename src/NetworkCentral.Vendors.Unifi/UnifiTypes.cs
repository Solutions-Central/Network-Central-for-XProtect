using System;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Transport;

namespace NetworkCentral.Vendors.Unifi
{
    public sealed class UnifiOptions
    {
        /// <summary>Host name or IP address of the UniFi console, optionally with a port ("192.168.1.1", "unifi.example.com:8443").</summary>
        public string Address { get; set; } = string.Empty;

        /// <summary>A key created in UniFi Network under Settings, Control Plane, Integrations.</summary>
        public string? ApiKey { get; set; }

        /// <summary>Optional local UniFi account, used only when the API key cannot read port detail.</summary>
        public string? Username { get; set; }

        public string? Password { get; set; }

        /// <summary>Site id, short name ("default") or display name. Empty picks the console's only or default site.</summary>
        public string? Site { get; set; }

        /// <summary>SHA-256 of a self-signed certificate the administrator chose to trust.</summary>
        public string? TrustedCertificate { get; set; }

        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);

        public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);

        public bool HasAccount => !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrEmpty(Password);
    }

    public enum UnifiErrorKind
    {
        Unreachable,
        Timeout,
        Certificate,
        SignIn,
        NotFound,
        Unsupported,
        RateLimited,
        Server,
        Protocol,
    }

    /// <summary>A failure talking to UniFi, with a message written for an administrator.</summary>
    public sealed class UnifiException : NetworkSourceException
    {
        public UnifiException(UnifiErrorKind kind, string message, int? status = null, Exception? inner = null)
            : base(message, inner)
        {
            Kind = kind;
            Status = status;
        }

        public UnifiErrorKind Kind { get; }

        public int? Status { get; }

        /// <summary>Set for certificate failures, so the administrator can choose to trust it.</summary>
        public CertificateInfo? Certificate { get; set; }
    }

    public sealed record UnifiSite(string Id, string Reference, string Name);

    public enum UnifiPlatform
    {
        Unknown,

        /// <summary>A UniFi OS console (Dream Machine, Cloud Gateway, Cloud Key Gen2, UniFi OS Server).</summary>
        UnifiOs,

        /// <summary>The self-hosted UniFi Network Application.</summary>
        NetworkApplication,
    }
}
