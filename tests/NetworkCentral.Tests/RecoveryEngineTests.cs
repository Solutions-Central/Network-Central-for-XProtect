using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;
using NetworkCentral.Core.Recovery;

namespace NetworkCentral.Tests;

public class RecoveryEngineTests
{
    private static readonly Guid Console = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
    private const string SwitchMac = "f4:e2:c6:30:5a:33";

    private static NetworkDevice Switch(bool online = true, PoeState poe = PoeState.Delivering, bool uplink = false) => new()
    {
        Id = "sw",
        Mac = SwitchMac,
        Name = "Warehouse East",
        Online = online,
        Ports = Enumerable.Range(1, 8).Select(i => new NetworkPort { Index = i, Poe = poe, IsUplink = uplink && i == 1, Link = LinkState.Up }).ToList(),
    };

    private static RecoveryInput Input(string name, CameraHealth health, int port = 1, NetworkDevice? sw = null, RecoveryPolicy? policy = null, Action<RecoveryInputBuilder>? edit = null)
    {
        sw ??= Switch();
        var hw = new XpHardware { Id = NameGuid(name), Name = name, RecordingServerId = Guid.Empty, Cameras = new[] { new XpCamera(Guid.NewGuid(), name, true) } };
        var b = new RecoveryInputBuilder
        {
            Input = new RecoveryInput
            {
                ControllerId = Console,
                Hardware = hw,
                Health = health,
                Link = new CameraPort { HardwareId = hw.Id, SwitchMac = SwitchMac, Port = port, Source = LinkSource.MacAddress },
                Switch = sw,
                Port = sw.Port(port),
                Policy = policy ?? RecoveryPolicy.Default,
            },
        };
        edit?.Invoke(b);
        return b.Input;
    }

    private sealed class RecoveryInputBuilder
    {
        public RecoveryInput Input { get; set; } = new();
    }

