using System;
using System.Collections.Generic;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Network;

namespace NetworkCentral.Core.Recovery
{
    /// <summary>How automatic recovery behaves for one UniFi console. Values outside sensible ranges are clamped.</summary>
    public sealed record RecoveryPolicy
    {
        public static readonly RecoveryPolicy Default = new RecoveryPolicy();

        public bool Enabled { get; init; } = true;

        /// <summary>How long a camera must stay offline before its port is power cycled.</summary>
        public TimeSpan OfflineDelay { get; init; } = TimeSpan.FromMinutes(3);

        /// <summary>How long to give a camera to start after a power cycle before trying again.</summary>
        public TimeSpan StartWait { get; init; } = TimeSpan.FromMinutes(4);

        public int MaxAttempts { get; init; } = 2;

        /// <summary>
        /// When this many cameras on one switch are offline together, the fault is the switch or its uplink,
        /// so no camera on it is power cycled.
        /// </summary>
        public int OutageLimit { get; init; } = 3;

        /// <summary>The most automatic power cycles per hour for this console.</summary>
        public int HourlyLimit { get; init; } = 10;

        public RecoveryPolicy Clamped() => this with
        {
            OfflineDelay = Clamp(OfflineDelay, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(60)),
            StartWait = Clamp(StartWait, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(30)),
            MaxAttempts = Math.Max(1, Math.Min(5, MaxAttempts)),
            OutageLimit = Math.Max(2, Math.Min(50, OutageLimit)),
            HourlyLimit = Math.Max(1, Math.Min(100, HourlyLimit)),
        };

        private static TimeSpan Clamp(TimeSpan v, TimeSpan min, TimeSpan max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>A per-hardware choice made in the Management Client.</summary>
    public enum RecoveryMode
    {
        /// <summary>Follow the console's setting.</summary>
        Default,
        On,
        Off,
    }

    public enum RecoveryPhase
    {
        /// <summary>Responding, or never seen offline.</summary>
        Online,

        /// <summary>Offline and counting down to the first power cycle.</summary>
        Offline,

        /// <summary>Power cycled; waiting for the camera to start.</summary>
        Starting,

        /// <summary>Every attempt was used and the camera is still offline.</summary>
        Failed,
    }

    /// <summary>Everything the engine needs to decide about one piece of hardware.</summary>
    public sealed record RecoveryInput
    {
        public Guid ControllerId { get; init; }

        public XpHardware Hardware { get; init; } = new XpHardware();

        public CameraHealth Health { get; init; }

        public CameraPort Link { get; init; } = new CameraPort();

        /// <summary>The switch on <see cref="CameraPort.SwitchMac"/>, when UniFi reports it.</summary>
        public NetworkDevice? Switch { get; init; }

        public NetworkPort? Port { get; init; }

        /// <summary>False when the UniFi console has not answered recently; nothing is power cycled then.</summary>
        public bool ControllerReachable { get; init; } = true;

        public RecoveryMode Mode { get; init; }

        public RecoveryPolicy Policy { get; init; } = RecoveryPolicy.Default;

        /// <summary>Other working devices powered by the same port. Power cycling would take them down too.</summary>
        public IReadOnlyList<string> SharedWithOnline { get; init; } = Array.Empty<string>();

        public bool AutoEnabled => Mode == RecoveryMode.On || (Mode == RecoveryMode.Default && Policy.Enabled);
    }

    /// <summary>The engine asks the service to power cycle a port.</summary>
    public sealed record PowerCycleCommand(Guid ControllerId, Guid HardwareId, string SwitchMac, int Port, int Attempt);

    public enum NoticeKind
    {
        StoppedResponding,
        RespondingAgain,
        Waiting,
        Recovered,
        GaveUp,
        Outage,
    }

    /// <summary>Something worth writing in the activity log or raising as an XProtect event.</summary>
    public sealed record RecoveryNotice(NoticeKind Kind, Guid? HardwareId, string Detail)
    {
        public int Attempts { get; init; }

        public bool AfterManualCycle { get; init; }

        public string? SwitchMac { get; init; }

        /// <summary>
        /// For an outage across several switches (a recorder): one of them, so the event can name the controller
        /// it belongs to. XProtect rejects events without a source.
        /// </summary>
        public string? AnySwitchMac { get; init; }
    }

    public sealed record RecoveryStatus
    {
        public static readonly RecoveryStatus Online = new RecoveryStatus();

        public RecoveryPhase Phase { get; init; }

        public DateTimeOffset? OfflineSince { get; init; }

        public int Attempts { get; init; }

        public DateTimeOffset? LastCycleAt { get; init; }

        public bool LastCycleManual { get; init; }

        /// <summary>When the next power cycle is due, if nothing changes.</summary>
        public DateTimeOffset? NextActionAt { get; init; }

        /// <summary>Why the engine will not power cycle this hardware right now. Title Case, for a status line.</summary>
        public string? Blocked { get; init; }

        public bool AutoEnabled { get; init; } = true;
    }

    public sealed class RecoveryResult
    {
        public List<PowerCycleCommand> Commands { get; } = new List<PowerCycleCommand>();

        public List<RecoveryNotice> Notices { get; } = new List<RecoveryNotice>();
    }
}
