# Nova ANC technical guide

[Back to Nova ANC](../README.md) · [Windows download](https://github.com/sromer1992/nova-anc/releases/latest/download/NovaANC.exe) · [Release notes](https://github.com/sromer1992/nova-anc/releases/latest)

## Compatibility

Nova ANC runs on Windows 10 or 11 with .NET Framework 4.8. The Windows 11 window uses rounded corners where available. Turning off Windows animations disables the mode transition.

The app recognises one Arctis Nova Pro Wireless PC/PlayStation base station connected over USB. It checks the device identity and the command interface before sending a request.

| Property | Expected value |
| --- | --- |
| USB vendor and product | `1038:12E0` |
| Interface | 4 |
| HID usage page and usage | `FFC0`, 1 |
| Input and output reports | 64 bytes each |

The original Arctis Pro Wireless, Xbox variants and Bluetooth-only connections fall outside this device check. The headset must be turned on and linked to the base. If the base is missing, busy or returns an unknown status, the app disables the buttons and tries again automatically.

## Status and switching

Each operation opens a shared handle to the base station and closes it when finished. GG and Sonar can keep running. The app reads the mode about every 2.5 seconds while visible and every 5 seconds in the tray. **F5** or **Refresh** requests a fresh reading.

1. The app sends `06 B0` and accepts a 64-byte reply with the same header. It checks zero-based bytes 14 and 15 for the radio link and power state before trusting byte 10. A disconnected base can retain the last mode.
2. When you select a mode, the app reads the current mode again. If it already matches, the app skips the write. If the mode changed elsewhere or the device path changed, it shows the new reading and skips the write.
3. The app sends at most one `06 BD` command with a mode byte. It then reads the status up to four times to confirm the result. Retries only repeat the read. The app never saves a profile to flash or takes over the base station dial.

| Mode byte | Button | Window | Tray icon |
| --- | --- | --- | --- |
| `00` | Off | [Off](off.png) | White power symbol |
| `01` | Transparency | [Aware](transparency.png) | Blue sound waves |
| `02` | ANC | [Quiet](anc.png) | Green waveform |

**Esc** and the minus button hide the window. Open the EXE again to bring it back. **×** and **Quit** exit and leave the headset in its current mode. The app does not add itself to Windows startup.

Protocol references include the [Arctis Sound Manager device profile](https://github.com/loteran/Arctis-Sound-Manager/blob/main/src/arctis_sound_manager/devices/nova_pro_wireless.yaml) and the [arctis-manager-linux USB command table](https://github.com/DGBooth/arctis-manager-linux#protocol-reference). Firmware revisions may behave differently.

## Inspect the download

The portable EXE is unsigned. Each release lists its SHA-256 checksum. To compare your download with that release, run this in PowerShell from the download folder.

```powershell
Get-FileHash -Algorithm SHA256 .\NovaANC.exe
```

The runtime uses the Windows HID and device APIs, shared file handles, window effects and tray icons. The app makes no network requests, stores no preferences and changes no Windows audio routes. Sonar microphone processing, ChatMix, EQ, DTS and volume are independent of this control.

## Build and test

Use a Windows PC with the 64-bit .NET Framework 4.8 compiler. Close any copy running from the project’s `out` folder before rebuilding. From the repository root, run the following command in PowerShell.

```powershell
.\build.ps1 -Test
```

The [build script](../build.ps1) uses the compiler included with .NET Framework. There are no NuGet dependencies. It creates the icon and test previews in `obj` and writes the standalone app to `out\NovaANC.exe`. The test suite simulates the base station and does not open a USB device.

The offline checks cover command framing, wireless status, stale clicks, lost connections, confirmation failures, mode selection and window rendering. The [animated walkthrough](demo.gif) shows the window with simulated replies and an illustrated pointer.

On 14 December 2026, a hardware check with a `12E0` base and GG 125.0.0 confirmed **ANC → Off → ANC** while GG, Engine and Sonar were running. A fresh connection confirmed the restored mode. This checked the reported mode only. Acoustic attenuation was not measured. Transparency and the redesigned window have been checked offline.

## Source map

| File | Responsibility |
| --- | --- |
| [Protocol.cs](../Protocol.cs) | Report framing, status validation and switch confirmation |
| [Device.cs](../Device.cs) | USB device discovery, shared handles and timed reads and writes |
| [Program.cs](../Program.cs) | Single-instance behaviour, polling and tray menu |
| [Panel.cs](../Panel.cs) and [Window.xaml](../Window.xaml) | Window layout, colours, status and animations |
| [Icons.cs](../Icons.cs) and [MakeIcon.cs](../MakeIcon.cs) | Tray icon and executable icon |
| [Tests.cs](../Tests.cs) | Offline checks and previews |
| [Probe.cs](../Probe.cs) and [TestSwitch.cs](../TestSwitch.cs) | Separate hardware diagnostics excluded from the app and standard build |

**TestSwitch changes the live headset mode** and then attempts to restore it. A loss of connection can prevent restoration. Neither diagnostic is needed to use the app.

[MIT licence](../LICENSE). SteelSeries and Arctis are trademarks of SteelSeries ApS.
