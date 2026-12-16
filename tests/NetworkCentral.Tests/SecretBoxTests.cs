using System.Security.Cryptography;
using NetworkCentral.Core.Security;

namespace NetworkCentral.Tests;

public class SecretBoxTests
{
    [Fact]
    public void Only_the_event_server_key_can_read_a_secret()
    {
        RSAParameters key = SecretBox.CreateKey();
        string publicKey = SecretBox.PublicKeyJson(key);

        string stored = SecretBox.Encrypt("Zm9vYmFyLWFwaS1rZXktZm9yLXVuaWZp", publicKey);

        Assert.DoesNotContain("Zm9v", stored);
        Assert.True(SecretBox.IsForKey(stored, publicKey));
        Assert.Equal("Zm9vYmFyLWFwaS1rZXktZm9yLXVuaWZp", SecretBox.Decrypt(stored, key));

        RSAParameters other = SecretBox.CreateKey();
        Assert.False(SecretBox.IsForKey(stored, SecretBox.PublicKeyJson(other)));
        Assert.Throws<CryptographicException>(() => SecretBox.Decrypt(stored, other));
    }

    [Fact]
    public void The_private_key_round_trips_for_storage()
    {
        RSAParameters key = SecretBox.CreateKey();
        RSAParameters back = SecretBox.ImportPrivate(SecretBox.ExportPrivate(key));
        string stored = SecretBox.Encrypt("secret", SecretBox.PublicKeyJson(key));
        Assert.Equal("secret", SecretBox.Decrypt(stored, back));
    }

    [Fact]
    public void Refuses_secrets_that_do_not_fit()
    {
        string publicKey = SecretBox.PublicKeyJson(SecretBox.CreateKey());
        Assert.Throws<ArgumentException>(() => SecretBox.Encrypt(new string('x', SecretBox.MaxSecretBytes + 1), publicKey));
    }
}
