# Changelog

## 0.10.2 — 2026-12-16

First version as Network Central for XProtect (Solutions Central). Earlier versions were called UniFi Network for
Milestone XProtect (0.9.x); this version replaces them in place and keeps their settings.

- Built for more than one switch manufacturer: a shared core with one project per manufacturer. Ubiquiti UniFi is
  the first; the Management Client asks for the manufacturer of each network controller.
- Switches page: switches can be dragged into rack order (or moved with Alt+Up and Alt+Down), the same order for
  everyone; ports are laid out as on the front of each model; the picked port is one line; each switch shows its PoE
  use against its budget, with other devices only as a total.
- Every column in the Cameras, Switches and Activity lists can be resized; widths are remembered per Windows user.
- Automatic recovery remembers its state across Event Server restarts. Cameras already offline when it starts are
  no longer reported as "Many Cameras Offline", and every event it raises has a source XProtect accepts.
