# ![lan-speaker — Windows audio on your mobile phone](docs/icon-banner.png)

Stream Windows 11 system audio over local Wi-Fi to your mobile phone. The Windows app runs in the system tray and sends audio to **VBAN Receptor Lite**, a free receiver for iOS and Android.

**Download VBAN Receptor Lite** · [App Store (iOS)](https://apps.apple.com/us/app/vban-receptor-lite/id1220009303) · [Google Play (Android)](https://play.google.com/store/apps/details?id=vbaudio.vbanreceptorlite)

## How it works

```text
Windows 11 System Audio (WASAPI Loopback)
  -> Resample to 44.1 kHz, 16-bit signed stereo PCM
  -> Pack 28-byte VBAN header + 256 stereo samples (1,052 bytes / ~5.8 ms)
  -> Unicast UDP port 6980 (LAN Wi-Fi)
  -> VBAN Receptor Lite on your mobile phone (iOS or Android)
```

## Run on Windows 11

### 1. Install the prerequisites

Open PowerShell and run the commands below to install Git and the .NET 10 SDK. Skip any tool you already have.

```powershell
winget install --id Git.Git --exact --source winget
winget install --id Microsoft.DotNet.SDK.10 --exact --source winget
```

If `winget` is unavailable, use the [Git for Windows installer](https://git-scm.com/install/windows) and the [.NET 10 SDK installer](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The SDK includes the desktop runtime.

Close and reopen PowerShell, then check that Git reports a version and the SDK list includes a `10.0.x` entry.

```powershell
git --version
dotnet --list-sdks
```

### 2. Clone the repository

Open PowerShell in the folder where you want to keep the project. Run these commands once to download the source and enter the project folder.

```powershell
git clone https://github.com/ochlzo/lan-speaker.git
Set-Location .\lan-speaker
```

### 3. Publish the app

If the app is already running, right-click its tray icon and choose **Quit** first.

Run this command from the `lan-speaker` folder to restore the NuGet packages and publish the app to the `publish` folder.

```powershell
dotnet publish src/LanSpeaker.App -c Release -o publish
```

### 4. Launch the app

Open the `publish` folder in File Explorer and double-click **LanSpeaker.exe**, or run this command from the same PowerShell window.

```powershell
Start-Process .\publish\LanSpeaker.exe
```

Look for the purple computer icon in the **Windows system tray** next to the clock. If it's hidden, click the **up arrow** to show more icons. The symbol beside the computer shows the current state.

| Streaming | Starting | Paused | Error |
| :---: | :---: | :---: | :---: |
| <img src="docs/icon-streaming.png" width="64" alt="Streaming icon"> | <img src="docs/icon-starting.png" width="64" alt="Starting icon"> | <img src="docs/icon-paused.png" width="64" alt="Paused icon"> | <img src="docs/icon-error.png" width="64" alt="Error icon"> |
| Mint sound waves | Amber dots | Gray pause bars | Red X |

- **Left-click** the tray icon to start or pause streaming. If you haven't set a destination yet, the app asks for your phone's address.
- **Right-click** to choose **Set Mobile Phone IP / Hostname**, switch between **Follow Windows Default** and a pinned playback device, or toggle **Start with Windows**.
- Settings are saved at `%LocalAppData%\lan-speaker\config.json`.

For development, you can also run the app directly from source with `dotnet run --project src/LanSpeaker.App`.

### Start automatically with Windows (optional)

Launch the published `LanSpeaker.exe`, right-click its tray icon, and select **Start with Windows**. A checkmark means it's enabled. Select it again to turn it off.

Windows launches lan-speaker when you sign in to your account. By default, the app starts streaming to your saved phone address. Open **VBAN Receptor Lite** on your phone to listen.

Windows saves the path to `LanSpeaker.exe`. If you move the `publish` folder, launch the app from its new location and enable **Start with Windows** again.

## Set up your mobile phone

1. Install **VBAN Receptor Lite** using the store link above. Connect your PC and phone to the same local network.
2. Open the receiver's menu and find the phone's local IPv4 address, for example `192.168.1.42`. Leave the UDP port at `6980`.
3. On Windows, enter that address when prompted and select **Save**. A `.local` hostname also works if your PC can resolve it.
4. Play audio on Windows. If the tray icon shows **Paused**, left-click it to start streaming. On your phone, start playback of `Stream1` in VBAN Receptor Lite.

- **No audio?** Check that the phone's IP address is still current and that the firewall allows UDP traffic to the phone on port `6980`.
- **Audio breaking up?** Try a larger buffer under **Network Quality**.
- **Listening with the screen locked?** Test playback on your phone first. Background playback can vary with the device and its power settings.

### Use a laptop hotspot if your home network is unreliable

If your router blocks traffic between devices or the audio keeps cutting out, try connecting the phone directly to your Windows laptop's Wi-Fi hotspot. This lets the audio bypass your home router.

1. On the laptop, open **Settings → Network & internet → Mobile hotspot**. Choose the connection to share, set **Share over** to **Wi-Fi**, and turn on [Mobile hotspot](https://support.microsoft.com/en-us/windows/experience/connectivity-networking/use-your-windows-device-as-a-mobile-hotspot).
2. On your phone, join the hotspot using the network name and password shown on the laptop.
3. Reopen the **VBAN Receptor Lite** menu and check the phone's **new IPv4 address**. Right-click the Windows tray icon, choose **Set Mobile Phone IP / Hostname**, enter that address, and select **Save**.

## Run Tests

```powershell
dotnet test LanSpeaker.slnx
```

## Project Docs

- [AGENTS.md](AGENTS.md) — Project invariants, module boundaries, and agent instructions.
- [GLOSSARY.md](GLOSSARY.md) — Shared domain terminology.
