# ![lan-speaker — Windows audio on your iPhone](docs/buddy-banner.png)

Stream all Windows 11 system audio over local Wi-Fi to an iPhone 11 with near-zero latency — including when the iPhone screen is locked — at $0 cost.

## How it works (Phase 1)

```text
Windows 11 System Audio (WASAPI Loopback)
  -> Resample to 44.1 kHz, 16-bit signed stereo PCM
  -> Pack 28-byte VBAN header + 256 stereo samples (1,052 bytes / ~5.8 ms)
  -> Unicast UDP port 6980 (LAN Wi-Fi)
  -> iPhone 11 running free VBAN Receptor Lite (native locked-screen audio)
```

## Run on Windows 11

```powershell
dotnet run --project src/LanSpeaker.App
```

Or build a Release binary:

```powershell
dotnet build LanSpeaker.slnx -c Release
```

The app starts in your **Windows system tray**. The symbol next to Buddy shows the current state.

| Streaming | Starting | Paused | Error |
| :---: | :---: | :---: | :---: |
| <img src="docs/buddy-streaming.png" width="64" alt="Buddy streaming"> | <img src="docs/buddy-starting.png" width="64" alt="Buddy starting"> | <img src="docs/buddy-paused.png" width="64" alt="Buddy paused"> | <img src="docs/buddy-error.png" width="64" alt="Buddy reporting an error"> |
| Mint sound waves | Amber dots | Gray pause bars | Red X |

- **Left-click** the tray icon to toggle **Start / Pause** (or set your iPhone IP on first launch).
- **Right-click** to set your iPhone IP / `.local` hostname, switch between **Follow Windows Default** or a pinned playback device, or toggle **Start with Windows**.
- Settings are saved at `%LocalAppData%\lan-speaker\config.json`.

## Run Tests

```powershell
dotnet test LanSpeaker.slnx
```

## iPhone Setup (When Ready to Test)

1. Install free **VBAN Receptor Lite** from the iOS App Store.
2. Connect your iPhone and Windows PC to the **same local Wi-Fi network** (set Windows network profile to **Private**).
3. Open **VBAN Receptor Lite** and note the iPhone's local IP address displayed in the app (or use your iPhone's `.local` mDNS hostname).
4. Set **Network Quality** inside VBAN Receptor Lite to **Fast** or **Optimal** for lowest latency (raise to Medium if your Wi-Fi drops packets).
5. Allow UDP port `6980` if Windows Defender Firewall prompts on first run.

## Project Docs

- [AGENTS.md](AGENTS.md) — Project invariants, module boundaries, and agent instructions.
- [GLOSSARY.md](GLOSSARY.md) — Shared domain terminology.
- [docs/adr/0001-stream-vban-udp-to-free-ios-receiver.md](docs/adr/0001-stream-vban-udp-to-free-ios-receiver.md) — Why VBAN UDP + free VBAN Receptor Lite won over iOS Safari and Day-1 sideloading.
- [docs/adr/0002-choose-csharp-dotnet-for-windows-sender.md](docs/adr/0002-choose-csharp-dotnet-for-windows-sender.md) — Why C# (.NET 10) won over Rust and Node.js.
