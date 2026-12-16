# Administrator Guide

Network Central for XProtect, version 0.10.2 (Solutions Central). Earlier versions were called *UniFi Network for Milestone XProtect*; upgrading is covered in section 2.

## 1. Before you start

You need XProtect with an Event Server, Management Client and Smart Client. The plugin is built against the 2026 R1 SDK.

Network Central reaches the switches through a **network controller**: what you add in the Management Client for each management point of your network. This version supports **Ubiquiti UniFi**; other manufacturers follow.

### Ubiquiti UniFi

- A UniFi console running UniFi Network 9.0 or later: a Dream Machine, Cloud Gateway, Cloud Key Gen2+ or UniFi OS Server, or a self-hosted UniFi Network Application.
- A network path from the Event Server to the console on HTTPS. That is port 443 on UniFi OS consoles, or 8443 for a self-hosted application.

#### Create an API key

1. Sign in to UniFi Network.
2. Open **Settings → Control Plane → Integrations**.
3. Create an API key. Name it after the XProtect system, and copy the key.

#### Optional: a local account

Some UniFi Network versions do not share two things with an API key: which switch port each client is on, and the watts per port. The plugin tests this itself and tells you in the Management Client.

If it is not shared, add a **local** UniFi account (not a UI.com cloud account) without two-step verification:

- A **View Only** role is enough to read port detail.
- **Site Admin** is needed only on Network versions too old for the Integration API's power cycle action.

Without either, set each camera's port by hand on the controller's Cameras list.

## 2. Install

Run `NetworkCentral-0.10.2.msi` on:

1. **The Event Server**, then restart the *Milestone XProtect Event Server* service once.
2. **Every computer with the Management Client.**
3. **Every computer with the Smart Client.**

Each installs into `C:\Program Files\Milestone\MIPPlugins\NetworkCentral`. Restart the clients after installing.

**Upgrading from UniFi Network 0.9.x:** run the same MSI the same way. It replaces the old install (`MIPPlugins\XpUnifi` is removed). Controllers, their settings and saved API keys, role permissions, rules and alarm definitions all keep working. When the Event Server starts, it copies `%ProgramData%\XpUnifi` to `%ProgramData%\NetworkCentral` once; the old folder can be deleted after a while.

## 3. Add a network controller

1. In the Management Client, open **Devices → Network Central**, then right-click and choose **Add**.
2. Fill in **Name** (for example *Main Site Network*) and choose the **Manufacturer**. The rest of the connection settings depend on the manufacturer.

For **Ubiquiti UniFi**:

1. Fill in:
   - **Address:** the console's IP address or host name. Add `:8443` for a self-hosted application.
   - **API Key:** paste the key. It is encrypted for the Event Server before it is saved, and the Management Client cannot read it back.
   - **Site:** leave empty unless the console has several sites.
   - **Local User Name / Password:** only if the test says port detail needs them.
2. Click **Test Connection**.
   - UniFi consoles usually have a certificate Windows does not trust. The test then shows the certificate's SHA-256 fingerprint.
   - Compare it with the fingerprint your browser shows for the console, tick **Trust this certificate**, and test again.
3. **Save.** The Event Server picks up the change within a few seconds.

> If saving says the Event Server did not answer, the plugin is not running there yet. Install it on the Event Server and restart the service, then save again. Secrets are only ever stored encrypted.

## 4. Automatic recovery

The default settings are on the controller item, under **Automatic Recovery**:

| Setting | Default | Meaning |
|---|---|---|
| Power Cycle Cameras That Stop Responding | On | Turns the feature on or off for this controller. |
| Wait Before Power Cycling | 3 minutes | How long a camera must be offline first. |
| Time to Start | 4 minutes | How long to give the camera to start before trying again. |
| Attempts | 2 | Power cycles before reporting *Camera Recovery Failed*. |
| Switch Outage | 3 cameras | This many cameras on one switch going offline together (within 2 minutes) is treated as a switch problem, and none of them is power cycled. After 20 minutes, if most of the switch's cameras are back, the ones still offline are recovered one by one. |
| Hourly Limit | 10 | The most automatic power cycles per hour. |
| (fixed) | 3 × Attempts per camera per day | A camera that keeps failing again after being power cycled is left for a person. |

The **Cameras** list on the same page shows every camera, where it is connected, and how that was found. For each camera you can:

- Set **Auto Recovery** to *On* or *Off*, overriding the controller setting.
- **Set Port On** a switch and port by hand. Use this for cameras the controller cannot place. Every switch on the controller is offered here, by name only.

The plugin never power cycles uplinks, ports that feed another switch or access point, ports without PoE, ports that also power a working device, or anything while XProtect or UniFi cannot give a reliable answer. The Smart Client shows the reason for each camera it will not power cycle.

