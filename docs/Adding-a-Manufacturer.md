# Adding a manufacturer

Network Central keeps everything that is not about reaching the equipment in shared code: matching cameras to ports, automatic recovery and its safety rules, the Smart Client screens, XProtect events, permissions and secrets. A manufacturer only has to do two things: **read** the network into the shared model, and **power cycle** one PoE port.

## The pieces

| Piece | Where | What it does |
|---|---|---|
| `INetworkVendor` | `src/NetworkCentral.Core/Vendors/NetworkVendor.cs` | The contract: id, name, which settings are secret, a settings check, and `Connect`. |
| `INetworkSource` | `src/NetworkCentral.Core/Network/INetworkSource.cs` | What `Connect` returns: `ReadAsync` gives a `NetworkSnapshot`, `PowerCycleAsync` power cycles a port. |
| `NetworkSnapshot` and friends | `src/NetworkCentral.Core/Network/NetworkModel.cs` | The shared model: devices (switches), ports, clients. |
| `NetworkSourceException` | `INetworkSource.cs` | Throw it for failures you can explain (unreachable, sign-in refused). Its message is shown to administrators as is. |
| `CertificatePin` | `src/NetworkCentral.Core/Transport/CertificatePin.cs` | HTTPS trust for equipment with self-signed certificates: Windows-trusted, or the SHA-256 an administrator trusted. |
| `IConnectionPanel` | `src/NetworkCentral.Plugin/Vendors/VendorCatalog.cs` | The Management Client panel for the connection settings, with a connection test. |
| `VendorCatalog` | same file | Registers the manufacturer and its panel. Two lines per manufacturer. |

UniFi is the worked example: `src/NetworkCentral.Vendors.Unifi` and `src/NetworkCentral.Plugin/Vendors/Unifi/UnifiConnectionPanel.cs`.

## Steps

1. **Project.** Add `src/NetworkCentral.Vendors.<Name>` (netstandard2.0, reference Core only, no NuGet packages: the plugin runs inside XProtect's processes, and every extra assembly risks a version clash). Add it to `NetworkCentral.slnx` and reference it from `NetworkCentral.Plugin` and `tests/NetworkCentral.Tests`. `build.ps1` stages every `NetworkCentral.Vendors.*.dll` by itself.
2. **The vendor class.** Implement `INetworkVendor`:
   - `Id`: lower case, stored on every controller item. **Never change it** after release.
   - Setting names: these are the item property names, also stored forever. `Address` (`ControllerSettings.Address`) is shared: every manufacturer has one and it is shown on the Overview.
   - `SecretSettings`: names of the settings to store encrypted, with how to call them in a sentence ("password"). Only the Event Server can read them back.
   - `Check`: return a sentence for the administrator when something required is missing, otherwise null.
   - `Connect`: return a source; do not touch the network here. Connect lazily in `ReadAsync`.
3. **Reading** (`ReadAsync`), mapped onto the shared model:
   - Each switch is a `NetworkDevice` with a MAC (normalized by `Mac.Normalize`), name, model, online state, and its ports.
   - Each port is a `NetworkPort` with a unique `Index` per switch, link state and speed, `Connector` (start it with "SFP" for SFP cages; the faceplate uses it), PoE state and watts, and `IsUplink` for ports towards another switch or the core.
   - Each client is a `NetworkClient` with MAC, IP if known, and `SwitchMac` + `Port` when known: that is how cameras are matched to ports. Set `HasPortDetail` true only when clients carry their port; otherwise say why in `PortDetailProblem`.
   - Read only. Network Central decides what to show; the source should not filter.
4. **Power cycling** (`PowerCycleAsync`): turn PoE off on the port, wait a few seconds, turn it on, and only return once the switch accepted both. Throw `NetworkSourceException` with an administrator-readable message when the switch refuses.
5. **Management Client panel.** Add `src/NetworkCentral.Plugin/Vendors/<Name>/<Name>ConnectionPanel.cs` implementing `IConnectionPanel`, built from `AdminLayout` so it lines up with the rest of the page. Never show a saved secret; say that one is saved. Use `CertificatePin` in the connection test and offer the fingerprint to trust, as the UniFi panel does.
6. **Register** both in `VendorCatalog.RegisterAll` and `VendorCatalog.CreatePanel`.
7. **Faceplates.** Add the models' port layouts to `src/NetworkCentral.Core/Network/PortLayout.cs`, measured from the manufacturer's own front-panel images, never from memory. Unknown models fall back to a generic rack layout.
8. **Tests.** Parser tests on recorded responses (with made-up names and addresses, never a customer's), a `Check` test, and a power cycle test against a fake handler.

## Things the shared model may need

- **Port names.** Ports are numbered with one integer today, and screens say "Port 7". Equipment that names ports by chassis, slot and port (`1/1/5`) needs a display label next to the index: add `NetworkPort.Label` and `PortView.Label`, show the label wherever a port is named, and let the Management Client's *Set Port On* accept it. Do this together with the first manufacturer that needs it.
- **One switch per controller.** Manufacturers without a central controller are added one switch per controller item. Nothing else changes: a controller with one switch is already supported.

## Alcatel-Lucent Enterprise OmniSwitch (next)

Notes for the next manufacturer. Everything below is to be confirmed on the actual switch before code relies on it; the model and AOS version matter.

- **Controller:** each OmniSwitch (or each stack/virtual chassis) is its own controller item. OmniVista is a possible later option for many switches at once.
- **Ports** are named `chassis/slot/port` on AOS 8 (`1/1/5`) and `slot/port` on AOS 6 (`1/5`): needs the port label above.
- **Access** (to confirm): the AOS web services REST API over HTTPS with a local account, or the CLI over SSH. Candidate commands, to check on the switch: `show mac-learning` (which MAC is on which port), `show lanpower slot 1/1` (PoE state and watts per port), `show lldp remote-system` (uplinks to other switches), `lanpower port 1/1/5 admin-state disable` / `enable` (power cycle, AOS 8).
- **Standard MIBs** as an alternative that would also serve other manufacturers: IF-MIB (ports), POWER-ETHERNET-MIB (`pethPsePortAdminEnable` to power cycle), Q-BRIDGE-MIB (MAC to port), LLDP-MIB (uplinks). It needs an SNMP implementation without packages, and SNMPv3 for writes on a secured network.
- **Certificates:** expect a self-signed certificate; use `CertificatePin`.
- **To collect first:** model, AOS version, whether web services are enabled, and a read-only account plus one allowed to change PoE (`lanpower`).
