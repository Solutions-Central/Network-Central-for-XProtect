using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using VideoOS.Platform;
using NetworkCentral.Core.Security;

namespace NetworkCentral.Plugin.Server
{
    /// <summary>
    /// The Event Server's key pair for secrets. The private half is written to disk encrypted by Windows for
    /// this machine (DPAPI) and never leaves it; the public half is published for the Management Client.
    /// </summary>
    internal sealed class ServerKeyStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("XpUnifi.ServerKey.v1");

        private ServerKeyStore(RSAParameters key)
        {
            PrivateKey = key;
            PublicKeyJson = SecretBox.PublicKeyJson(key);
        }

        public RSAParameters PrivateKey { get; }

        public string PublicKeyJson { get; }

        public static ServerKeyStore LoadOrCreate()
        {
            string file = Path.Combine(DataFolder.Path, "server-key.bin");
            if (File.Exists(file))
            {
                try
                {
                    byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.LocalMachine);
                    try
                    {
                        return new ServerKeyStore(SecretBox.ImportPrivate(plain));
                    }
                    finally
                    {
                        Array.Clear(plain, 0, plain.Length);
                    }
                }
                catch (CryptographicException ex)
                {
                    // Copied from another machine, or damaged. Start over; administrators re-enter secrets once.
                    PluginLog.Error(nameof(ServerKeyStore), ex);
                    File.Move(file, file + ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
                }
            }

            RSAParameters key = SecretBox.CreateKey();
            byte[] export = SecretBox.ExportPrivate(key);
            try
            {
                File.WriteAllBytes(file, ProtectedData.Protect(export, Entropy, DataProtectionScope.LocalMachine));
            }
            finally
            {
                Array.Clear(export, 0, export.Length);
            }

            PluginLog.Info(nameof(ServerKeyStore), "Created a new key for controller secrets. Secrets saved for an earlier key must be entered again.");
            return new ServerKeyStore(key);
        }

        public string Decrypt(string stored) => SecretBox.Decrypt(stored, PrivateKey);

        /// <summary>Publishes the public key in XProtect's configuration, as a fallback to asking the Event Server directly.</summary>
        public void Publish()
        {
            try
            {
                var doc = new XmlDocument();
                XmlElement root = doc.CreateElement("serverKey");
                root.SetAttribute("id", SecretBox.KeyId(PublicKeyJson));
                root.InnerText = PublicKeyJson;
                doc.AppendChild(root);
                Configuration.Instance.SaveOptionsConfiguration(Ids.KeyOptions, false, root);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Publish), ex);
            }
        }
    }
}
