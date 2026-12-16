using System.Security.Cryptography;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Security;
using NetworkCentral.Core.Service;
using NetworkCentral.Core.Vendors;
using NetworkCentral.Vendors.Unifi;

namespace NetworkCentral.Tests;

public class ControllerPropertiesTests
{
    public ControllerPropertiesTests() => NetworkVendors.Register(new UnifiVendor());

    [Fact]
    public void Stores_settings_with_secrets_only_the_event_server_can_read()
    {
        RSAParameters key = SecretBox.CreateKey();
        string publicKey = SecretBox.PublicKeyJson(key);
        var props = new Dictionary<string, string>();
        ControllerProperties.ApplyDefaults(props);
        props[UnifiVendor.Address] = "192.168.1.1";
        props[UnifiVendor.ApiKey] = SecretBox.Encrypt("the-key", publicKey);
        props[UnifiVendor.Username] = "xprotect";
        props[UnifiVendor.Password] = SecretBox.Encrypt("pw", publicKey);
        Guid hw = Guid.NewGuid();
        props[ControllerProperties.Devices] = ControllerProperties.WriteDevices(new Dictionary<Guid, DeviceSettings>
        {
            [hw] = new DeviceSettings(RecoveryMode.Off, new ManualPort("F4:E2:C6:30:5A:33", 7)),
            [Guid.NewGuid()] = new DeviceSettings(RecoveryMode.Default, null),
        });

        Assert.DoesNotContain("the-key", string.Join("|", props.Values));
        ControllerConfig c = ControllerProperties.Read(Guid.NewGuid(), "UDM Pro", props, s => SecretBox.Decrypt(s, key));

        Assert.Null(c.Problem);
        Assert.Equal("unifi", c.Vendor);
        Assert.Equal("the-key", c.Settings[UnifiVendor.ApiKey]);
        Assert.Equal("pw", c.Settings[UnifiVendor.Password]);
        Assert.Equal("xprotect", c.Settings[UnifiVendor.Username]);
        Assert.Null(c.Settings[ControllerProperties.AutoRecovery]);
        Assert.Equal(TimeSpan.FromMinutes(3), c.Policy.OfflineDelay);
        Assert.True(c.Policy.Enabled);
        DeviceSettings d = Assert.Single(c.Devices).Value;
        Assert.Equal(RecoveryMode.Off, d.Mode);
        Assert.Equal("f4:e2:c6:30:5a:33", d.Port!.SwitchMac);
        Assert.Equal(7, d.Port.Port);
    }

    [Fact]
    public void A_key_made_for_another_event_server_becomes_a_clear_problem()
    {
        RSAParameters mine = SecretBox.CreateKey();
        string otherPublic = SecretBox.PublicKeyJson(SecretBox.CreateKey());
        var props = new Dictionary<string, string>
        {
            [UnifiVendor.Address] = "192.168.1.1",
            [UnifiVendor.ApiKey] = SecretBox.Encrypt("k", otherPublic),
        };

        ControllerConfig c = ControllerProperties.Read(Guid.NewGuid(), "", props, s => SecretBox.Decrypt(s, mine));

        Assert.Contains("different Event Server", c.Problem);
        Assert.Equal("192.168.1.1", c.Name);
    }

    [Fact]
    public void A_controller_saved_before_network_central_is_a_unifi_console_with_its_secrets()
    {
        // 0.9.x items have no Vendor property; their settings and encrypted API key must keep working.
        RSAParameters key = SecretBox.CreateKey();
        var props = new Dictionary<string, string>
        {
            ["Address"] = "192.168.1.1",
            ["ApiKey"] = SecretBox.Encrypt("saved-key", SecretBox.PublicKeyJson(key)),
            ["Certificate"] = "5c0ffee1d00d2a7b9e4f6c8a1b3d5e7f9a2c4e6b8d0f1a3c5e7b9d2f4a6c8e0b",
            [ControllerProperties.AutoRecovery] = "true",
        };

        ControllerConfig c = ControllerProperties.Read(Guid.NewGuid(), "UDM Pro", props, s => SecretBox.Decrypt(s, key));

        Assert.Null(c.Problem);
        Assert.Equal(UnifiVendor.VendorId, c.Vendor);
        Assert.Equal("192.168.1.1", c.Address);
        UnifiOptions o = UnifiVendor.Options(c.Settings);
        Assert.Equal("saved-key", o.ApiKey);
        Assert.Equal("5c0ffee1d00d2a7b9e4f6c8a1b3d5e7f9a2c4e6b8d0f1a3c5e7b9d2f4a6c8e0b", o.TrustedCertificate);
    }

    [Fact]
    public void A_manufacturer_this_build_does_not_know_is_a_clear_problem_and_its_secrets_stay_unread()
    {
        var props = new Dictionary<string, string> { [ControllerSettings.Vendor] = "acme", ["Address"] = "192.168.1.9", ["Token"] = "sealed" };
        bool decrypted = false;

        ControllerConfig c = ControllerProperties.Read(Guid.NewGuid(), "Acme", props, s => { decrypted = true; return s; });

        Assert.Equal("acme", c.Vendor);
        Assert.Contains("(acme) is not supported", c.Problem);
        Assert.False(decrypted);
    }

    [Fact]
    public void Connection_settings_change_the_connection_key_and_policy_does_not()
    {
        var a = new Dictionary<string, string> { ["Address"] = "192.168.1.1", ["ApiKey"] = "x", [ControllerProperties.OfflineDelay] = "3" };
        var b = new Dictionary<string, string>(a) { [ControllerProperties.OfflineDelay] = "9" };
        var c = new Dictionary<string, string>(a) { ["Site"] = "branch" };
        string Key(Dictionary<string, string> p) => ControllerProperties.Read(Guid.Empty, "n", p, s => s).ConnectionKey;

        Assert.Equal(Key(a), Key(b));
        Assert.NotEqual(Key(a), Key(c));
    }

    [Fact]
    public void Out_of_range_policy_values_are_clamped()
    {
        var props = new Dictionary<string, string> { [ControllerProperties.OfflineDelay] = "0", [ControllerProperties.Attempts] = "99", [ControllerProperties.AutoRecovery] = "false" };
        RecoveryPolicy p = ControllerProperties.ReadPolicy(props);
        Assert.Equal(TimeSpan.FromMinutes(1), p.OfflineDelay);
        Assert.Equal(5, p.MaxAttempts);
        Assert.False(p.Enabled);
    }

    [Fact]
    public void Wire_packing_round_trips_and_shrinks_large_views()
    {
        string json = string.Concat(Enumerable.Repeat("{\"name\":\"Loading Dock 3\",\"health\":\"Online\"},", 2000));
        string packed = Wire.Pack(json);
        Assert.True(packed.Length < json.Length / 10);
        Assert.Equal(json, Wire.Unpack(packed));
        Assert.Equal("plain", Wire.Unpack("plain"));
    }
}