## 5. Permissions

In **Security → Roles**, pick a role and open the **Network Central** tab. Grant per network controller:

- **Read:** see the Network tab.
- **Edit:** change the controller's settings, and arrange the order of the switches on the Switches page.
- **Power Cycle Ports:** use Power Cycle in the Network tab and on camera views.

The Power Cycle button appears only for users who have this permission. The drag handles on the Switches page appear only for users with Edit.

## 6. Events and alarms

The plugin raises these events. They are listed under **Network Central** in Rules and in Alarm Definitions:

| Event | Source | Typical use |
|---|---|---|
| Camera Recovery Failed | The camera | Alarm: send someone. The alarm shows the camera. |
| Many Cameras Offline | Network controller | Alarm: switch or uplink problem. |
| Switch Offline / Switch Online | Network controller | Alarm or notification. |
| Network Controller Unreachable / Connected | Network controller | Notification. Nothing is power cycled while the controller is unreachable. |
| Camera Power Cycled | The camera | Logging, or a bookmark rule. |
| Camera Recovered | The camera | Close the loop on a power cycle. |
| Power Cycle Failed | The camera | The controller refused the request. Check its settings. |

The event's custom tag carries the full sentence, for example: *Loading Dock 3 stopped responding and was power cycled automatically (port 3 on Warehouse East).*

## 7. Smart Client

The plugin shows only the switches that XProtect devices are on, and those devices. Other network devices are never shown or named. A camera port that also powers something else says only "another device". Only ports with an XProtect device can be power cycled.

- **Network tab:** Overview, Cameras, Switches and Activity.
- **Switches page:** under each switch's name, its PoE use against its budget: cameras in blue, other devices in grey (a total; they are never named). The figure turns amber from 85% of the budget and red from 95%, when ports may be refused power. Switches that do not report a budget show only the watts in use. Each switch's ports are laid out as on the front of that model (for example blocks of six on a Pro 24, one row on a Pro Max 24, the LAN block, WAN port and SFP+ ports of a UDM Pro). Click a port to pick it; one line under the ports names it (with "+ 1 More" when several XProtect devices share the port; hover for all names) and offers Power Cycle Port, and its details are in the list below. Users with Edit can drag the switches into the order of the rack, or move the selected switch with Alt+Up and Alt+Down. The order is saved on the Event Server and is the same for everyone.
- **Lists:** every column in the Cameras, Switches and Activity lists can be resized by dragging the dividers in the header; double-click a divider to reset its column. Widths are remembered for each Windows user on each PC, in `%LocalAppData%\NetworkCentral\layout.txt`.
- **Camera views (Live and Playback):** a Power Cycle button on the camera toolbar. It asks before anything happens.

Every power cycle is logged with the operator's XProtect user name.

## 8. Troubleshooting

| Symptom | What to check |
|---|---|
| Network tab says *Connecting to the Event Server* | Is the plugin installed on the Event Server? Was the service restarted after installing? |
| *The API key was refused* | Create a new key; keys are per console. |
| *The console's certificate is not trusted* | Use Test Connection and trust the fingerprint. If the console's certificate changes later, trust it again. |
| *Port detail ... not shared with an API key* | Add a local account, or set ports by hand. |
| *The saved API key was encrypted for a different Event Server* | The Event Server was moved or rebuilt. Enter the API key and password again, then save. |
| A camera shows *Not Found on the Network* | It may sit behind an unmanaged switch or injector. Set its port by hand, or check its IP address in XProtect. |

Files on the Event Server, in `C:\ProgramData\NetworkCentral` (copied once from `C:\ProgramData\XpUnifi` when upgrading from 0.9.x):

- `activity.log`: the activity history as JSON lines, rotated at 2 MB.
- `links-<controller>.json`: the last known port of each camera.
- `recovery.json`: what automatic recovery knows (offline cameras, attempts, limits), so it carries on after a restart.
- `switch-order.json`: the order of the switches on the Switches page. Deleting it puts them back in name order.
- `server-key.bin`: the Event Server's private key, protected by Windows for this machine. Deleting it means re-entering secrets.

The plugin writes errors to the XProtect MIP log of each application, under the prefix `NetworkCentral.`.

## 9. Security notes

- Secrets are encrypted with RSA-OAEP for the Event Server's key. The configuration database never holds them in readable form.
- Permission to power cycle, and to arrange the switches, is checked in the Smart Client, from the XProtect role. The Event Server records the requesting user but does not check the role again. Treat the XProtect message bus as trusted, as other MIP plugins do.
- Self-signed certificates are accepted only when their exact SHA-256 fingerprint was trusted by an administrator.
