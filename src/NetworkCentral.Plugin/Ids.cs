using System;
using System.Collections.Generic;
using NetworkCentral.Core.Service;

namespace NetworkCentral.Plugin
{
    /// <summary>Fixed ids. Never change one after release: XProtect stores them in its configuration and rules.</summary>
    internal static class Ids
    {
        public static readonly Guid Plugin = new Guid("a4c570c2-b874-4fd0-90e5-d7a3ff6ec300");
        public static readonly Guid ControllerKind = new Guid("0a06665f-cb11-44b7-81f6-5528ce9f9d3a");
        public static readonly Guid EventServerPlugin = new Guid("f4f3b3c9-e905-4898-8eae-1b5ec32a1123");
        public static readonly Guid WorkSpace = new Guid("6d30d1ae-8afa-4d49-a9ba-c0b6617442f4");
        public static readonly Guid ViewItem = new Guid("1e1033f4-2433-4c0b-a824-e38ba3d823ef");
        public static readonly Guid Toolbar = new Guid("5081015f-d1bd-4d54-a09e-1eb232dff2d7");

        /// <summary>Where the Event Server publishes the public key the Management Client encrypts secrets with.</summary>
        public static readonly Guid KeyOptions = new Guid("25625cae-3da7-423c-aa2d-c6216b0cc3a5");

        public static readonly Guid EventGroup = new Guid("30662a3b-4f87-493b-9a71-7fff06f32777");

        /// <summary>Role permissions administrators grant in the Management Client.</summary>
        public const string ActionRead = "GENERIC_READ";
        public const string ActionWrite = "GENERIC_WRITE";
        public const string ActionPowerCycle = "POWER_CYCLE";
    }

    /// <summary>The XProtect events the plugin raises. Rules and alarm definitions select them by these names.</summary>
    internal static class EventCatalog
    {
        public sealed class Entry
        {
            public Entry(NetworkEventKind kind, Guid id, string name, bool cameraSource, ushort priority)
            {
                Kind = kind;
                Id = id;
                Name = name;
                CameraSource = cameraSource;
                Priority = priority;
            }

            public NetworkEventKind Kind { get; }

            public Guid Id { get; }

            /// <summary>Title Case; also the event message XProtect matches alarm definitions on.</summary>
            public string Name { get; }

            /// <summary>True when the event's source is the camera, so an alarm opens its video.</summary>
            public bool CameraSource { get; }

            public ushort Priority { get; }
        }

        public static readonly IReadOnlyList<Entry> All = new[]
        {
            new Entry(NetworkEventKind.CameraPowerCycled, new Guid("30662a3b-4f87-493b-9a71-7fff06f32701"), "Camera Power Cycled", true, 3),
            new Entry(NetworkEventKind.CameraRecovered, new Guid("30662a3b-4f87-493b-9a71-7fff06f32702"), "Camera Recovered", true, 3),
            new Entry(NetworkEventKind.CameraRecoveryFailed, new Guid("30662a3b-4f87-493b-9a71-7fff06f32703"), "Camera Recovery Failed", true, 1),
            new Entry(NetworkEventKind.PowerCycleFailed, new Guid("30662a3b-4f87-493b-9a71-7fff06f32704"), "Power Cycle Failed", true, 2),
            new Entry(NetworkEventKind.ManyCamerasOffline, new Guid("30662a3b-4f87-493b-9a71-7fff06f32705"), "Many Cameras Offline", false, 1),
            new Entry(NetworkEventKind.SwitchOffline, new Guid("30662a3b-4f87-493b-9a71-7fff06f32706"), "Switch Offline", false, 1),
            new Entry(NetworkEventKind.SwitchOnline, new Guid("30662a3b-4f87-493b-9a71-7fff06f32707"), "Switch Online", false, 3),
            new Entry(NetworkEventKind.ControllerUnreachable, new Guid("30662a3b-4f87-493b-9a71-7fff06f32708"), "Network Controller Unreachable", false, 2),
            new Entry(NetworkEventKind.ControllerConnected, new Guid("30662a3b-4f87-493b-9a71-7fff06f32709"), "Network Controller Connected", false, 3),
        };

        public static Entry Of(NetworkEventKind kind)
        {
            foreach (Entry e in All)
            {
                if (e.Kind == kind) return e;
            }

            throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
