using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Demo;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Service;
using NetworkCentral.Core.Text;
using NetworkCentral.Core.Vendors;

namespace NetworkCentral.Tests;

public class NetworkServiceTests
{
    private sealed class Events : IEventSink
    {
        public List<NetworkEvent> Raised { get; } = new();

        public void Raise(NetworkEvent networkEvent) => Raised.Add(networkEvent);
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
        public readonly DemoSite Site;
        public readonly Events Events = new();
        public readonly NetworkService Service;
        public readonly Guid ControllerId = Guid.NewGuid();

        public Rig(RecoveryPolicy? policy = null, IReadOnlyDictionary<Guid, DeviceSettings>? devices = null, string? dataFolder = null)
        {
            Site = new DemoSite(() => Now);
            Service = new NetworkService(Site, _ => Site, Events, () => Now, dataFolder);
            Service.Configure(new[]
            {
                new ControllerConfig
                {
                    Id = ControllerId,
                    Name = "UDM Pro",
                    Settings = new ControllerSettings(new Dictionary<string, string?> { ["Address"] = "192.168.1.1", ["ApiKey"] = "k" }),
                    Policy = policy ?? RecoveryPolicy.Default,
                    Devices = devices ?? new Dictionary<Guid, DeviceSettings>(),
                },
            });
        }

        /// <summary>Plays time forward the way the host loops would.</summary>
        public async Task Run(TimeSpan span)
        {
            DateTimeOffset end = Now + span;
            int i = 0;
            while (Now < end)
            {
                if (i % 3 == 0) await Service.ReadNetworkAsync(CancellationToken.None);
                Service.ReadCameras();
                await Service.TickAsync(CancellationToken.None);
                Now = Now.AddSeconds(5);
                i++;
            }
        }

        public void Dispose() => Service.Dispose();
    }

