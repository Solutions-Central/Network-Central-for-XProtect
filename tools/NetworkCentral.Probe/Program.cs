using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetworkCentral.Core;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Storage;
using NetworkCentral.Core.Text;
using NetworkCentral.Vendors.Unifi;

namespace NetworkCentral.Probe
{
    /// <summary>
    /// Usage:
    ///   NetworkCentral.Probe 192.168.1.1                          read the console with an API key and print switches, ports, PoE and clients
    ///   --site Default                                  pick a site
    ///   --user xprotect                                 also use a local account for port detail (asks for its password)
    ///   --trust AB:CD:...                               trust this self-signed certificate (the tool prints it when needed)
    ///   --clients                                       also list every wired client and the port it is on
    ///   --power-cycle "Warehouse East" 7                power cycle one port; asks you to type the port number to confirm
    ///   --save-key / --forget-key                       keep the API key encrypted for this Windows user (DPAPI), or delete it
    ///
    /// The API key is never taken from the command line. It comes from NETWORKCENTRAL_API_KEY, a saved copy, or a prompt that does not show it.
    /// Nothing on the console is changed unless --power-cycle is given and confirmed.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                return Run(args).GetAwaiter().GetResult();
            }
            catch (UnifiException ex)
            {
                Console.Error.WriteLine(ex.Message);
                if (ex.Certificate != null)
                {
                    Console.Error.WriteLine();
                    Console.Error.WriteLine("Certificate: " + ex.Certificate.Subject + ", valid until " + ex.Certificate.NotAfter.ToString("d", CultureInfo.CurrentCulture));
                    Console.Error.WriteLine("SHA-256:     " + ex.Certificate.Display);
                    Console.Error.WriteLine("Compare it with the fingerprint your browser shows for the console, then run again with --trust " + ex.Certificate.Sha256);
                }

                return 2;
            }
        }

        private static async Task<int> Run(string[] args)
        {
            if (args.Contains("--forget-key"))
            {
                SecretPrompt.Forget();
                return 0;
            }

            if (args.Contains("--save-key"))
            {
                SecretPrompt.Save();
                return 0;
            }

            string? address = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
            if (address == null || args.Contains("--help"))
            {
                Console.WriteLine("NetworkCentral.Probe <console address> [--site NAME] [--user NAME] [--trust SHA256] [--clients] [--power-cycle SWITCH PORT]");
                Console.WriteLine("Reads a UniFi console the way the XProtect Event Server will. The API key is asked for and never shown.");
                return address == null ? 1 : 0;
            }

            var options = new UnifiOptions
            {
                Address = address,
                Site = Value(args, "--site"),
                TrustedCertificate = Value(args, "--trust"),
                ApiKey = SecretPrompt.ApiKey(),
            };
            if (Value(args, "--user") is string user)
            {
                options.Username = user;
                options.Password = Environment.GetEnvironmentVariable("NETWORKCENTRAL_PASSWORD") ?? SecretPrompt.Ask("Password for " + user + " (not shown): ");
            }

            using var client = new UnifiClient(options);
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            Console.WriteLine("Connecting to " + address + "...");
            NetworkSnapshot snapshot = await client.ReadAsync(cancel.Token).ConfigureAwait(false);

            Console.WriteLine("UniFi Network " + client.ApplicationVersion + " on a " + (client.Platform == UnifiPlatform.UnifiOs ? "UniFi OS console" : "UniFi Network Application")
                + ", site " + client.Site?.Name + " (" + client.Site?.Reference + ")");
            if (client.LastCertificate != null)
            {
                Console.WriteLine("Certificate: " + (client.LastCertificate.TrustedByWindows ? "trusted by Windows" : "self-signed, trusted by fingerprint " + client.LastCertificate.Display));
            }

            Console.WriteLine("Port detail: " + (snapshot.HasPortDetail ? "available, read with the " + (client.PortDetailSource == "API Key" ? "API key" : "local account") : "not available. " + snapshot.PortDetailProblem));
            Console.WriteLine();

            foreach (NetworkDevice d in snapshot.Devices.Where(d => d.Ports.Count > 0).OrderBy(d => d.Role == DeviceRole.Gateway ? 0 : 1).ThenBy(d => d.Name))
            {
                Console.WriteLine(d.Name + "  " + d.Model + "  " + d.Ip + "  " + d.State + (d.UptimeSeconds != null ? "  " + Phrases.Uptime(d.UptimeSeconds) : string.Empty)
                    + (d.PoeUsedWatts != null ? "  PoE " + Phrases.Watts(d.PoeUsedWatts) + (d.PoeBudgetWatts != null ? " of " + Phrases.Watts(d.PoeBudgetWatts) : " (no budget reported)") : string.Empty)
                    + "  " + d.Mac);
                Console.WriteLine("   Port  Link        PoE                         Connected");
                foreach (NetworkPort p in d.Ports)
                {
                    var here = snapshot.ClientsOnPort(d.Mac, p.Index).ToList();
                    string connected = p.IsUplink ? "(uplink)" : p.DownstreamDeviceName ?? (here.Count == 1 ? here[0].Name + " " + here[0].Ip : here.Count > 1 ? here.Count + " devices" : string.Empty);
                    string poe = p.Poe switch
                    {
                        PoeState.NotAvailable => "-",
                        PoeState.Delivering => (Phrases.Watts(p.PoeWatts) is string w && w.Length > 0 ? w : "on") + (p.PoeStandard != null ? " " + p.PoeStandard : string.Empty),
                        _ => p.Poe.ToString(),
                    };
                    Console.WriteLine("   " + p.Index.ToString(CultureInfo.InvariantCulture).PadLeft(4) + "  " + (p.Link == LinkState.Up ? Phrases.Speed(p.SpeedMbps) : "down").PadRight(10)
                        + "  " + poe.PadRight(26) + "  " + connected);
                }

                Console.WriteLine();
            }

            int wired = snapshot.Clients.Count(c => c.Wired);
            int withPort = snapshot.Clients.Count(c => c.Wired && c.Port != null);
            Console.WriteLine(Phrases.Plural(snapshot.Clients.Count, "client") + ", " + wired + " wired, " + withPort + " with a known switch port.");

            if (args.Contains("--clients"))
            {
                foreach (NetworkClient c in snapshot.Clients.Where(c => c.Wired).OrderBy(c => c.Name))
                {
                    string where = c.SwitchMac != null ? (snapshot.DeviceByMac(c.SwitchMac)?.Name ?? c.SwitchMac) + (c.Port != null ? " port " + c.Port : string.Empty) : "?";
                    Console.WriteLine("  " + c.Name.PadRight(32) + (c.Ip ?? string.Empty).PadRight(16) + c.Mac + "  " + where);
                }
            }

            int at = Array.IndexOf(args, "--power-cycle");
            if (at >= 0)
            {
                if (at + 2 >= args.Length || !int.TryParse(args[at + 2], out int port)) throw new ArgumentException("--power-cycle needs a switch name and a port number.");
                string name = args[at + 1];
                NetworkDevice? sw = snapshot.Devices.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase) || d.Mac == Mac.Normalize(name));
                if (sw == null) throw new ArgumentException("No switch named \"" + name + "\".");
                NetworkPort? p = sw.Port(port) ?? throw new ArgumentException(sw.Name + " has no port " + port + ".");
                if (p.IsUplink) throw new ArgumentException("Port " + port + " is the uplink of " + sw.Name + "; it is never power cycled.");
                if (!p.PoeSwitchable) throw new ArgumentException("Port " + port + " on " + sw.Name + " is not supplying switchable PoE (" + p.Poe + ").");

                Console.WriteLine();
                Console.Write("Power on port " + port + " of " + sw.Name + " will go off and on. Type the port number to confirm: ");
                if (Console.ReadLine()?.Trim() != port.ToString(CultureInfo.InvariantCulture))
                {
                    Console.WriteLine("Not confirmed. Nothing was changed.");
                    return 1;
                }

                await client.PowerCycleAsync(sw, port, cancel.Token).ConfigureAwait(false);
                Console.WriteLine("Power cycled.");
            }

            return 0;
        }

        private static string? Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    /// <summary>Gets the API key without showing it or taking it from the command line.</summary>
    internal static class SecretPrompt
    {
        /// <summary>The saved key, in %LocalAppData%\NetworkCentral (copied once from %LocalAppData%\XpUnifi, its folder before the rename).</summary>
        private static string SavedFile
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string folder = Path.Combine(local, ProductInfo.DataFolderName);
                FolderMigration.CopyOnce(Path.Combine(local, ProductInfo.LegacyFolderName), folder);
                return Path.Combine(folder, "dev-api-key.bin");
            }
        }

        public static string ApiKey()
        {
            string? env = Environment.GetEnvironmentVariable("NETWORKCENTRAL_API_KEY");
            if (!string.IsNullOrEmpty(env)) return env!;
            if (File.Exists(SavedFile))
            {
                byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(SavedFile), null, DataProtectionScope.CurrentUser);
                try
                {
                    return Encoding.UTF8.GetString(plain);
                }
                finally
                {
                    Array.Clear(plain, 0, plain.Length);
                }
            }

            return Ask("UniFi API key (not shown): ");
        }

        public static void Save()
        {
            byte[] plain = Encoding.UTF8.GetBytes(Ask("UniFi API key to save (not shown): "));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SavedFile)!);
                File.WriteAllBytes(SavedFile, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
            }

            Console.WriteLine("Saved, encrypted for this Windows account: " + SavedFile);
            Console.WriteLine("Remove it at any time with --forget-key.");
        }

        public static void Forget()
        {
            if (File.Exists(SavedFile)) File.Delete(SavedFile);
            Console.WriteLine("No saved API key remains.");
        }

        public static string Ask(string prompt)
        {
            if (Console.IsInputRedirected) throw new InvalidOperationException("Run this in a console window, or set NETWORKCENTRAL_API_KEY.");
            Console.Write(prompt);
            var text = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (text.Length > 0) text.Length--;
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    text.Append(key.KeyChar);
                }
            }

            Console.WriteLine();
            return text.ToString();
        }
    }
}
