using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NetworkCentral.Core.Transport
{
    /// <summary>A certificate a controller presented, with the SHA-256 fingerprint an administrator compares and trusts.</summary>
    public sealed record CertificateInfo(string Sha256, string Subject, DateTime NotAfter, bool TrustedByWindows)
    {
        /// <summary>The fingerprint in pairs ("AB:CD:..."), the way browsers show it.</summary>
        public string Display
        {
            get
            {
                var parts = new string[Sha256.Length / 2];
                for (int i = 0; i < parts.Length; i++) parts[i] = Sha256.Substring(i * 2, 2).ToUpperInvariant();
                return string.Join(":", parts);
            }
        }

        public static string NormalizeFingerprint(string? value) =>
            value == null ? string.Empty : value.Replace(":", string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
    }

    /// <summary>
    /// HTTPS trust for network equipment, shared by every manufacturer: a certificate Windows trusts is accepted;
    /// otherwise only the one whose SHA-256 fingerprint an administrator chose to trust. Controllers and switches
    /// usually present self-signed certificates, so this is the normal path, never "accept anything".
    /// </summary>
    public sealed class CertificatePin
    {
        private readonly string _trusted;
        private volatile bool _rejected;

        public CertificatePin(string? trustedFingerprint)
        {
            _trusted = CertificateInfo.NormalizeFingerprint(trustedFingerprint);
        }

        /// <summary>The certificate presented on the last new connection.</summary>
        public CertificateInfo? LastCertificate { get; private set; }

        /// <summary>True when the last new connection was refused because its certificate was neither trusted by Windows nor pinned.</summary>
        public bool Rejected => _rejected;

        /// <summary>Forget the last refusal before a new attempt.</summary>
        public void Reset() => _rejected = false;

        public bool Validate(X509Certificate2? certificate, SslPolicyErrors errors)
        {
            if (certificate == null) return false;
            string sha;
            using (var hash = SHA256.Create()) sha = string.Concat(hash.ComputeHash(certificate.RawData).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            LastCertificate = new CertificateInfo(sha, certificate.Subject, certificate.NotAfter, errors == SslPolicyErrors.None);
            if (errors == SslPolicyErrors.None) return true;
            bool pinned = _trusted.Length > 0 && sha == _trusted;
            if (!pinned) _rejected = true;
            return pinned;
        }

        /// <summary>An HTTP handler that checks certificates this way, without cookies or redirects (the caller handles both).</summary>
        public HttpClientHandler CreateHandler() => new HttpClientHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) => Validate(certificate, errors),
        };
    }
}