    [Fact]
    public async Task Matches_every_demo_camera_to_its_port()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));

        NetworkView view = rig.Service.View;
        Assert.Equal(28, view.Devices.Count);
        Assert.All(view.Devices, d => Assert.NotNull(d.Port));
        DeviceView dock = view.Devices.Single(d => d.Name == "Loading Dock 3");
        Assert.Equal("Warehouse East", dock.SwitchName);
        Assert.Equal(3, dock.Port);
        Assert.True(dock.CanPowerCycle);
        Assert.False(view.Devices.Single(d => d.Name == "Dock Office PTZ").CanPowerCycle);
    }

    [Fact]
    public async Task Shows_only_switches_with_xprotect_devices_and_nothing_about_other_devices()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        NetworkView view = rig.Service.View;

        Assert.Equal(new[] { "Front Office", "MDF Core", "Warehouse East", "Warehouse West", "Yard Pole" }, view.Switches.Select(s => s.Name));
        Assert.Contains(view.AllSwitches, s => s.Name == "Gateway");

        SwitchView office = view.Switches.Single(s => s.Name == "Front Office");
        PortView ap = office.Port(1)!;
        Assert.Equal("Port 1", ap.Name);
        Assert.Null(ap.Downstream);
        Assert.Null(ap.PoeWatts);
        Assert.False(ap.CanPowerCycle);
        Assert.Equal(32.6 - 13.6, office.PoeWatts, 1);

        // The feed to the Yard Pole switch is named, because that switch carries cameras.
        Assert.Equal("Yard Pole", view.Switches.Single(s => s.Name == "Warehouse East").Port(20)!.Downstream);

        string wire = view.ToJson().ToString();
        foreach (string other in new[] { "Reception PC", "Lobby Display", "Office AP", "Warehouse AP", "Management Server" }) Assert.DoesNotContain(other, wire);
    }

    [Fact]
    public async Task Switches_follow_the_saved_order_for_everyone_and_after_a_restart()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpunifi-order-" + Guid.NewGuid().ToString("N"));
        try
        {
            long firstVersion;
            using (var rig = new Rig(dataFolder: folder))
            {
                await rig.Run(TimeSpan.FromSeconds(20));
                firstVersion = rig.Service.View.Version;
                string west = rig.Site.SwitchMac("Warehouse West"), yard = rig.Site.SwitchMac("Yard Pole");

                rig.Service.SetSwitchOrder(new[] { west.ToUpperInvariant(), yard, "not a mac" });

                Assert.Equal(new[] { "Warehouse West", "Yard Pole", "Front Office", "MDF Core", "Warehouse East" }, rig.Service.View.Switches.Select(s => s.Name));
                Assert.True(rig.Service.View.Version > firstVersion);
            }

            using (var again = new Rig(dataFolder: folder))
            {
                await again.Run(TimeSpan.FromSeconds(20));
                Assert.Equal("Warehouse West", again.Service.View.Switches[0].Name);
                Assert.NotEqual(firstVersion, again.Service.View.Version);
            }
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_restarted_service_starts_its_view_versions_from_the_clock()
    {
        using var rig = new Rig();
        Assert.True(rig.Service.View.Version > DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task Ports_without_an_xprotect_device_cannot_be_power_cycled()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));

        PowerCycleReply reply = await rig.Service.PowerCycleAsync(new PowerCycleRequest { SwitchMac = rig.Site.SwitchMac("Front Office"), Port = 6, User = "a" }, CancellationToken.None);

        Assert.False(reply.Ok);
        Assert.Contains("XProtect device", reply.Message);
        Assert.Empty(rig.Site.Cycles);
    }

    [Fact]
    public async Task A_switch_without_xprotect_devices_going_offline_is_not_reported()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.SetSwitchOnline("Gateway", false);

        await rig.Run(TimeSpan.FromMinutes(1));

        Assert.DoesNotContain(rig.Events.Raised, e => e.Kind == NetworkEventKind.SwitchOffline);
        Assert.DoesNotContain(rig.Service.Activity.Recent(20), a => a.Kind == ActivityKind.SwitchOffline);
    }

    [Fact]
    public async Task Another_device_on_a_camera_port_blocks_recovery_without_being_named()
    {
        using var rig = new Rig();
        rig.Site.AddOtherClient("Warehouse East", 3, "Bob's Laptop", "192.168.10.77", "3c:22:fb:00:00:77");
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.Fail("Loading Dock 3");

        await rig.Run(TimeSpan.FromMinutes(5));

        Assert.Empty(rig.Site.Cycles);
        DeviceView dock = rig.Service.View.Devices.Single(d => d.Name == "Loading Dock 3");
        Assert.Equal(new[] { NetworkService.OtherDevice }, dock.SharedWith);
        Assert.Equal("Port Shared With Another Device", dock.Blocked);
        Assert.DoesNotContain("Laptop", rig.Service.View.ToJson().ToString());
        Assert.DoesNotContain(rig.Service.Activity.Recent(50), a => a.Detail.Contains("Laptop"));
    }

    [Fact]
    public async Task Power_cycles_a_camera_that_stops_responding_and_reports_the_recovery()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.Fail("Loading Dock 3", recoversOnCycle: true);

        await rig.Run(TimeSpan.FromMinutes(2.5));
        Assert.Empty(rig.Site.Cycles);

        await rig.Run(TimeSpan.FromMinutes(1));
        var cycle = Assert.Single(rig.Site.Cycles);
        Assert.Equal(rig.Site.SwitchMac("Warehouse East"), cycle.Switch);
        Assert.Equal(3, cycle.Port);

        await rig.Run(TimeSpan.FromMinutes(3));
        Assert.Single(rig.Site.Cycles);
        IReadOnlyList<ActivityEntry> log = rig.Service.Activity.Recent(10);
        Assert.Contains(log, a => a.Kind == ActivityKind.StoppedResponding && a.Subject == "Loading Dock 3");
        Assert.Contains(log, a => a.Kind == ActivityKind.AutoPowerCycle && a.Port == 3 && a.User == null);
        Assert.Contains(log, a => a.Kind == ActivityKind.Recovered);
        Assert.Contains(rig.Events.Raised, e => e.Kind == NetworkEventKind.CameraPowerCycled && e.CameraIds.Count == 1);
        Assert.Contains(rig.Events.Raised, e => e.Kind == NetworkEventKind.CameraRecovered);
        Assert.Equal(RecoveryPhase.Online, rig.Service.View.Devices.Single(d => d.Name == "Loading Dock 3").Phase);
    }

    [Fact]
    public async Task Gives_up_on_a_dead_camera_and_raises_an_alarm_worthy_event()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.Fail("Fence Line East", recoversOnCycle: false, linkStaysUp: false);

        await rig.Run(TimeSpan.FromMinutes(15));

        Assert.Equal(2, rig.Site.Cycles.Count);
        Assert.Contains(rig.Events.Raised, e => e.Kind == NetworkEventKind.CameraRecoveryFailed && e.Subject == "Fence Line East");
        DeviceView d = rig.Service.View.Devices.Single(x => x.Name == "Fence Line East");
        Assert.Equal(RecoveryPhase.Failed, d.Phase);
        Assert.Equal(2, d.Attempts);
    }

    [Fact]
    public async Task An_operator_can_power_cycle_a_camera_and_is_named_in_the_log()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        Guid hw = rig.Site.Hardware("Yard Gate").Id;

        PowerCycleReply reply = await rig.Service.PowerCycleAsync(new PowerCycleRequest { HardwareId = hw, User = "jsmith" }, CancellationToken.None);

        Assert.True(reply.Ok, reply.Message);
        Assert.StartsWith("Port 2 on Yard Pole was power cycled", reply.Message);
        ActivityEntry entry = rig.Service.Activity.Recent(1)[0];
        Assert.Equal(ActivityKind.PowerCycle, entry.Kind);
        Assert.Equal("jsmith", entry.User);

        // The camera reboots; that is expected and is not counted against it.
        await rig.Run(TimeSpan.FromMinutes(3));
        Assert.Single(rig.Site.Cycles);
        Assert.Contains(rig.Service.Activity.Recent(10), a => a.Kind == ActivityKind.Recovered && a.Detail.Contains("manual"));

        PowerCycleReply again = await rig.Service.PowerCycleAsync(new PowerCycleRequest { HardwareId = hw, User = "jsmith" }, CancellationToken.None);
        Assert.True(again.Ok);
        PowerCycleReply tooSoon = await rig.Service.PowerCycleAsync(new PowerCycleRequest { HardwareId = hw, User = "jsmith" }, CancellationToken.None);
        Assert.False(tooSoon.Ok);
        Assert.Contains("moments ago", tooSoon.Message);
    }

    [Fact]
    public async Task Refuses_ports_that_cannot_be_power_cycled()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        string west = rig.Site.SwitchMac("Warehouse West");
        string core = rig.Site.SwitchMac("MDF Core");

        Assert.Contains("PoE is turned off", (await rig.Service.PowerCycleAsync(new PowerCycleRequest { SwitchMac = west, Port = 18, User = "a" }, CancellationToken.None)).Message);
        Assert.Contains("XProtect device", (await rig.Service.PowerCycleAsync(new PowerCycleRequest { SwitchMac = west, Port = 25, User = "a" }, CancellationToken.None)).Message);
        Assert.Contains("XProtect device", (await rig.Service.PowerCycleAsync(new PowerCycleRequest { SwitchMac = core, Port = 25, User = "a" }, CancellationToken.None)).Message);
        Assert.Empty(rig.Site.Cycles);

        SwitchView w = rig.Service.View.Switch(west)!;
        Assert.False(w.Port(18)!.CanPowerCycle);
        Assert.True(w.Port(1)!.CanPowerCycle);
    }

    [Fact]
    public async Task Does_nothing_while_the_console_is_unreachable_and_says_so()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.Unreachable = true;
        rig.Site.Fail("Loading Dock 1");

        await rig.Run(TimeSpan.FromMinutes(10));

        Assert.Empty(rig.Site.Cycles);
        Assert.Contains(rig.Events.Raised, e => e.Kind == NetworkEventKind.ControllerUnreachable);
        Assert.Equal(ControllerStatus.Problem, rig.Service.View.Controllers[0].Status);
        Assert.Equal("Controller Unreachable", rig.Service.View.Devices.Single(d => d.Name == "Loading Dock 1").Blocked);

        rig.Site.Unreachable = false;
        await rig.Run(TimeSpan.FromSeconds(30));
        Assert.Contains(rig.Events.Raised, e => e.Kind == NetworkEventKind.ControllerConnected);
    }

    [Fact]
    public async Task Leaves_cameras_alone_when_their_switch_goes_down_and_logs_the_switch()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.SetSwitchOnline("Front Office", false);
        foreach (string cam in new[] { "Lobby Entrance", "Reception Desk", "Front Door", "Main Office Hall" }) rig.Site.Fail(cam);

        await rig.Run(TimeSpan.FromMinutes(10));

        Assert.Empty(rig.Site.Cycles);
        Assert.Contains(rig.Events.Raised, e => e.Kind == NetworkEventKind.SwitchOffline && e.Subject == "Front Office");
        Assert.Contains(rig.Service.Activity.Recent(20), a => a.Kind == ActivityKind.ManyOffline);
    }

    [Fact]
    public async Task Respects_per_camera_settings_and_manual_ports()
    {
        var site = new DemoSite(() => DateTimeOffset.UtcNow);
        Guid dock1 = site.Hardware("Loading Dock 1").Id;
        Guid dock2 = site.Hardware("Loading Dock 2").Id;
        var devices = new Dictionary<Guid, DeviceSettings>
        {
            [dock1] = new DeviceSettings(RecoveryMode.Off, null),
            [dock2] = new DeviceSettings(RecoveryMode.Default, new ManualPort(site.SwitchMac("Warehouse East"), 7)),
        };
        using var rig = new Rig(devices: devices);
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.Fail("Loading Dock 1");

        await rig.Run(TimeSpan.FromMinutes(6));

        Assert.Empty(rig.Site.Cycles);
        DeviceView d1 = rig.Service.View.Device(dock1)!;
        Assert.Equal("Auto Recovery Off", d1.Blocked);
        DeviceView d2 = rig.Service.View.Device(dock2)!;
        Assert.Equal(LinkSource.Manual, d2.LinkSource);
        Assert.Equal(7, d2.Port);
    }

    [Fact]
    public async Task The_view_survives_the_trip_to_a_client()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.Fail("Yard Gate");
        await rig.Run(TimeSpan.FromMinutes(4));

        NetworkView view = rig.Service.View;
        string wire = new ViewReply("r1", view).ToJson().ToString();
        NetworkView back = ViewReply.FromJson(Json.Parse(wire)).View!;

        Assert.Equal(view.ToJson().ToString(), back.ToJson().ToString());
        Assert.True(back.Version > 0);
    }

    [Fact]
    public async Task Keeps_the_activity_log_and_link_memory_across_restarts()
    {
        string folder = Path.Combine(Path.GetTempPath(), "xpunifi-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var rig = new Rig(dataFolder: folder))
            {
                await rig.Run(TimeSpan.FromSeconds(20));
                await rig.Service.PowerCycleAsync(new PowerCycleRequest { HardwareId = rig.Site.Hardware("Aisle 1").Id, User = "jsmith" }, CancellationToken.None);
            }

            Assert.True(File.Exists(Path.Combine(folder, "activity.log")));
            Assert.Single(Directory.GetFiles(folder, "links-*.json"));
            var log = new ActivityLog(Path.Combine(folder, "activity.log"));
            Assert.Equal("jsmith", log.Recent(1)[0].User);
            Assert.Equal(log.Recent(1)[0].Id + 1, log.Add(new ActivityEntry { Title = "x" }).Id);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task A_restart_does_not_report_cameras_that_were_already_down_as_going_down_together()
    {
        string folder = Path.Combine(Path.GetTempPath(), "nc-restart-" + Guid.NewGuid().ToString("N"));
        string[] cams = { "Lobby Entrance", "Reception Desk", "Front Door" };
        try
        {
            DateTimeOffset stopped;
            using (var rig = new Rig(dataFolder: folder))
            {
                await rig.Run(TimeSpan.FromSeconds(20));
                foreach (string cam in cams)
                {
                    // One by one, each beyond help: power cycled, then given up on.
                    rig.Site.Fail(cam, recoversOnCycle: false);
                    await rig.Run(TimeSpan.FromMinutes(6));
                }

                await rig.Run(TimeSpan.FromMinutes(20));
                Assert.Equal(cams.Length * RecoveryPolicy.Default.MaxAttempts, rig.Site.Cycles.Count);
                Assert.DoesNotContain(rig.Events.Raised, e => e.Kind == NetworkEventKind.ManyCamerasOffline);
                stopped = rig.Now;
            }

            // The Event Server restarts; the cameras are still down.
            using (var again = new Rig(dataFolder: folder))
            {
                again.Now = stopped.AddMinutes(2);
                foreach (string cam in cams) again.Site.Fail(cam, recoversOnCycle: false);
                await again.Run(TimeSpan.FromMinutes(15));

                Assert.DoesNotContain(again.Events.Raised, e => e.Kind == NetworkEventKind.ManyCamerasOffline);
                Assert.DoesNotContain(again.Service.Activity.Recent(50), a => a.Kind == ActivityKind.ManyOffline && a.At >= stopped);
                Assert.Empty(again.Site.Cycles);
            }
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Every_many_cameras_offline_event_names_a_controller()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));
        rig.Site.SetSwitchOnline("Front Office", false);
        foreach (string cam in new[] { "Lobby Entrance", "Reception Desk", "Front Door", "Main Office Hall" }) rig.Site.Fail(cam);
        await rig.Run(TimeSpan.FromMinutes(5));

        Assert.All(rig.Events.Raised.Where(e => e.Kind == NetworkEventKind.ManyCamerasOffline), e => Assert.Equal(rig.ControllerId, e.ControllerId));
    }

    [Fact]
    public async Task Each_switch_reports_its_whole_poe_draw_and_budget_without_naming_other_devices()
    {
        using var rig = new Rig();
        await rig.Run(TimeSpan.FromSeconds(20));

        SwitchView office = rig.Service.View.Switches.Single(s => s.Name == "Front Office");
        // Four cameras and the office access point, which is counted but never shown as a port with watts.
        Assert.Equal(45, office.PoeBudgetWatts);
        Assert.Equal(19.0 + 13.6, office.PoeUsedWatts!.Value, 1);
        Assert.Equal(19.0, office.PoeWatts, 1);
        Assert.All(office.Ports.Where(p => p.Hardware.Count == 0), p => Assert.Null(p.PoeWatts));
        Assert.Null(rig.Service.View.Switches.Single(s => s.Name == "Yard Pole").PoeBudgetWatts);

        NetworkView back = NetworkView.FromJson(rig.Service.View.ToJson());
        SwitchView again = back.Switches.Single(s => s.Name == "Front Office");
        Assert.Equal(office.PoeUsedWatts, again.PoeUsedWatts);
        Assert.Equal(45, again.PoeBudgetWatts);
    }
}
