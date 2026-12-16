using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NetworkCentral.Core.Transport;

namespace NetworkCentral.Tests;

public class CertificatePinTests
{
    private static X509Certificate2 SelfSigned()
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=switch.example", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private static string Sha(X509Certificate2 c) => Convert.ToHexString(SHA256.HashData(c.RawData)).ToLowerInvariant();

    [Fact]
    public void A_certificate_windows_trusts_is_accepted_without_a_pin()
    {
        using X509Certificate2 cert = SelfSigned();
        var pin = new CertificatePin(null);
        Assert.True(pin.Validate(cert, SslPolicyErrors.None));
        Assert.True(pin.LastCertificate!.TrustedByWindows);
        Assert.False(pin.Rejected);
    }

    [Fact]
    public void An_untrusted_certificate_is_refused_unless_its_fingerprint_is_pinned()
    {
        using X509Certificate2 cert = SelfSigned();
        var unpinned = new CertificatePin(null);
        Assert.False(unpinned.Validate(cert, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(unpinned.Rejected);
        Assert.Equal(Sha(cert), unpinned.LastCertificate!.Sha256);

        // Pinned in the form browsers show it: upper case pairs with colons.
        var pinned = new CertificatePin(unpinned.LastCertificate.Display);
        Assert.True(pinned.Validate(cert, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(pinned.Rejected);

        var other = new CertificatePin(new string('a', 64));
        Assert.False(other.Validate(cert, SslPolicyErrors.RemoteCertificateNameMismatch));
        other.Reset();
        Assert.False(other.Rejected);
        Assert.False(new CertificatePin(Sha(cert)).Validate(null, SslPolicyErrors.None));
    }
}
