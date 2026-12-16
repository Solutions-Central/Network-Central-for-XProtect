using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Text;
using NetworkCentral.Core.Vendors;
using NetworkCentral.Vendors.Unifi;

namespace NetworkCentral.Tests;

public class VendorTests
{
    public VendorTests() => NetworkVendors.Register(new UnifiVendor());

    [Fact]
    public void An_empty_vendor_id_means_unifi_and_lookups_ignore_case()
    {
        Assert.Equal("unifi", NetworkVendors.Find(null)!.Id);
        Assert.Equal("unifi", NetworkVendors.Find("  ")!.Id);
        Assert.Equal("unifi", NetworkVendors.Find("UniFi")!.Id);
        Assert.Null(NetworkVendors.Find("acme"));
    }

    [Fact]
    public void Registering_the_same_vendor_twice_keeps_one()
    {
        NetworkVendors.Register(new UnifiVendor());
        NetworkVendors.Register(new UnifiVendor());
        Assert.Single(NetworkVendors.All, v => v.Id == "unifi");
    }

    [Fact]
    public void Unifi_checks_for_an_address_and_a_key_or_account()
    {
        var unifi = new UnifiVendor();
        ControllerSettings S(params (string, string)[] values) => new ControllerSettings(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2)));

        Assert.Contains("address", unifi.Check(S()));
        Assert.Contains("API key", unifi.Check(S(("Address", "192.168.1.1"))));
        Assert.Null(unifi.Check(S(("Address", "192.168.1.1"), ("ApiKey", "k"))));
        Assert.Null(unifi.Check(S(("Address", "192.168.1.1"), ("Username", "u"), ("Password", "p"))));
        Assert.Equal(new[] { "ApiKey", "Password" }, unifi.SecretSettings.Keys.OrderBy(k => k));
    }

    [Fact]
    public void Unifi_failures_are_network_source_failures_with_their_message()
    {
        NetworkSourceException ex = new UnifiException(UnifiErrorKind.SignIn, "The API key was refused.");
        Assert.Equal("The API key was refused.", ex.Message);
    }

    [Fact]
    public void Activity_written_before_the_rename_still_reads()
    {
        ActivityEntry? e = ActivityEntry.FromJson(Json.Parse(
            "{\"at\":\"2026-12-15T23:10:00+00:00\",\"kind\":\"ConsoleConnected\",\"title\":\"Console Connected\",\"subject\":\"UDM Pro\"}"));
        Assert.NotNull(e);
        Assert.Equal(ActivityKind.ControllerConnected, e!.Kind);
    }
}
