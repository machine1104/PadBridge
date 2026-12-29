# PadBridge

Use a DualSense controller plugged into one Windows PC as a virtual DualSense on another PC over your network.

One app does both jobs. On first launch you pick the role of the PC; the choice is remembered (use **Change** in the top-right corner to switch).

- **Sender** – the PC with the DualSense controllers attached (USB or Bluetooth). Runs in the background (tray icon), with an optional "Start with Windows".
- **Receiver** – the PC you play on. Creates virtual DualSense controllers using [HIDMaestro](third_party/HIDMaestro/LICENSE). Requires administrator rights: if the app isn't elevated, the *Restart as admin* button relaunches it.

## Download

Grab `PadBridge-Setup.exe` (installer) or the portable `PadBridge.exe` from the [Releases](../../releases) page. Every tagged version is built automatically by GitHub Actions.

The installer asks which role the PC has, opens the required firewall ports (Receiver: TCP 47801, UDP 47800; Sender discovery: UDP 47802) and registers the auto-start scheduled task.

## Controller identity = Bluetooth MAC

Each DualSense is identified by its Bluetooth MAC address (read from feature report `0x09`, or from the HID path over Bluetooth).
The same pad connected over USB and Bluetooth shows up **only once** (USB is preferred). If you plug or unplug the cable while it's in use, ownership moves to the new channel on its own without dropping the virtual pad.
The Receiver remembers controllers by MAC (`%APPDATA%\PadBridge\receiver-devices.json`): use the **Auto** switch to connect them automatically, *Forget* to remove one.

## Light bar

While a controller is in use on the Receiver, its light bar cycles through the rainbow; when it is released it goes back to blue. Light bar colors sent by games are ignored, rumble and adaptive triggers are passed through unchanged.

## Building from source

Requirements: Windows, [.NET 10 SDK](https://dotnet.microsoft.com/download), and (for the installer) [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
.\build.ps1             # produces dist\PadBridge.exe (single file, .NET included)
.\build-installer.ps1   # also produces dist\PadBridge-Setup.exe
```

For development: `dotnet build src\PadBridge\PadBridge.csproj`.

### Continuous builds

`.github/workflows/build.yml` builds the exe and the installer on every push and pull request (downloadable from the run's *Artifacts*). Pushing a tag such as `v2.1.0` additionally publishes a GitHub Release with both files attached:

```powershell
git tag v2.1.0
git push origin v2.1.0
```

## Command line (diagnostics)

`PadBridge.exe --list` (pads and MACs seen), `--headless [--host IP]` (Sender without UI), `--run` (Receiver without UI), `--selftest`, `--mode sender|receiver`.

## Layout

```
src/PadBridge/
  Protocol/   shared network protocol
  Sender/     SenderService + native HID (DualSense)
  Receiver/   ReceiverEngine (HIDMaestro)
  Ui/         Welcome / Sender / Receiver views
installer/    Inno Setup script + scheduled-task setup
third_party/HIDMaestro/   virtual-pad driver library (MIT)
```

## License

[MIT](LICENSE). HIDMaestro and its bundled components are covered by their own licenses, see [third_party/HIDMaestro](third_party/HIDMaestro).
