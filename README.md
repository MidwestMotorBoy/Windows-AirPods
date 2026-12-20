# AirBridge

iPhone/Mac-style automatic switching for AirPods (built for AirPods Pro 3) on Windows. No driver, no
Test Mode, Secure Boot stays on.

* Takes the AirPods when you **start** something on the PC and they're in your ears. Windows dings,
  notification pings and autoplay while you're away never do.
* Moves PC audio over when you **put them in** at the PC.
* Gives them back (disconnects) when they go in the case, come out of your ears, or the PC goes idle or
  locks, so your phone can grab them.
* Backs off after your phone takes them, instead of fighting over them.
* Pauses PC media when you take a bud out, resumes when it goes back.
* Never blasts the speakers: speakers stay muted while the AirPods are in use, and media pauses whenever they leave.
* Battery notification when you open the case, low battery warning.
* Tray menu: battery, status, Connect now, Give back to phone, Pause auto-switching.

How it works and why, edge cases, and what still has to be checked on real hardware: [docs/DESIGN.md](docs/DESIGN.md).

## Run it

1. Pair the AirPods with Windows once (Settings → Bluetooth & devices → Add device, hold the case button).
2. Download `AirBridge.exe` from the latest **build** run under GitHub Actions, or build it:
   `dotnet publish src/AirBridge.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`
3. Run it. It lives in the tray. Settings are in `%APPDATA%\AirBridge\settings.json`, the log next to it.

If your AirPods' Windows name doesn't contain "AirPods", set `DeviceNameContains`.

## Develop

`dotnet test` runs the rules engine tests on any OS. The tray app builds on Windows (or anywhere with
`EnableWindowsTargeting`).
