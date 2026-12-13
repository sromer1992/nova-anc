# Nova ANC

A small Windows tray app for switching the **SteelSeries Arctis Nova Pro Wireless** between noise cancellation, transparency and off. It talks to the headset's USB base station directly, so you don't need to open SteelSeries GG just to change modes.

It's one portable EXE. It doesn't need an installer, an account, administrator rights, a network connection or a settings file.

> Unofficial. Not affiliated with or endorsed by SteelSeries.

<p align="center">
  <img src="docs/anc.png" width="200" alt="ANC on: mint window reading Quiet">
  <img src="docs/transparency.png" width="200" alt="Transparency: blue window reading Aware">
  <img src="docs/off.png" width="200" alt="Off: pale grey window reading Off">
  <img src="docs/offline.png" width="200" alt="Headset offline: graphite window reading Offline">
</p>

## Features

- **Three modes in one click:** Transparency, Off and ANC, in that order from "hear more" to "hear less".
- **The window takes the mode's colour:** mint for ANC, blue for Transparency, pale grey for Off and graphite when the headset is offline.
- **Animated switching:** once the base confirms a change, a circle of the new colour grows out of the button you picked and the large word slides across. The animation turns off when Windows animations are off.
- **Lives in the tray:** the icon changes with the mode, a left-click opens the window, and a right-click switches modes from a menu.
- **Shows only what the base reports:** the window shows the mode read back from the base station, never just the button you clicked.

<p align="center"><img src="docs/switching.png" width="200" alt="Switching from ANC to Transparency: a blue circle spreading across the mint window"></p>

## Requirements

- Windows 10 or 11 with .NET Framework 4.8. Windows 11 also gets rounded window corners.
- An Arctis Nova Pro Wireless with its base station connected to the PC by **USB**. The PC/PlayStation base has USB ID `1038:12E0`.
- The headset turned on and linked to the base. Bluetooth alone isn't enough.

## Build

Nothing to install: the build uses the C# compiler that ships with Windows. Clone the repository, then run this from its folder in PowerShell:

```powershell
.\build.ps1 -Test
```

This runs the offline tests, renders preview images into `obj`, and writes the app to `out\NovaANC.exe`. Close Nova ANC first if it's running, or the EXE can't be replaced. You can move the EXE anywhere and run it from there.

## Using it

| Button | What the headset does | Tray icon |
| --- | --- | --- |
| Transparency | Lets surrounding sound through | Blue sound waves |
| Off | Turns off ANC and Transparency | White power symbol |
| ANC | Reduces background noise | Green waveform |

- **Esc** or the minus button hides the window to the tray. Open the EXE again, or left-click the tray icon, to bring it back.
- **F5** or **Refresh** checks the headset right away. Otherwise the app checks about every 2.5 seconds while the window is open and every 5 seconds from the tray.
- **×** or **Quit** in the tray menu closes the app and leaves the headset in its current mode.
- The app doesn't start with Windows unless you set that up yourself.

The mode buttons stay disabled while the headset is offline or a reading is uncertain. The app keeps retrying on its own.

Nova ANC changes only the headset's noise control. It doesn't touch Sonar's microphone noise reduction (ClearCast), ChatMix, EQ, volume, audio devices, DTS or Windows sound settings.

## How it works

The app accepts a single Nova Pro Wireless base: USB `1038:12E0`, interface 4, HID usage page `FFC0`, usage 1, with 64-byte reports. It opens a shared handle for each operation, so GG and Sonar keep working alongside it.

- **Reading:** it sends `06 B0` and reads the mode from byte 10 of the reply. Before trusting that byte, it checks the link and power bytes (14 and 15), because the base keeps reporting the last mode after the headset disconnects.
- **Switching:** a click reads the mode again first. If the mode changed somewhere else in the meantime, for example on the headset itself, the app sends nothing and asks you to choose again. Otherwise it sends one `06 BD <mode>` command and reads back until the base confirms the change. Retries repeat the read, never the write.
- **What it never does:** it never sends a save-to-flash command, takes over the base station's dial, writes a startup profile or changes any audio setting.

Protocol references: the [Nova Pro Wireless device profile](https://github.com/loteran/Arctis-Sound-Manager/blob/main/src/arctis_sound_manager/devices/nova_pro_wireless.yaml) from Arctis Sound Manager and the [USB command table](https://github.com/DGBooth/arctis-manager-linux#protocol-reference) from arctis-manager-linux. Other models and firmware versions may behave differently.

## Check it yourself

All of the source is in this repository, and the app is built from it with the compiler that ships with Windows. There are no NuGet packages, no third-party libraries and no prebuilt binaries in the repo. The whole app is about 850 lines of C# plus the window layout in `Window.xaml`.

- **Everything sent to the headset goes through `Device.cs`.** It has two public calls: `Query()` sends the status request `Protocol.Request()` (`06 B0`), and `Change()` sends the mode command `Protocol.Select()` (`06 BD` plus 0, 1 or 2). Nothing else is ever written to the device.
- **Everything outside .NET is in plain sight.** The native calls are Windows HID and device lookup (`hid.dll`, `cfgmgr32.dll`), file handles for the HID device (`kernel32.dll`), rounded window corners (`dwmapi.dll`) and freeing the tray icon (`user32.dll`).
- **No network, registry, file or process code.** The app sources don't use `System.Net`, sockets, the registry, file writes or `Process.Start`. You can check with:

  ```powershell
  Select-String -Path Device.cs,Protocol.cs,Program.cs,Panel.cs,Icons.cs -Pattern 'System.Net','Socket','Registry','File\.','Process.Start','DllImport'
  ```

The only files the build writes are in `obj` (the icon and test previews) and `out` (the EXE).

## Testing

`build.ps1 -Test` runs 68 checks against simulated base station replies and never opens the device. They cover command framing, reading modes and link state, the stale-click and unconfirmed-change rules, and the window in every state.

Hardware check on 14 December 2026, with a `12E0` base and SteelSeries GG 125.0.0, while GG, Engine and Sonar were running:
- **Switching:** the base reported ANC on and confirmed a switch to Off twice. It confirmed ANC on again after switching back, and again over a new connection.
- **Not covered:** the test checked that the mode read back correctly. It didn't measure how much noise is cancelled. Transparency was tested with simulated replies only.
- **The current window:** this design was checked offline and with captured animation frames. It hasn't been re-tested on the hardware.

## Project layout

| File | Purpose |
| --- | --- |
| `Protocol.cs` | Report framing, parsing and the read, write, confirm logic |
| `Device.cs` | Finding the HID device and doing shared, overlapped I/O |
| `Program.cs` | App start-up, single-instance handling, polling and the tray icon |
| `Panel.cs`, `Window.xaml` | The window, its colours and the mode-switch animation |
| `Icons.cs`, `MakeIcon.cs` | Drawing the tray and app icons |
| `Tests.cs` | Offline tests and the preview renders |
| `Probe.cs`, `TestSwitch.cs` | Developer diagnostics, left out of the normal build |

`TestSwitch.cs` changes the live noise control mode and then tries to put back the mode it started from. Don't run it during normal use.

## Licence

[MIT](LICENSE). SteelSeries and Arctis are trademarks of SteelSeries ApS. This project is not affiliated with or endorsed by SteelSeries.
