# SoundRouter for Windows

A Windows port of SoundRouter: mix apps, system sound and microphones, then send the result to a virtual
microphone that Zoom, Meet, Teams, Discord or OBS can pick.

Unlike the macOS app (which ships its own CoreAudio driver), the Windows version uses
**[VB-Cable](https://vb-audio.com/Cable/)** as the virtual device. SoundRouter mixes into the cable's
"CABLE Input"; other apps record from "CABLE Output".

## Requirements

- Windows 10 21H2 (build 20348) or newer, or Windows 11, 64-bit. Older builds work too, except for the per-app source.
- [VB-Cable](https://vb-audio.com/Cable/) installed (free; the app shows a banner with a download button when it is missing).

## Download

- **[SoundRouter-Setup.exe](https://github.com/mharits-s/SoundRouter/releases/download/win-v0.2.0/SoundRouter-Setup.exe)**:
  installer. Installs SoundRouter (Start menu, uninstaller) and, when VB-Cable is missing, downloads it from vb-audio.com
  (checksum verified) and installs it. Windows asks for permission, and VB-Audio recommends a restart afterwards.
  If the download fails the installer still installs SoundRouter and tells you where to get VB-Cable.
- [SoundRouter.exe](https://github.com/mharits-s/SoundRouter/releases/download/win-v0.2.0/SoundRouter.exe):
  portable, no install; you install VB-Cable yourself.

Silent installs (`/SILENT`) skip the VB-Cable step.

## Use it

1. Run the installer (or install VB-Cable yourself and run the portable `SoundRouter.exe`; no .NET install needed).
2. **+ Add source**: an app, system audio, or a microphone. Set each one's volume; mute what you do not want.
3. In Zoom / Meet / OBS choose **CABLE Output** as the microphone.
4. Optional: **+ Add output** under *Listen* to hear the mix on your headset.

Settings are saved to `%APPDATA%\SoundRouter\config.json`.

## How it differs from the Mac app

| | macOS | Windows |
|---|---|---|
| Virtual device | own driver, up to 8 devices, 2 to 16 channels | VB-Cable (one stereo cable; several devices can target VB-Cable A/B if you own them) |
| App capture | CoreAudio process taps, can mute the original | process loopback; the app keeps playing on your speakers |
| Routing | drag virtual cables per channel | every source goes to the stereo mix |
| EQ, volume, monitors | yes | yes (EQ, volume per source / device, monitors) |

Feedback guards: a microphone source never lists VB-Cable's own "CABLE Output", and a system-audio source refuses to
start while the Windows default output is the router's own output.

## Build

On Windows with the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```
dotnet publish windows/SoundRouter.csproj -c Release -o out
```

This gives a single self-contained `out/SoundRouter.exe`. To work on it, open `windows/SoundRouter.csproj`
in Visual Studio 2022 or Rider. GitHub Actions builds it on every push that touches `windows/`
(artifact `SoundRouter-win-x64`); pushing a tag like `win-v0.1.0` attaches the exe to a release.

## Layout

- `Models.cs`: config (devices, sources, monitors), JSON load/save
- `Audio/Devices.cs`: endpoints, running apps
- `Audio/Capture.cs`, `Audio/ProcessLoopbackCapture.cs`: mic / system / per-app capture
- `Audio/DeviceRuntime.cs`: mixer, EQ, WASAPI output, monitors
- `MainWindow.xaml`, `MainViewModel.cs`: WPF UI
- `installer/SoundRouter.iss`: Inno Setup script for `SoundRouter-Setup.exe`

## Status

First version, written without access to a Windows machine: it builds in CI but has not been run yet. Expect to fix things on first
launch, most likely in per-app capture (`ProcessLoopbackCapture.cs`, hand-written COM interop).
