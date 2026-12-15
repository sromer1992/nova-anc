# Nova ANC

A small Windows tray app that switches the **SteelSeries Arctis Nova Pro Wireless** between ANC, Transparency and Off, without opening SteelSeries GG.

One portable EXE: no installer, account, admin rights, network or settings file.

> Unofficial. Not affiliated with or endorsed by SteelSeries.

<p align="center">
  <img src="docs/anc.png" width="200" alt="ANC on">
  <img src="docs/transparency.png" width="200" alt="Transparency">
  <img src="docs/off.png" width="200" alt="Off">
  <img src="docs/offline.png" width="200" alt="Headset offline">
</p>

## Requirements

- Windows 10 or 11 with .NET Framework 4.8
- Nova Pro Wireless base station connected by **USB** (PC/PlayStation base, USB ID `1038:12E0`)
- Headset turned on and linked to the base (Bluetooth alone isn't enough)

## Build

No SDK needed: the build uses the C# compiler that ships with Windows. In PowerShell, from the repo folder:

```powershell
.\build.ps1 -Test
```

This runs the offline tests and writes `out\NovaANC.exe`, which you can move anywhere. Close the app first if it's running.

## Usage

- Click **Transparency**, **Off** or **ANC**. The window and tray icon take the colour of the mode the base reports back.
- Left-click the tray icon to open the window, right-click it to switch modes from a menu.
- **Esc** hides to the tray, **F5** refreshes, **×** quits. The headset stays in its current mode.

It only changes noise control. ChatMix, EQ, Sonar and other audio settings are untouched, and GG can keep running alongside it.

## How it works

The app talks to the base's HID interface (interface 4, usage page `FFC0`) using shared handles.

- **Read:** sends `06 B0` and reads the mode from byte 10 of the reply, after checking that the headset is actually linked (bytes 14 and 15).
- **Switch:** re-reads the mode, sends one `06 BD <mode>` command, then reads back until the base confirms. If the mode changed on the headset in the meantime, nothing is sent.
- **Never:** saves to flash, writes profiles, or touches the network, registry or files. All device writes are in `Device.cs`.

Protocol references: [Arctis Sound Manager](https://github.com/loteran/Arctis-Sound-Manager/blob/main/src/arctis_sound_manager/devices/nova_pro_wireless.yaml) and [arctis-manager-linux](https://github.com/DGBooth/arctis-manager-linux#protocol-reference). Other models and firmware may behave differently.

## Source

| File | Purpose |
| --- | --- |
| `Protocol.cs` | Report framing, parsing, switch-and-confirm logic |
| `Device.cs` | Finding the base and USB I/O |
| `Program.cs` | Start-up, polling, tray icon |
| `Panel.cs`, `Window.xaml` | Window and animations |
| `Icons.cs`, `MakeIcon.cs` | Tray and app icons |
| `Tests.cs` | Offline tests against simulated replies |
| `tools/` | Hardware diagnostics, not part of the app |

## Licence

[MIT](LICENSE). SteelSeries and Arctis are trademarks of SteelSeries ApS.
