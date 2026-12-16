# Network Central for XProtect

An XProtect plugin that shows the network switches behind the cameras and can power cycle a camera's PoE port, on an operator's request or automatically when the camera stops responding. By Solutions Central.

Version 0.10.2, pre-release. Earlier versions were called *UniFi Network for Milestone XProtect* (0.9.x); see [Upgrading from UniFi Network 0.9.x](#upgrading-from-unifi-network-09x).

## Manufacturers

| Manufacturer | Status |
|---|---|
| Ubiquiti UniFi (UniFi OS consoles and the UniFi Network Application) | Supported |
| Alcatel-Lucent Enterprise OmniSwitch | Next |

Everything except reaching the equipment is shared: camera-to-port matching, automatic recovery, the Smart Client screens, events and permissions. Each manufacturer is one project; see [docs/Adding-a-Manufacturer.md](docs/Adding-a-Manufacturer.md).

## What it does

It shows only what XProtect needs: the switches that XProtect devices are plugged into, and those devices. Other things on the network (PCs, phones, displays, access points, a gateway or switch without XProtect devices) are never shown or named. On a switch drawing, their ports appear as plain, unlabeled ports, and only ports with an XProtect device can be power cycled.

- **Network tab in the Smart Client** with four sections:
  - **Overview:** how many cameras are online, the one camera that needs a response, and each switch with XProtect devices on it, with its camera count and the power its cameras draw.
  - **Cameras:** every camera with its switch, port, link speed and PoE watts, plus a Power Cycle button.
  - **Switches:** each switch's ports laid out as on the front of that model, with one line for the picked port, and the switch's PoE use against its budget (cameras and other devices; other devices only as a total). People with Edit drag the switches into rack order, the same for everyone.
  - **Activity:** every power cycle, who asked for it, and how it ended.
  - Every list column can be resized; widths are remembered per Windows user.
- **Power Cycle button on camera views** in Live and Playback. It shows only for cameras on a PoE port that the user may power cycle.
- **Automatic recovery.** When a camera has stopped responding for 3 minutes (configurable), its port is power cycled. If the camera doesn't come back, it is tried again (2 attempts by default), then reported as *Camera Recovery Failed*.
- **XProtect events** for rules and alarms: Camera Power Cycled, Camera Recovered, Camera Recovery Failed, Power Cycle Failed, Many Cameras Offline, Switch Offline, Switch Online, Network Controller Unreachable, Network Controller Connected. Camera events use the camera as their source, so an alarm opens its video.
- **Role permissions:** Read, Edit and Power Cycle Ports, granted per network controller under Roles in the Management Client.

A *network controller* is whatever an administrator adds in the Management Client to reach the switches: a UniFi console, or (for manufacturers without a central controller) a switch itself.

## When it will not power cycle

Automatic recovery refuses, and says why in the Smart Client, when:

- XProtect cannot tell whether the camera is working (its recording server is down, or camera states are stale).
- The network controller has not answered for 90 seconds.
- The camera's port is unknown, it is on Wi-Fi, or its switch is offline.
- The port is an uplink, feeds another switch or access point, has no PoE, or has PoE turned off.
- The port also powers another device that is working.
- Several cameras on one switch went offline within 2 minutes of each other (default 3). That points to the switch or its uplink. After 20 minutes, if most of that switch's cameras are back, the ones still down are treated one by one.
- Most of one recording server's cameras went offline together across several switches. That points to the recorder.
- The hourly limit is reached (10 automatic power cycles per hour by default), or the camera has already had three episodes' worth of automatic power cycles in the last 24 hours (6 by default).
- The same port was power cycled less than 30 seconds ago.
- The camera was just power cycled. For 45 seconds afterwards an "Online" state is treated as possibly stale, so a slow-booting camera is not cycled again.

After an Event Server restart, recovery carries on where it left off: cameras it gave up on stay given up, and the hourly and daily limits keep counting (`recovery.json`). A camera that is already offline the first time Network Central sees it went down at an unknown time, so it is recovered on its own and never counted as part of an outage.

A camera that drops off the controller's client list when it dies keeps its **last known port**, which is when the port matters most. A camera is matched to its port by MAC address (read from the XProtect hardware settings, or learned). An IP address match is accepted only while the camera is responding, so a dead camera's address reused by another device can never move the camera to that device's port. An administrator can set the port by hand.

## How it fits together

```
 Smart Client ──┐                         ┌── Manufacturer (INetworkVendor) ── controller or switch
 (Network tab,  │   XProtect message bus  │     UniFi: Integration API + port detail
  camera button)├──────── Event Server ───┤
 Management ────┘   (view, power cycle,   └── XProtect camera states (ProvideCurrentState)
 Client             public key)               and configuration (hardware, MAC addresses)
 (settings)
```

- The **Event Server** part is the only one that talks to the network equipment, so there is one connection per controller, and recovery keeps running when nobody is signed in. It reads each controller every 15 seconds and camera states every 15 seconds, and decides every 5 seconds.
- A **manufacturer** turns its equipment into one shared model (switches, ports, link, PoE, clients) and power cycles a port. It is chosen per controller item in the Management Client; items saved by 0.9.x are UniFi.
- Clients fetch a compact, versioned view over XProtect's message bus. They poll every 5 seconds while the Network tab is open, and every 30 seconds when only camera buttons need it.
- **Secrets** (API keys, passwords) are encrypted with the Event Server's RSA key before the Management Client saves them. Only that Event Server can read them. Its private key is protected by Windows (DPAPI, machine scope) under `%ProgramData%\NetworkCentral`.
- HTTPS to equipment accepts a certificate Windows trusts, or the one whose SHA-256 fingerprint an administrator trusted. This is shared by every manufacturer (`Core/Transport/CertificatePin`).

### UniFi APIs used

| Need | API |
|---|---|
| Sites, devices, port link and PoE state | Integration API v1 (`/proxy/network/integration/v1/...`) with `X-API-KEY` |
| Power cycle | Integration API port action `POWER_CYCLE`; falls back to `cmd/devmgr power-cycle` on older Network versions |
| Which port each camera is on, watts per port, uplink flags | `api/s/{site}/stat/sta` and `stat/device`. Tried with the API key first, then with the optional local account |

Without port detail, everything still works except automatic camera-to-port matching. The administrator can then set ports by hand.

## Repository

| Path | What |
|---|---|
| `src/NetworkCentral.Core` | Everything shared that does not need XProtect: the manufacturer interface (`Vendors/`), network model, port matching, recovery engine, service, activity log, messages, certificate pinning. netstandard2.0, no package dependencies. |
| `src/NetworkCentral.Vendors.Unifi` | Ubiquiti UniFi: client, parser, `UnifiVendor`. netstandard2.0, no package dependencies. |
| `src/NetworkCentral.Ui` | The Smart Client screens (WPF), with no XProtect dependency. |
| `src/NetworkCentral.Plugin` | The MIP plugin: Event Server background plugin, Management Client item manager and settings page (with each manufacturer's connection panel under `Vendors/`), Smart Client tab and toolbar button. |
| `tests/NetworkCentral.Tests` | xunit tests, including full scenarios on a simulated site. |
| `tools/NetworkCentral.Preview` | Shows the Network tab with a simulated site, or renders it to a PNG. |
| `tools/NetworkCentral.Probe` | Reads a real UniFi console the way the Event Server will. It can power cycle one port, after you confirm. |
| `installer` | WiX 5 MSI that installs into `C:\Program Files\Milestone\MIPPlugins\NetworkCentral`. |

## Build

```powershell
.\build.ps1              # build, test, stage artifacts\plugin\NetworkCentral, build artifacts\NetworkCentral-<version>.msi
.\build.ps1 -Preview     # also open the Network tab on a simulated site
tools\NetworkCentral.Preview\bin\Release\NetworkCentral.Preview.exe --png out.png --section Switches
tools\NetworkCentral.Probe\bin\Release\NetworkCentral.Probe.exe 192.168.1.1      # asks for the API key; prints switches, ports, PoE, clients
```

Requires the .NET SDK (8 or later) on Windows. The MIP SDK comes from NuGet (`MilestoneSystems.VideoOS.Platform` 26.1.2), compiled against but never shipped. Every `NetworkCentral.Vendors.*.dll` the plugin builds is staged automatically.

## Upgrading from UniFi Network 0.9.x

The 0.10.x MSI replaces *UniFi Network for Milestone XProtect* in place (same upgrade code): `MIPPlugins\XpUnifi` is removed and `MIPPlugins\NetworkCentral` installed. Everything XProtect stores keeps working because no XProtect id changed: controller items and their settings, role permissions, rules and alarm definitions using the plugin's events. On first start the Event Server copies `%ProgramData%\XpUnifi` (its key, link memory, switch order and activity history) to `%ProgramData%\NetworkCentral`, so saved API keys stay readable; each Smart Client user's column widths are copied the same way. The old folders are left in place and can be deleted later. As with every version, install it on the Event Server and on every computer with the Smart Client or Management Client.

## Status

Verified on XProtect 2026 R1 with a UDM Pro: loading in the Event Server, Management Client and Smart Client; reading the real site; switch ordering by drag (as UniFi Network 0.9.x). The upgrade from 0.9.3 to 0.10.0 on the lab Event Server: old plugin folder removed, data folder copied, saved API key still readable, controller connected. 0.10.1: build, tests, rendered screens.

Not verified yet: the Management Client page with the Manufacturer field (seen by a person), a real power cycle, alarm definitions using the plugin's camera-sourced events.

See `docs/Administrator-Guide.md` for installation and setup.

## Notes

Network Central is an independent product. It is not made, endorsed or certified by Ubiquiti or Milestone Systems.
UniFi is a trademark of Ubiquiti Inc. Milestone and XProtect are trademarks of Milestone Systems A/S.

## License

Copyright (c) 2026 Solutions Central. All rights reserved. See [LICENSE](LICENSE).

The Outfit font in `src/NetworkCentral.Ui/Fonts` is used under the SIL Open Font License 1.1
(`src/NetworkCentral.Ui/Fonts/OFL.txt`).
