using System.Net;
using System.Text;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;
using NetworkCentral.Vendors.Unifi;

namespace NetworkCentral.Tests;

public class UnifiClientTests
{
    private const string Key = "test-key-123";
    private const string SiteId = "88f7af54-98f8-306a-a1c7-c9349722b1f6";
    private const string SwitchId = "7f0c1d2e-0000-4000-8000-000000000001";

    /// <summary>A pretend UniFi OS console: routes by path, records every request.</summary>
    private sealed class FakeController : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body, Dictionary<string, string> Headers)> Requests { get; } = new();

        public Func<HttpRequestMessage, string, (HttpStatusCode, string, Dictionary<string, string>?)?>? Route { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            string path = request.RequestUri!.GetLeftPart(UriPartial.Authority) + request.RequestUri.AbsolutePath;
            Requests.Add((request.Method, path, body, headers));
            var result = Route?.Invoke(request, path);
            if (result == null) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"message\":\"no route\"}") };
            var (status, text, extra) = result.Value;
            var response = new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
            if (extra != null)
            {
                foreach (var h in extra) response.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            return response;
        }
    }

    private static (HttpStatusCode, string, Dictionary<string, string>?)? Ok(string json) => (HttpStatusCode.OK, json, null);

    private static string Page(params string[] items) =>
        "{\"offset\":0,\"limit\":200,\"count\":" + items.Length + ",\"totalCount\":" + items.Length + ",\"data\":[" + string.Join(",", items) + "]}";

    /// <summary>Routes for a UniFi OS console with the Integration API; the older API answers per <paramref name="legacyAcceptsKey"/>.</summary>
    private static FakeController Console(bool legacyAcceptsKey, bool sessionWorks = false)
    {
        var fake = new FakeController();
        fake.Route = (req, path) =>
        {
            bool hasKey = req.Headers.TryGetValues("X-API-KEY", out var k) && k.First() == Key;
            bool hasCookie = req.Headers.TryGetValues("Cookie", out var c) && c.First().Contains("TOKEN=abc");
            const string root = "https://192.168.1.1/";
            string p = path.StartsWith(root) ? path.Substring(root.Length) : "?" + path;

            if (p.StartsWith("proxy/network/integration/"))
            {
                if (!hasKey) return (HttpStatusCode.Unauthorized, "{\"statusCode\":401,\"statusName\":\"UNAUTHORIZED\",\"message\":\"Unauthorized\"}", null);
                return p switch
                {
                    "proxy/network/integration/v1/info" => Ok("{\"applicationVersion\":\"9.4.19\"}"),
                    "proxy/network/integration/v1/sites" => Ok(Page("{\"id\":\"" + SiteId + "\",\"internalReference\":\"default\",\"name\":\"Default\"}")),
                    var s when s == "proxy/network/integration/v1/sites/" + SiteId + "/devices" =>
                        Ok(Page("{\"id\":\"" + SwitchId + "\",\"name\":\"Warehouse East\",\"model\":\"USW Pro Max 24 PoE\",\"macAddress\":\"f4:e2:c6:30:5a:33\",\"ipAddress\":\"192.168.1.3\",\"state\":\"ONLINE\",\"features\":[\"switching\"],\"interfaces\":[\"ports\"]}",
                                "{\"id\":\"7f0c1d2e-0000-4000-8000-0000000000aa\",\"name\":\"Office AP\",\"model\":\"U7 Pro\",\"macAddress\":\"f4:e2:c6:99:00:01\",\"ipAddress\":\"192.168.1.9\",\"state\":\"ONLINE\",\"features\":[\"accessPoint\"],\"interfaces\":[\"radios\"]}")),
                    var s when s == "proxy/network/integration/v1/sites/" + SiteId + "/devices/" + SwitchId => Ok(UnifiParserTests.SwitchDetails),
                    var s when s == "proxy/network/integration/v1/sites/" + SiteId + "/clients" =>
                        Ok(Page("{\"type\":\"WIRED\",\"id\":\"c1\",\"name\":\"axis-accc8e112341\",\"ipAddress\":\"192.168.20.11\",\"macAddress\":\"ac:cc:8e:11:23:41\",\"uplinkDeviceId\":\"" + SwitchId + "\",\"access\":{\"type\":\"DEFAULT\"}}")),
                    var s when s == "proxy/network/integration/v1/sites/" + SiteId + "/devices/" + SwitchId + "/interfaces/ports/1/actions" => Ok(""),
                    _ => null,
                };
            }

            if (p == "api/auth/login")
            {
                return sessionWorks
                    ? (HttpStatusCode.OK, "{}", new Dictionary<string, string> { ["Set-Cookie"] = "TOKEN=abc; path=/; secure; httponly", ["X-CSRF-Token"] = "csrf-1" })
                    : (HttpStatusCode.Unauthorized, "{}", null);
            }

            if (p.StartsWith("proxy/network/api/s/default/"))
            {
                bool allowed = (legacyAcceptsKey && hasKey) || hasCookie;
                if (!allowed) return (HttpStatusCode.Unauthorized, "{\"meta\":{\"rc\":\"error\",\"msg\":\"api.err.LoginRequired\"},\"data\":[]}", null);
                return p switch
                {
                    "proxy/network/api/s/default/stat/device" => Ok(UnifiParserTests.LegacyDevices),
                    "proxy/network/api/s/default/stat/sta" => Ok(UnifiParserTests.LegacyClients),
                    "proxy/network/api/s/default/cmd/devmgr" => Ok("{\"meta\":{\"rc\":\"ok\"},\"data\":[]}"),
                    _ => null,
                };
            }

            return null;
        };
        return fake;
    }

    [Fact]
    public async Task Reads_a_site_with_the_api_key_and_gets_port_detail_when_the_key_is_accepted_everywhere()
    {
        var fake = Console(legacyAcceptsKey: true);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key }, fake);

        NetworkSnapshot snap = await client.ReadAsync(CancellationToken.None);

        Assert.Equal(UnifiPlatform.UnifiOs, client.Platform);
        Assert.Equal("9.4.19", snap.ApplicationVersion);
        Assert.True(snap.HasPortDetail);
        Assert.Equal("API Key", client.PortDetailSource);
        NetworkDevice sw = snap.DeviceByMac("f4:e2:c6:30:5a:33")!;
        Assert.Equal(SwitchId, sw.Id);
        Assert.Equal(6.40, sw.Port(1)!.PoeWatts);
        Assert.Equal("Yard Pole", sw.Port(2)!.DownstreamDeviceName);
        NetworkClient cam = snap.ClientByMac("ac:cc:8e:11:23:41")!;
        Assert.Equal(1, cam.Port);
        Assert.Equal(SwitchId, cam.SwitchId);
        Assert.All(fake.Requests.Where(r => r.Path.Contains("/integration/")), r => Assert.Equal(Key, r.Headers["X-API-KEY"]));
    }

    [Fact]
    public async Task Without_port_detail_it_still_reads_devices_and_says_why()
    {
        var fake = Console(legacyAcceptsKey: false);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key }, fake);

        NetworkSnapshot snap = await client.ReadAsync(CancellationToken.None);

        Assert.False(snap.HasPortDetail);
        Assert.Contains("local UniFi account", snap.PortDetailProblem);
        NetworkClient cam = snap.ClientByMac("ac:cc:8e:11:23:41")!;
        Assert.Null(cam.Port);
        Assert.Equal("f4:e2:c6:30:5a:33", cam.SwitchMac);

        // The older API is not asked again on every poll.
        int legacyCalls = fake.Requests.Count(r => r.Path.Contains("/api/s/"));
        await client.ReadAsync(CancellationToken.None);
        Assert.Equal(legacyCalls, fake.Requests.Count(r => r.Path.Contains("/api/s/")));
    }

    [Fact]
    public async Task Falls_back_to_a_local_account_for_port_detail()
    {
        var fake = Console(legacyAcceptsKey: false, sessionWorks: true);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key, Username = "xprotect", Password = "pw" }, fake);

        NetworkSnapshot snap = await client.ReadAsync(CancellationToken.None);

        Assert.True(snap.HasPortDetail);
        Assert.Equal("Local Account", client.PortDetailSource);
        var login = fake.Requests.Single(r => r.Path.EndsWith("/api/auth/login"));
        Json body = Json.Parse(login.Body!);
        Assert.Equal("xprotect", body["username"].Text);
        Assert.Contains(fake.Requests, r => r.Path.EndsWith("stat/sta") && r.Headers.TryGetValue("Cookie", out var c) && c.Contains("TOKEN=abc"));
    }

    [Fact]
    public async Task Power_cycles_through_the_integration_api()
    {
        var fake = Console(legacyAcceptsKey: true);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key }, fake);
        NetworkSnapshot snap = await client.ReadAsync(CancellationToken.None);

        await client.PowerCycleAsync(snap.DeviceByMac("f4:e2:c6:30:5a:33")!, 1, CancellationToken.None);

        var post = fake.Requests.Last();
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.EndsWith("/devices/" + SwitchId + "/interfaces/ports/1/actions", post.Path);
        Assert.Equal("POWER_CYCLE", Json.Parse(post.Body!)["action"].Text);
    }

    [Fact]
    public async Task Uses_the_older_command_when_the_integration_api_has_no_port_actions()
    {
        var fake = Console(legacyAcceptsKey: false, sessionWorks: true);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key, Username = "xprotect", Password = "pw" }, fake);
        NetworkSnapshot snap = await client.ReadAsync(CancellationToken.None);

        // Port 2 has no route on the Integration API in this fake, as on Network versions before port actions existed.
        await client.PowerCycleAsync(snap.DeviceByMac("f4:e2:c6:30:5a:33")!, 2, CancellationToken.None);

        var cmd = fake.Requests.Last();
        Assert.EndsWith("/api/s/default/cmd/devmgr", cmd.Path);
        Json body = Json.Parse(cmd.Body!);
        Assert.Equal("power-cycle", body["cmd"].Text);
        Assert.Equal("f4:e2:c6:30:5a:33", body["mac"].Text);
        Assert.Equal(2, body["port_idx"].Int);
        Assert.Equal("csrf-1", cmd.Headers["X-CSRF-Token"]);
    }

    [Fact]
    public async Task A_wrong_key_gives_an_administrator_a_useful_message()
    {
        var fake = Console(legacyAcceptsKey: true);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = "wrong" }, fake);

        var ex = await Assert.ThrowsAsync<UnifiException>(() => client.ReadAsync(CancellationToken.None));
        Assert.Equal(UnifiErrorKind.SignIn, ex.Kind);
        Assert.Contains("Integrations", ex.Message);
    }

    [Fact]
    public async Task Does_not_keep_asking_a_console_that_refused_the_key()
    {
        var now = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
        var fake = Console(legacyAcceptsKey: true);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = "wrong" }, fake, () => now);

        await Assert.ThrowsAsync<UnifiException>(() => client.ReadAsync(CancellationToken.None));
        int asked = fake.Requests.Count;
        now = now.AddSeconds(15);
        await Assert.ThrowsAsync<UnifiException>(() => client.ReadAsync(CancellationToken.None));
        Assert.Equal(asked, fake.Requests.Count);

        now = now.AddMinutes(3);
        await Assert.ThrowsAsync<UnifiException>(() => client.ReadAsync(CancellationToken.None));
        Assert.True(fake.Requests.Count > asked);
    }

    [Fact]
    public async Task A_failed_local_sign_in_is_not_retried_every_poll()
    {
        var now = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
        var fake = Console(legacyAcceptsKey: false, sessionWorks: false);
        using var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key, Username = "xprotect", Password = "wrong" }, fake, () => now);

        for (int i = 0; i < 8; i++)
        {
            NetworkSnapshot snap = await client.ReadAsync(CancellationToken.None);
            Assert.False(snap.HasPortDetail);
            now = now.AddSeconds(15);
        }

        Assert.Single(fake.Requests, r => r.Path.EndsWith("/api/auth/login"));
    }

    [Fact]
    public async Task Finds_a_self_hosted_network_application_on_8443()
    {
        var fake = new FakeController
        {
            Route = (req, path) => path switch
            {
                "https://unifi.example.com:8443/integration/v1/info" => Ok("{\"applicationVersion\":\"9.2.87\"}"),
                "https://unifi.example.com:8443/integration/v1/sites" => Ok(Page("{\"id\":\"" + SiteId + "\",\"internalReference\":\"default\",\"name\":\"Default\"}")),
                _ => null,
            },
        };
        using var client = new UnifiClient(new UnifiOptions { Address = "unifi.example.com", ApiKey = Key }, fake);

        IReadOnlyList<UnifiSite> sites = await client.GetSitesAsync(CancellationToken.None);

        Assert.Equal(UnifiPlatform.NetworkApplication, client.Platform);
        Assert.Equal("Default", sites.Single().Name);
    }

    [Fact]
    public async Task Picks_a_named_site_and_explains_a_missing_one()
    {
        var fake = new FakeController
        {
            Route = (req, path) => path switch
            {
                "https://192.168.1.1/proxy/network/integration/v1/info" => Ok("{\"applicationVersion\":\"9.4.19\"}"),
                "https://192.168.1.1/proxy/network/integration/v1/sites" => Ok(Page(
                    "{\"id\":\"a\",\"internalReference\":\"default\",\"name\":\"Default\"}",
                    "{\"id\":\"b\",\"internalReference\":\"x7k2\",\"name\":\"Warehouse\"}")),
                _ => null,
            },
        };

        using (var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key, Site = "warehouse" }, fake))
        {
            await client.ConnectAsync(CancellationToken.None);
            Assert.Equal("x7k2", client.Site!.Reference);
        }

        using (var client = new UnifiClient(new UnifiOptions { Address = "192.168.1.1", ApiKey = Key, Site = "Nowhere" }, fake))
        {
            var ex = await Assert.ThrowsAsync<UnifiException>(() => client.ConnectAsync(CancellationToken.None));
            Assert.Contains("Default, Warehouse", ex.Message);
        }
    }

    [Theory]
    [InlineData("192.168.1.1", "https://192.168.1.1/")]
    [InlineData("192.168.1.1:8443", "https://192.168.1.1:8443/")]
    [InlineData("https://unifi.example.com/manage", "https://unifi.example.com/")]
    [InlineData("http://192.168.1.1", "https://192.168.1.1/")]
    public void Builds_https_addresses(string input, string expected)
    {
        Assert.Equal(expected, UnifiClient.BuildRoot(input, null).ToString());
    }
}
