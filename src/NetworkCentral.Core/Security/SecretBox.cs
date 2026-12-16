using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Core.Security
{
    /// <summary>
    /// Keeps the UniFi API key and password out of XProtect's configuration in readable form.
    ///
    /// The Event Server owns an RSA key pair; its private half never leaves that machine (the plugin stores it
    /// encrypted by Windows for the machine). The public half is published in the plugin's configuration. The
    /// Management Client encrypts each secret with it before saving, so the configuration database only ever
    /// holds text that the Event Server alone can read.
    /// </summary>
    public static class SecretBox
    {
        private const string Prefix = "rsa1:";
        private const int KeyBits = 3072;

        /// <summary>The longest secret, in UTF-8 bytes, that fits one RSA-OAEP block at this key size.</summary>
        public const int MaxSecretBytes = KeyBits / 8 - 42;

        public static RSAParameters CreateKey()
        {
            using RSA rsa = RSA.Create();
            rsa.KeySize = KeyBits;
            return rsa.ExportParameters(true);
        }

        /// <summary>The public half as JSON: {"n": modulus, "e": exponent}, both base64.</summary>
        public static string PublicKeyJson(RSAParameters key) =>
            Json.Obj().Set("n", Convert.ToBase64String(key.Modulus!)).Set("e", Convert.ToBase64String(key.Exponent!)).ToString();

        /// <summary>A short id for a public key, so a secret encrypted for an older key can be recognized.</summary>
        public static string KeyId(string publicKeyJson)
        {
            Json j = Json.Parse(publicKeyJson);
            using SHA256 sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Convert.FromBase64String(j["n"].Text ?? string.Empty));
            return string.Concat(hash.Take(6).Select(b => b.ToString("x2")));
        }

        public static string Encrypt(string secret, string publicKeyJson)
        {
            byte[] plain = Encoding.UTF8.GetBytes(secret);
            if (plain.Length > MaxSecretBytes) throw new ArgumentException("The secret is too long to store.", nameof(secret));
            Json j = Json.Parse(publicKeyJson);
            using RSA rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters
            {
                Modulus = Convert.FromBase64String(j["n"].Text ?? string.Empty),
                Exponent = Convert.FromBase64String(j["e"].Text ?? string.Empty),
            });
            byte[] cipher = rsa.Encrypt(plain, RSAEncryptionPadding.OaepSHA1);
            Array.Clear(plain, 0, plain.Length);
            return Prefix + KeyId(publicKeyJson) + ":" + Convert.ToBase64String(cipher);
        }

        /// <summary>True when the text is an encrypted secret made for this key.</summary>
        public static bool IsForKey(string? stored, string publicKeyJson) =>
            stored != null && stored.StartsWith(Prefix + KeyId(publicKeyJson) + ":", StringComparison.Ordinal);

        public static bool IsEncrypted(string? stored) => stored != null && stored.StartsWith(Prefix, StringComparison.Ordinal);

        /// <exception cref="CryptographicException">The secret was made for another key, or is damaged.</exception>
        public static string Decrypt(string stored, RSAParameters privateKey)
        {
            if (!IsEncrypted(stored)) throw new CryptographicException("The value is not an encrypted secret.");
            string[] parts = stored.Split(':');
            if (parts.Length != 3) throw new CryptographicException("The encrypted secret is damaged.");
            string expected = KeyId(PublicKeyJson(privateKey));
            if (parts[1] != expected) throw new CryptographicException("The secret was encrypted for a different Event Server.");
            using RSA rsa = RSA.Create();
            rsa.ImportParameters(privateKey);
            byte[] plain = rsa.Decrypt(Convert.FromBase64String(parts[2]), RSAEncryptionPadding.OaepSHA1);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }
        }

        /// <summary>Private key to bytes, for the plugin to protect with Windows (DPAPI) before writing to disk.</summary>
        public static byte[] ExportPrivate(RSAParameters key)
        {
            Json j = Json.Obj();
            void Put(string name, byte[]? value)
            {
                if (value != null) j.Set(name, Convert.ToBase64String(value));
            }

            Put("n", key.Modulus);
            Put("e", key.Exponent);
            Put("d", key.D);
            Put("p", key.P);
            Put("q", key.Q);
            Put("dp", key.DP);
            Put("dq", key.DQ);
            Put("iq", key.InverseQ);
            return Encoding.UTF8.GetBytes(j.ToString());
        }

        public static RSAParameters ImportPrivate(byte[] data)
        {
            Json j = Json.Parse(Encoding.UTF8.GetString(data));
            byte[]? Get(string name) => j[name].Text is string s ? Convert.FromBase64String(s) : null;
            return new RSAParameters
            {
                Modulus = Get("n"),
                Exponent = Get("e"),
                D = Get("d"),
                P = Get("p"),
                Q = Get("q"),
                DP = Get("dp"),
                DQ = Get("dq"),
                InverseQ = Get("iq"),
            };
        }
    }
}