    private static Guid NameGuid(string name) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name)));

    [Fact]
    public void Waits_the_offline_delay_then_power_cycles_once()
    {
        var engine = new RecoveryEngine();
        Assert.Empty(engine.Evaluate(T0, new[] { Input("Dock 3", CameraHealth.Offline) }).Commands);
        Assert.Empty(engine.Evaluate(T0.AddMinutes(2.9), new[] { Input("Dock 3", CameraHealth.Offline) }).Commands);

        var r = engine.Evaluate(T0.AddMinutes(3), new[] { Input("Dock 3", CameraHealth.Offline) });

        var cmd = Assert.Single(r.Commands);
        Assert.Equal(1, cmd.Port);
        Assert.Equal(1, cmd.Attempt);
        Assert.Equal(RecoveryPhase.Starting, engine.StatusOf(NameGuid("Dock 3")).Phase);
        Assert.Empty(engine.Evaluate(T0.AddMinutes(4), new[] { Input("Dock 3", CameraHealth.Offline) }).Commands);
    }

    [Fact]
    public void Reports_recovery_when_the_camera_comes_back()
    {
        var engine = new RecoveryEngine();
        engine.Evaluate(T0, new[] { Input("Dock 3", CameraHealth.Offline) });
        engine.Evaluate(T0.AddMinutes(3), new[] { Input("Dock 3", CameraHealth.Offline) });

        var r = engine.Evaluate(T0.AddMinutes(5), new[] { Input("Dock 3", CameraHealth.Online) });

        var notice = Assert.Single(r.Notices, n => n.Kind == NoticeKind.Recovered);
        Assert.Equal(1, notice.Attempts);
        Assert.Contains("1 automatic power cycle", notice.Detail);
        Assert.Equal(RecoveryPhase.Online, engine.StatusOf(NameGuid("Dock 3")).Phase);
    }

    [Fact]
    public void Tries_again_after_the_start_wait_and_gives_up_after_the_last_attempt()
    {
        var engine = new RecoveryEngine();
        var policy = RecoveryPolicy.Default with { MaxAttempts = 2 };
        RecoveryInput Off() => Input("Fence", CameraHealth.Offline, policy: policy);

        engine.Evaluate(T0, new[] { Off() });
        Assert.Single(engine.Evaluate(T0.AddMinutes(3), new[] { Off() }).Commands);
        var second = engine.Evaluate(T0.AddMinutes(7), new[] { Off() });
        Assert.Equal(2, Assert.Single(second.Commands).Attempt);

        var last = engine.Evaluate(T0.AddMinutes(11), new[] { Off() });
        Assert.Empty(last.Commands);
        Assert.Single(last.Notices, n => n.Kind == NoticeKind.GaveUp);
        Assert.Equal(RecoveryPhase.Failed, engine.StatusOf(NameGuid("Fence")).Phase);

        // Left alone from then on.
        Assert.Empty(engine.Evaluate(T0.AddHours(3), new[] { Off() }).Commands);
    }

    [Fact]
    public void Logs_a_camera_that_stops_responding_only_after_a_moment()
    {
        var engine = new RecoveryEngine();
        Assert.Empty(engine.Evaluate(T0, new[] { Input("Blip", CameraHealth.Offline) }).Notices);
        Assert.Empty(engine.Evaluate(T0.AddSeconds(10), new[] { Input("Blip", CameraHealth.Online) }).Notices);

        engine.Evaluate(T0.AddMinutes(1), new[] { Input("Blip", CameraHealth.Offline) });
        var r = engine.Evaluate(T0.AddMinutes(1.6), new[] { Input("Blip", CameraHealth.Offline) });
        Assert.Single(r.Notices, n => n.Kind == NoticeKind.StoppedResponding);
        var back = engine.Evaluate(T0.AddMinutes(2), new[] { Input("Blip", CameraHealth.Online) });
        Assert.Single(back.Notices, n => n.Kind == NoticeKind.RespondingAgain);
    }

    [Fact]
    public void Unknown_state_never_leads_to_a_power_cycle()
    {
        var engine = new RecoveryEngine();
        for (int m = 0; m < 30; m++)
        {
            Assert.Empty(engine.Evaluate(T0.AddMinutes(m), new[] { Input("Cam", CameraHealth.Unknown) }).Commands);
        }
    }

    public static IEnumerable<object[]> Blocks()
    {
        yield return new object[] { "Switch Offline", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, sw: Switch(online: false))) };
        yield return new object[] { "Port Has No PoE", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, sw: Switch(poe: PoeState.NotAvailable))) };
        yield return new object[] { "PoE Off on Port", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, sw: Switch(poe: PoeState.Off))) };
        yield return new object[] { "Port Feeds Another Switch", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, sw: Switch(uplink: true))) };
        yield return new object[] { "Controller Unreachable", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, edit: b => b.Input = b.Input with { ControllerReachable = false })) };
        yield return new object[] { "Port Unknown", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, edit: b => b.Input = b.Input with { Link = b.Input.Link with { Port = null } })) };
        yield return new object[] { "Camera Is on Wi-Fi", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, edit: b => b.Input = b.Input with { Link = new CameraPort { HardwareId = b.Input.Hardware.Id, Wireless = true } })) };
        yield return new object[] { "Port Shared With Door Phone", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, edit: b => b.Input = b.Input with { SharedWithOnline = new[] { "Door Phone" } })) };
        yield return new object[] { "Auto Recovery Off", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, edit: b => b.Input = b.Input with { Mode = RecoveryMode.Off })) };
        yield return new object[] { "Auto Recovery Off", (Func<RecoveryInput>)(() => Input("Cam", CameraHealth.Offline, policy: RecoveryPolicy.Default with { Enabled = false })) };
    }

    [Theory]
    [MemberData(nameof(Blocks))]
    public void Does_not_power_cycle_when_it_would_be_unsafe_or_pointless(string reason, Func<RecoveryInput> make)
    {
        var engine = new RecoveryEngine();
        engine.Evaluate(T0, new[] { make() });
        var r = engine.Evaluate(T0.AddMinutes(10), new[] { make() });

        Assert.Empty(r.Commands);
        Assert.Equal(reason, engine.StatusOf(make().Hardware.Id).Blocked);
    }

    [Fact]
    public void A_camera_switched_on_individually_is_recovered_even_when_the_console_default_is_off()
    {
        var engine = new RecoveryEngine();
        var off = RecoveryPolicy.Default with { Enabled = false };
        RecoveryInput In() => Input("Cam", CameraHealth.Offline, policy: off, edit: b => b.Input = b.Input with { Mode = RecoveryMode.On });
        engine.Evaluate(T0, new[] { In() });
        Assert.Single(engine.Evaluate(T0.AddMinutes(3), new[] { In() }).Commands);
    }

    [Fact]
    public void Many_cameras_down_on_one_switch_is_treated_as_a_switch_problem()
    {
        var engine = new RecoveryEngine();
        var inputs = new[] { Input("A", CameraHealth.Offline, 1), Input("B", CameraHealth.Offline, 2), Input("C", CameraHealth.Offline, 3), Input("D", CameraHealth.Online, 4) };
        engine.Evaluate(T0.AddMinutes(-1), inputs.Select(i => i with { Health = CameraHealth.Online }).ToArray());

        var first = engine.Evaluate(T0, inputs);
        Assert.Single(first.Notices, n => n.Kind == NoticeKind.Outage);
        var later = engine.Evaluate(T0.AddMinutes(10), inputs);

        Assert.Empty(later.Commands);
        Assert.DoesNotContain(later.Notices, n => n.Kind == NoticeKind.Outage);
        Assert.Equal("Many Cameras Offline on Warehouse East", engine.StatusOf(NameGuid("A")).Blocked);
    }

    [Fact]
    public void Cameras_that_fail_one_by_one_are_not_an_outage()
    {
        var engine = new RecoveryEngine();
        var policy = RecoveryPolicy.Default with { MaxAttempts = 1 };
        var a = Input("A", CameraHealth.Offline, 1, policy: policy);
        engine.Evaluate(T0, new[] { a });
        engine.Evaluate(T0.AddMinutes(3), new[] { a });
        engine.Evaluate(T0.AddMinutes(7), new[] { a }); // A is now Failed and no longer counts.

        var b = Input("B", CameraHealth.Offline, 2, policy: policy);
        var c = Input("C", CameraHealth.Offline, 3, policy: policy);
        engine.Evaluate(T0.AddMinutes(20), new[] { a, b });
        engine.Evaluate(T0.AddMinutes(30), new[] { a, b, c });

        var r = engine.Evaluate(T0.AddMinutes(33), new[] { a, b, c });
        Assert.Contains(r.Commands, x => x.HardwareId == c.Hardware.Id);
        Assert.DoesNotContain(r.Notices, n => n.Kind == NoticeKind.Outage);
    }

    [Fact]
    public void A_few_cameras_of_a_large_recorder_across_switches_are_not_a_recorder_outage()
    {
        var engine = new RecoveryEngine();
        Guid rs = Guid.NewGuid();
        RecoveryInput On(string name, int port, string mac, CameraHealth h)
        {
            var sw = Switch() with { Mac = mac };
            return Input(name, h, port, sw: sw, edit: b => b.Input = b.Input with
            {
                Hardware = b.Input.Hardware with { RecordingServerId = rs, RecordingServerName = "Recorder 1" },
                Link = b.Input.Link with { SwitchMac = mac },
            });
        }

        var inputs = new List<RecoveryInput> { On("A", 1, "aa:00:00:00:00:01", CameraHealth.Offline), On("B", 1, "aa:00:00:00:00:02", CameraHealth.Offline), On("C", 1, "aa:00:00:00:00:03", CameraHealth.Offline) };
        for (int i = 0; i < 10; i++) inputs.Add(On("Ok" + i, 2 + i % 6, "aa:00:00:00:00:0" + (1 + i % 3), CameraHealth.Online));

        engine.Evaluate(T0, inputs);
        Assert.Equal(3, engine.Evaluate(T0.AddMinutes(3), inputs).Commands.Count);
    }

    [Fact]
    public void Most_of_a_recorder_going_down_together_across_switches_is_a_recorder_outage()
    {
        var engine = new RecoveryEngine();
        Guid rs = Guid.NewGuid();
        var inputs = new[] { "aa:00:00:00:00:01", "aa:00:00:00:00:02", "aa:00:00:00:00:03" }
            .Select((mac, i) => Input("Cam" + i, CameraHealth.Offline, 1, sw: Switch() with { Mac = mac }, edit: b => b.Input = b.Input with
            {
                Hardware = b.Input.Hardware with { RecordingServerId = rs, RecordingServerName = "Recorder 1" },
                Link = b.Input.Link with { SwitchMac = mac },
            }))
            .ToList();
        engine.Evaluate(T0.AddMinutes(-1), inputs.Select(i => i with { Health = CameraHealth.Online }).ToArray());

        var first = engine.Evaluate(T0, inputs);
        var outage = Assert.Single(first.Notices, n => n.Kind == NoticeKind.Outage);
        Assert.Null(outage.SwitchMac);
        Assert.NotNull(outage.AnySwitchMac);
        Assert.Empty(engine.Evaluate(T0.AddMinutes(5), inputs).Commands);
        Assert.Equal("Many Cameras Offline on Recorder 1", engine.StatusOf(inputs[0].Hardware.Id).Blocked);
    }

    [Fact]
    public void Two_cameras_down_on_one_switch_are_still_recovered()
    {
        var engine = new RecoveryEngine();
        var inputs = new[] { Input("A", CameraHealth.Offline, 1), Input("B", CameraHealth.Offline, 2) };
        engine.Evaluate(T0, inputs);
        Assert.Equal(2, engine.Evaluate(T0.AddMinutes(3), inputs).Commands.Count);
    }

    [Fact]
    public void Stops_at_the_hourly_limit()
    {
        var engine = new RecoveryEngine();
        var policy = RecoveryPolicy.Default with { HourlyLimit = 2, OutageLimit = 50 };
        var inputs = new[] { Input("A", CameraHealth.Offline, 1, policy: policy), Input("B", CameraHealth.Offline, 2, policy: policy), Input("C", CameraHealth.Offline, 3, policy: policy) };
        engine.Evaluate(T0, inputs);

        var r = engine.Evaluate(T0.AddMinutes(3), inputs);

        Assert.Equal(2, r.Commands.Count);
        Assert.Equal("Hourly Limit Reached", engine.StatusOf(NameGuid("C")).Blocked);
    }

    [Fact]
    public void A_manual_power_cycle_holds_off_automatic_attempts_until_the_camera_had_time_to_start()
    {
        var engine = new RecoveryEngine();
        engine.Evaluate(T0, new[] { Input("Cam", CameraHealth.Offline) });
        engine.RecordManualCycle(NameGuid("Cam"), T0.AddMinutes(2));

        Assert.Empty(engine.Evaluate(T0.AddMinutes(3), new[] { Input("Cam", CameraHealth.Offline) }).Commands);
        Assert.Empty(engine.Evaluate(T0.AddMinutes(5.9), new[] { Input("Cam", CameraHealth.Offline) }).Commands);
        Assert.Single(engine.Evaluate(T0.AddMinutes(6), new[] { Input("Cam", CameraHealth.Offline) }).Commands);
    }

    [Fact]
    public void A_stale_online_state_right_after_a_manual_cycle_is_not_taken_as_recovery()
    {
        var engine = new RecoveryEngine();
        engine.Evaluate(T0, new[] { Input("Cam", CameraHealth.Online) });
        engine.RecordManualCycle(NameGuid("Cam"), T0);

        // The first state after the cycle is still the old "Online"; then the camera is seen rebooting.
        Assert.Empty(engine.Evaluate(T0.AddSeconds(10), new[] { Input("Cam", CameraHealth.Online) }).Notices);
        Assert.Equal(RecoveryPhase.Starting, engine.StatusOf(NameGuid("Cam")).Phase);
        engine.Evaluate(T0.AddSeconds(30), new[] { Input("Cam", CameraHealth.Offline) });

        // A slow camera still booting after the offline delay is not power cycled again.
        Assert.Empty(engine.Evaluate(T0.AddMinutes(3.5), new[] { Input("Cam", CameraHealth.Offline) }).Commands);
        var back = engine.Evaluate(T0.AddMinutes(3.8), new[] { Input("Cam", CameraHealth.Online) });
        Assert.True(Assert.Single(back.Notices, n => n.Kind == NoticeKind.Recovered).AfterManualCycle);
    }

    [Fact]
    public void A_camera_that_keeps_failing_is_not_power_cycled_all_day()
    {
        var engine = new RecoveryEngine();
        var policy = RecoveryPolicy.Default with { MaxAttempts = 2, HourlyLimit = 100 };
        int cycles = 0;
        DateTimeOffset t = T0;
        for (int episode = 0; episode < 8; episode++)
        {
            engine.Evaluate(t, new[] { Input("Flaky", CameraHealth.Offline, policy: policy) });
            cycles += engine.Evaluate(t.AddMinutes(3), new[] { Input("Flaky", CameraHealth.Offline, policy: policy) }).Commands.Count;
            engine.Evaluate(t.AddMinutes(4), new[] { Input("Flaky", CameraHealth.Online, policy: policy) });
            t = t.AddMinutes(10);
        }

        Assert.Equal(2 * RecoveryEngine.DailyEpisodes, cycles);
        engine.Evaluate(t, new[] { Input("Flaky", CameraHealth.Offline, policy: policy) });
        engine.Evaluate(t.AddMinutes(3), new[] { Input("Flaky", CameraHealth.Offline, policy: policy) });
        Assert.Equal("Daily Limit Reached", engine.StatusOf(NameGuid("Flaky")).Blocked);

        // A day later it is allowed again.
        var later = engine.Evaluate(T0.AddDays(1).AddHours(2), new[] { Input("Flaky", CameraHealth.Offline, policy: policy) });
        Assert.Single(later.Commands);
    }

    [Fact]
    public void Cameras_left_hung_after_a_switch_outage_are_recovered_once_the_rest_are_back()
    {
        var engine = new RecoveryEngine();
        CameraHealth[] health = Enumerable.Repeat(CameraHealth.Online, 10).ToArray();
        RecoveryInput[] Now() => health.Select((h, i) => Input("Cam" + (i + 1), h, i + 1)).ToArray();

        // Four cameras drop together: the switch is suspected.
        engine.Evaluate(T0.AddMinutes(-1), Now());
        for (int i = 0; i < 4; i++) health[i] = CameraHealth.Offline;
        Assert.Single(engine.Evaluate(T0, Now()).Notices, n => n.Kind == NoticeKind.Outage);
        health[0] = CameraHealth.Online;
        Assert.Empty(engine.Evaluate(T0.AddMinutes(5), Now()).Commands);
        Assert.Empty(engine.Evaluate(T0.AddMinutes(19), Now()).Commands);

        // The hold ends and most of the switch is fine: the three still down are power cycled.
        var r = engine.Evaluate(T0.AddMinutes(21), Now());
        Assert.Equal(3, r.Commands.Count);
        Assert.DoesNotContain(r.Notices, n => n.Kind == NoticeKind.Outage);
    }

    [Fact]
    public void A_switch_with_most_cameras_still_down_stays_left_alone()
    {
        var engine = new RecoveryEngine();
        var inputs = Enumerable.Range(1, 4).Select(i => Input("Cam" + i, i <= 3 ? CameraHealth.Offline : CameraHealth.Online, i)).ToArray();
        engine.Evaluate(T0.AddMinutes(-1), inputs.Select(i => i with { Health = CameraHealth.Online }).ToArray());
        engine.Evaluate(T0, inputs);
        Assert.Empty(engine.Evaluate(T0.AddHours(2), inputs).Commands);
    }

    [Fact]
    public void Recovery_after_a_manual_cycle_is_reported_as_manual()
    {
        var engine = new RecoveryEngine();
        engine.Evaluate(T0, new[] { Input("Cam", CameraHealth.Online) });
        engine.RecordManualCycle(NameGuid("Cam"), T0);
        engine.Evaluate(T0.AddSeconds(20), new[] { Input("Cam", CameraHealth.Offline) });

        var r = engine.Evaluate(T0.AddMinutes(2), new[] { Input("Cam", CameraHealth.Online) });

        var n = Assert.Single(r.Notices, x => x.Kind == NoticeKind.Recovered);
        Assert.True(n.AfterManualCycle);
    }

    [Fact]
    public void Multi_sensor_hardware_is_offline_only_when_no_channel_responds()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), unused = Guid.NewGuid();
        var hw = new XpHardware { Id = Guid.NewGuid(), Cameras = new[] { new XpCamera(a, "1", true), new XpCamera(b, "2", true), new XpCamera(unused, "3", false) } };
        CameraInventory Inv(CameraHealth sa, CameraHealth sb) => new() { Hardware = new[] { hw }, CameraStates = new Dictionary<Guid, CameraHealth> { [a] = sa, [b] = sb, [unused] = CameraHealth.Offline } };

        Assert.Equal(CameraHealth.Online, Inv(CameraHealth.Online, CameraHealth.Offline).HealthOf(hw));
        Assert.Equal(CameraHealth.Offline, Inv(CameraHealth.Offline, CameraHealth.Offline).HealthOf(hw));
        Assert.Equal(CameraHealth.Unknown, Inv(CameraHealth.Offline, CameraHealth.Unknown).HealthOf(hw));
        Assert.Equal(CameraHealth.Unknown, new CameraInventory { Hardware = new[] { hw }, CameraStates = Inv(CameraHealth.Offline, CameraHealth.Offline).CameraStates, UnavailableRecorders = new[] { Guid.Empty } }.HealthOf(hw));
    }

    [Fact]
    public void Cameras_already_offline_when_first_seen_are_not_an_outage_and_are_recovered_one_by_one()
    {
        // The first start, or a restart with nothing remembered: when these went offline is unknown.
        var engine = new RecoveryEngine();
        var inputs = new[] { Input("A", CameraHealth.Offline, 1), Input("B", CameraHealth.Offline, 2), Input("C", CameraHealth.Offline, 3) };

        Assert.DoesNotContain(engine.Evaluate(T0, inputs).Notices, n => n.Kind == NoticeKind.Outage);
        var r = engine.Evaluate(T0.AddMinutes(3), inputs);

        Assert.Equal(3, r.Commands.Count);
        Assert.DoesNotContain(r.Notices, n => n.Kind == NoticeKind.Outage);
    }

    [Fact]
    public void A_restart_with_memory_keeps_given_up_cameras_given_up_and_raises_no_outage()
    {
        var policy = RecoveryPolicy.Default with { MaxAttempts = 1 };
        RecoveryInput[] All(CameraHealth a, CameraHealth b, CameraHealth c, CameraHealth d) => new[]
        {
            Input("A", a, 1, policy: policy), Input("B", b, 2, policy: policy), Input("C", c, 3, policy: policy), Input("D", d, 4, policy: policy),
        };

        var before = new RecoveryEngine();
        before.Evaluate(T0, All(CameraHealth.Online, CameraHealth.Online, CameraHealth.Online, CameraHealth.Online));
        // A, B and C fail one by one, are power cycled once each and given up on.
        before.Evaluate(T0.AddMinutes(10), All(CameraHealth.Offline, CameraHealth.Online, CameraHealth.Online, CameraHealth.Online));
        before.Evaluate(T0.AddMinutes(20), All(CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Online, CameraHealth.Online));
        before.Evaluate(T0.AddMinutes(30), All(CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Online));
        for (int m = 31; m <= 60; m++) before.Evaluate(T0.AddMinutes(m), All(CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Online));
        Assert.All(new[] { "A", "B", "C" }, n => Assert.Equal(RecoveryPhase.Failed, before.StatusOf(NameGuid(n)).Phase));

        // The Event Server restarts.
        var after = new RecoveryEngine();
        after.ImportMemory(NetworkCentral.Core.Text.Json.Parse(before.ExportMemory().ToString()), T0.AddMinutes(65));
        var first = after.Evaluate(T0.AddMinutes(65), All(CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Online));
        var later = after.Evaluate(T0.AddMinutes(75), All(CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Offline, CameraHealth.Online));

        Assert.DoesNotContain(first.Notices, n => n.Kind == NoticeKind.Outage);
        Assert.Empty(first.Commands);
        Assert.Empty(later.Commands);
        Assert.Equal(RecoveryPhase.Failed, after.StatusOf(NameGuid("A")).Phase);
        Assert.Equal(T0.AddMinutes(10), after.StatusOf(NameGuid("A")).OfflineSince);
    }

    [Fact]
    public void After_a_restart_cameras_that_were_working_and_go_down_together_are_still_an_outage()
    {
        var inputs = Enumerable.Range(1, 4).Select(i => Input("Cam" + i, CameraHealth.Online, i)).ToArray();
        var before = new RecoveryEngine();
        before.Evaluate(T0, inputs);

        var after = new RecoveryEngine();
        after.ImportMemory(NetworkCentral.Core.Text.Json.Parse(before.ExportMemory().ToString()), T0.AddMinutes(5));
        var down = inputs.Select((x, i) => i < 3 ? x with { Health = CameraHealth.Offline } : x).ToArray();

        Assert.Single(after.Evaluate(T0.AddMinutes(5), down).Notices, n => n.Kind == NoticeKind.Outage);
    }

    [Fact]
    public void The_daily_limit_and_a_camera_waiting_to_start_survive_a_restart()
    {
        var engine = new RecoveryEngine();
        engine.Evaluate(T0, new[] { Input("Cam", CameraHealth.Online) });
        engine.Evaluate(T0.AddMinutes(1), new[] { Input("Cam", CameraHealth.Offline) });
        Assert.Single(engine.Evaluate(T0.AddMinutes(4), new[] { Input("Cam", CameraHealth.Offline) }).Commands);

        var after = new RecoveryEngine();
        after.ImportMemory(NetworkCentral.Core.Text.Json.Parse(engine.ExportMemory().ToString()), T0.AddMinutes(5));
        var status = after.StatusOf(NameGuid("Cam"));

        Assert.Equal(RecoveryPhase.Starting, status.Phase);
        Assert.Equal(1, status.Attempts);
        Assert.Equal(T0.AddMinutes(4), status.LastCycleAt);
        Assert.Equal(1, after.AutoCyclesInLastHour(Console));
    }

    [Fact]
    public void Unreadable_memory_parts_are_skipped()
    {
        var engine = new RecoveryEngine();
        engine.ImportMemory(NetworkCentral.Core.Text.Json.Parse(
            "{\"working\":[\"nope\"],\"tracks\":{\"x\":{\"phase\":\"Failed\"},\"" + Guid.NewGuid() + "\":{\"phase\":\"Bogus\"}},\"cycles\":{\"y\":[1]},\"auto\":[{\"at\":\"soon\"}]}"), T0);
        Assert.Equal(0, engine.AutoCyclesInLastHour(Console));
        Assert.Equal("{\"working\":[],\"tracks\":{},\"cycles\":{},\"auto\":[]}", engine.ExportMemory().ToString());
    }
}
