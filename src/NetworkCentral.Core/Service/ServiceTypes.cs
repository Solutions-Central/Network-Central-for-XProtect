using System;
using System.Collections.Generic;
using NetworkCentral.Core.Linking;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Vendors;

namespace NetworkCentral.Core.Service
{
    /// <summary>A per-hardware choice made in the Management Client.</summary>
    public sealed record DeviceSettings(RecoveryMode Mode, ManualPort? Port);

    /// <summary>One network controller as configured in the Management Client, with its secrets already decrypted.</summary>
    public sealed record ControllerConfig
    {
        public Guid Id { get; init; }

        public string Name { get; init; } = string.Empty;

        /// <summary>The manufacturer (<see cref="INetworkVendor.Id"/>).</summary>
        public string Vendor { get; init; } = NetworkVendors.DefaultId;

        /// <summary>The connection settings, read by the manufacturer's <see cref="INetworkVendor.Connect"/>.</summary>
        public ControllerSettings Settings { get; init; } = ControllerSettings.Empty;

        public string Address => Settings.AddressText;

        public RecoveryPolicy Policy { get; init; } = RecoveryPolicy.Default;

        public IReadOnlyDictionary<Guid, DeviceSettings> Devices { get; init; } = new Dictionary<Guid, DeviceSettings>();

        /// <summary>Set when the configuration cannot be used, for example a key encrypted for another Event Server.</summary>
        public string? Problem { get; init; }

        /// <summary>Changes whenever a connection setting changes, so the connection is rebuilt only then.</summary>
        public string ConnectionKey => string.Join("\u001f", Vendor, Settings.Fingerprint(), Problem ?? string.Empty);
    }

    public enum NetworkEventKind
    {
        CameraPowerCycled,
        CameraRecovered,
        CameraRecoveryFailed,
        PowerCycleFailed,
        ManyCamerasOffline,
        SwitchOffline,
        SwitchOnline,
        ControllerUnreachable,
        ControllerConnected,
    }

    /// <summary>An event to raise in XProtect, where rules and alarms can react to it.</summary>
    public sealed record NetworkEvent(NetworkEventKind Kind, Guid ControllerId, string Subject, string Message)
    {
        public Guid? HardwareId { get; init; }

        /// <summary>The hardware's enabled cameras, so an alarm can show their video.</summary>
        public IReadOnlyList<Guid> CameraIds { get; init; } = Array.Empty<Guid>();

        public string? SwitchMac { get; init; }
    }

    public interface IEventSink
    {
        void Raise(NetworkEvent networkEvent);
    }

    public sealed class NullEventSink : IEventSink
    {
        public static readonly NullEventSink Instance = new NullEventSink();

        public void Raise(NetworkEvent networkEvent)
        {
        }
    }
}
