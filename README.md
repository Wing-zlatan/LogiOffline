# LogiOffline

**English** · [简体中文](README.zh-CN.md)

Set the DPI of a Logitech mouse, save its power-on setting, and see which devices belong to each USB receiver. LogiOffline runs on Windows 11 x64 as a single **97 KiB** executable. It uses Windows USB HID directly and needs no G HUB installation, account, network connection, or background service.

[**Download LogiOffline.exe**](https://github.com/Wing-zlatan/LogiOffline/releases/latest/download/LogiOffline.exe) · [v0.3.3 release notes and SHA-256](https://github.com/Wing-zlatan/LogiOffline/releases/tag/v0.3.3)

![PRO X Wireless at 1200 DPI with 800 selected as the target, waiting for confirmation](docs/screenshots/dpi.png)

## Change the current DPI

1. Open the EXE as a standard user. The app uses the .NET Framework included with Windows 11. It is unsigned and the interface is in Simplified Chinese. Opening it again brings the existing window to the front.
2. Select the receiver on the left. If the mouse is asleep, wake it and press **F5** to refresh.
3. Click a preset or type a value in **目标 DPI** (Target DPI). In the screenshot, the mouse is still at **1200 DPI** and **800 DPI** is ready to try. You can switch stages this way even without a DPI button on the mouse.
4. Click **确认应用** (Confirm and apply) to start a **15-second trial**. Press **Enter** to keep the new speed or **Esc** to restore the previous one. If you wait 15 seconds or close the window during the trial, LogiOffline restores the DPI it read from the mouse before applying the change.

Keep the mouse and receiver connected throughout the trial. Keeping a trial value leaves the power-on default unchanged.

<details>
<summary>See the trial countdown and restore controls</summary>

![Trying 800 DPI with 15 seconds to keep it before returning to 1200 DPI](docs/screenshots/trial.png)

</details>

## Onboard memory

| Goal | Controls |
| --- | --- |
| Set the power-on DPI | **编辑档位** (Edit stages) → select the default stage → **写入鼠标** (Write to mouse) |
| Change the five presets | **编辑档位** → enter supported values → **写入鼠标** |
| Restore the previous DPI settings | **编辑档位** → **恢复上次** (Restore previous) → review → **写入鼠标** |

![Editing a five-stage profile with an unsaved change to the default stage](docs/screenshots/onboard.png)

Use the up and down arrow keys to step through the values reported by the sensor. Changes stay in the editor until you confirm **写入鼠标** (Write to mouse). Refreshing or switching receivers preserves the draft while the app is open.

Keep the mouse powered on and the receiver connected during a write. LogiOffline backs up the original profile, updates the DPI fields, then reads the profile and active DPI back from the device. Switching from software control to onboard mode also activates the button and lighting settings already stored in that profile. G HUB can override the current settings if you run it later.

Backups stay in `%LOCALAPPDATA%\LogiOffline\Backups`. **恢复上次** (Restore previous) previews the most recent pre-write backup for the receiver, device and profile. Older backups only identify the model and profile number. Check the preview before confirming. Restoring DPI preserves the mouse’s current button, macro and lighting data.

## Receivers and pairing

Select the intended receiver before pairing. **添加配对** (Add device) shows instructions. Only **开始配对** (Start pairing) opens the wireless pairing window, for up to 30 seconds. Keep the device nearby and follow its pairing procedure. The app checks the receiver’s pairing table for a new entry.

An unresponsive device may still be paired. Wake it before trying to pair again. **解除配对** (Unpair) disconnects the device. Have another input device available before removing a binding. LIGHTSPEED compatibility depends on the specific receiver and peripheral.

<details>
<summary>View the receiver list and pairing instructions</summary>

![Unifying receiver with a paired mouse and keyboard that are not responding](docs/screenshots/receivers.png)

![LIGHTSPEED pairing instructions before the pairing window opens](docs/screenshots/pairing.png)

</details>

## Hardware coverage

| Receiver | Device | Verified on hardware |
| --- | --- | --- |
| LIGHTSPEED `C547` | PRO X Wireless `4093` | Battery, 100–25,600 DPI in 50-DPI steps, preset selection, confirmation and rollback, onboard stage and default writes, readback and restoration of the original profile |
| Unifying `C52B` | Wireless Mouse `4055`, K540/K545 `4076` | Reading existing bindings and showing unresponsive devices |

Other recognized receiver IDs are listed in [Hid.cs](src/Hid.cs). Adjustable DPI requires HID++ `0x2201`. Onboard editing also requires a recognized, writable `0x8100` profile. Logi Bolt, Bluetooth and direct cable connections are outside this release.

The backup preview was checked with a real backup. The restore button’s final flash write, wireless pairing and unpairing, physical hot-plug, and persistence across a full power cycle have not been tested end to end.

## Build locally

Use Windows x64, PowerShell 7, .NET Framework 4.8 and the C# compiler from Visual Studio 2022 Build Tools in its default location. From the repository root, run the following commands. No package restore is needed.

```powershell
$out = Join-Path $env:TEMP 'LogiOffline-build'
.\build.ps1 -OutputDir $out
```

Run the optional read-only checks with a supported receiver connected. The checks use real hardware and render previews without opening a pairing window or writing to the mouse.

```powershell
.\build.ps1 -OutputDir $out -Test
& "$out\HardwareChecks.exe" --render
```

## Acknowledgments

Protocol references include [Solaar’s receiver implementation](https://github.com/pwr-Solaar/Solaar/blob/master/lib/logitech_receiver/receiver.py), [Solaar’s onboard profiles](https://github.com/pwr-Solaar/Solaar/blob/master/lib/logitech_receiver/hidpp20.py) and [libratbag’s HID++ implementation](https://github.com/libratbag/libratbag/blob/master/src/hidpp20.c).

LogiOffline is an independent project. It is not affiliated with or endorsed by Logitech.
