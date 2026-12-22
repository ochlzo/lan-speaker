# ![lan-speaker — Windows audio on your mobile phone](docs/icon-banner.png)

Stream Windows 11 system audio over local Wi-Fi to your mobile phone. The Windows app runs in the system tray and sends audio to **VBAN Receptor Lite**, a free receiver for iOS and Android.

**Download VBAN Receptor Lite** · [App Store (iOS)](https://apps.apple.com/us/app/vban-receptor-lite/id1220009303) · [Google Play (Android)](https://play.google.com/store/apps/details?id=vbaudio.vbanreceptorlite)

## How it works (Phase 1)

```text
Windows 11 System Audio (WASAPI Loopback)
  -> Resample to 44.1 kHz, 16-bit signed stereo PCM
  -> Pack 28-byte VBAN header + 256 stereo samples (1,052 bytes / ~5.8 ms)
  -> Unicast UDP port 6980 (LAN Wi-Fi)
  -> VBAN Receptor Lite on your mobile phone (iOS or Android)
```

## Run on Windows 11

```powershell
dotnet run --project src/LanSpeaker.App
```

Or build a Release binary:

```powershell
dotnet build LanSpeaker.slnx -c Release
```

The app starts in your **Windows system tray**. The tray icon shows the current state.

| Streaming | Starting | Paused | Error |
| :---: | :---: | :---: | :---: |
| <img src="docs/icon-streaming.png" width="64" alt="Streaming icon"> | <img src="docs/icon-starting.png" width="64" alt="Starting icon"> | <img src="docs/icon-paused.png" width="64" alt="Paused icon"> | <img src="docs/icon-error.png" width="64" alt="Error icon"> |
| Mint sound waves | Amber dots | Gray pause bars | Red X |

- **Left-click** the tray icon to start or pause streaming. If you haven't set a destination yet, the app asks for your phone's address.
- **Right-click** to choose **Set Mobile Phone IP / Hostname**, switch between **Follow Windows Default** and a pinned playback device, or toggle **Start with Windows**.
- Settings are saved at `%LocalAppData%\lan-speaker\config.json`.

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

On a Mac, the equivalent feature is [Internet Sharing](https://support.apple.com/guide/mac-help/mchlp1540/mac) under **System Settings → General → Sharing**. For example, a Mac can share Ethernet over Wi-Fi. If you use the Mac as the hotspot, connect both the Windows PC and phone to it, then repeat step 3. The lan-speaker sender runs on Windows only.

## Run Tests

```powershell
dotnet test LanSpeaker.slnx
```

## Project Docs

- [AGENTS.md](AGENTS.md) — Project invariants, module boundaries, and agent instructions.
- [GLOSSARY.md](GLOSSARY.md) — Shared domain terminology.
