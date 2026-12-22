# lan-speaker

Windows 11 system-tray utility (`C# / .NET 10`) that captures all Windows system audio via WASAPI loopback and streams it over local Wi-Fi to a mobile phone running the free **VBAN Receptor Lite** app for iOS or Android.

## Context pointers

- **Domain terms** — read [GLOSSARY.md](GLOSSARY.md) before introducing or renaming domain concepts, UI labels, or config keys.
- **Protocol & mobile receiver choice** — read [docs/adr/0001-stream-vban-udp-to-mobile-phones.md](docs/adr/0001-stream-vban-udp-to-mobile-phones.md) before changing the wire format, sample rate/channels/stream name, unicast transport, or mobile receiver strategy.
- **Windows stack choice** — read [docs/adr/0002-choose-csharp-dotnet-for-windows-sender.md](docs/adr/0002-choose-csharp-dotnet-for-windows-sender.md) before changing the language/runtime, audio capture library, or tray UI framework.

## Phase 1 scope and invariants

- **One-way system audio:** Capture Windows playback audio and send it to one mobile phone. There is no microphone return path.
- **VBAN Receptor Lite wire contract:**
  - Transport: **Unicast UDP** to port `6980` using the phone's saved IPv4 address or a `.local` hostname that resolves to it. Avoid Wi-Fi broadcast and multicast.
  - Header (28 bytes): ASCII `"VBAN"`, `format_SR = 0x10` (`44,100 Hz`, `VBAN_SRList[16]` with `VBAN_PROTOCOL_AUDIO = 0x00`), `format_nbs = 0xFF` (`256` samples/packet, ~5.8 ms), `format_nbc = 0x01` (stereo), `format_bit = 0x01` (`VBAN_DATATYPE_INT16`, `VBAN_CODEC_PCM`), stream name `"Stream1"` (16-byte null-padded ASCII), little-endian `uint32` `nuFrame` counter.
  - Payload: `1,024` bytes of interleaved 16-bit signed little-endian stereo PCM → **`1,052` bytes/packet**.
- **Windows capture gotchas:**
  - Resample WASAPI loopback input (commonly 48 kHz float32) to **44.1 kHz, 16-bit stereo PCM**.
  - Handle WASAPI loopback silence (Windows stops invoking capture callbacks when no app plays audio) so resuming playback does not click or stall the receiver.
  - Pace outgoing VBAN packets smoothly every **~5.8 ms** (`WindowsTimerPrecision` background throttling opt-out + `timeBeginPeriod(1)` + bounded `PacedFrameRing`) so Windows' 15.6 ms polling bursts never trigger `Overload`/`Underrun` on VBAN Receptor Lite.
  - Support `Follow Default` (tracks Windows default playback device changes) and `Pinned Device` (e.g., `Speakers (Realtek(R) Audio)`).
- **Hot-path allocations:** Reuse packet buffers in the audio send loop to keep GC pauses off the streaming path.
- **Minimal tray UX:** System-tray icon (`Streaming` / `Starting` / `Paused` / `Error`), left-click Start/Pause toggle, right-click menu (`Start/Pause`, `Set Mobile Phone IP / Hostname`, `Audio Source`, `Start with Windows`, `Quit`).

## Module boundaries

Keep each responsibility owned in one place:

1. **`WasapiLoopbackPipeline` + `PacedVbanSenderLoop` + `WindowsTimerPrecision` + `AudioDeviceService` + `StereoNormalizingSampleProvider` + `AudioStreamController`** (`src/LanSpeaker.App/Audio/`) — WASAPI loopback capture, default-device switching, stereo normalization (passthrough stereo, duplicate mono, FL/FR extraction for >2 channels), resampling to 44.1 kHz 16-bit stereo, silence keep-alive, 5.8 ms paced transmission, and the `Streaming | Starting | Paused | Error` state machine.
2. **`VbanPacketizer` + `StereoFrameChunker` + `PacedFrameRing`** (`src/LanSpeaker.Core/`) — Pure 28-byte VBAN header + 1,024-byte PCM frame packing, fixed 256-sample frame chunking, bounded frame ring, and `nuFrame` increment; unit-testable with no audio hardware or network.
3. **`UdpVbanSender` + `TargetEndpoint`** (`src/LanSpeaker.Core/`) — Validates and resolves unicast IPv4 or `.local` mDNS hostnames and sends UDP packets to port `6980`, surfacing errors cleanly.
4. **`TrayApplicationContext` + `TargetHostDialog` + `StartupManager` + `AppConfigStore`** (`src/LanSpeaker.App/Tray/`, `src/LanSpeaker.Core/`) — Persisted target, audio source mode, Windows startup entry, and system-tray shell.

## Repository layout & commands

- Solution: `LanSpeaker.slnx`
  - `src/LanSpeaker.Core/` — pure `net10.0` VBAN packetizer, stereo frame chunker, bounded `PacedFrameRing`, target validation, config store, streaming status, and UDP sender.
  - `src/LanSpeaker.App/` — `net10.0-windows` WinForms tray app (`LanSpeaker.exe`) using `NAudio.Wasapi` 3.4.0 (`WasapiRecorderBuilder` loopback + silent `WasapiPlayer` keep-alive + `MMDeviceNotificationClient`).
  - `tests/LanSpeaker.Core.Tests/` — unit + loopback UDP tests for `LanSpeaker.Core`.
  - `tests/LanSpeaker.App.Tests/` — stereo normalization tests + live Windows WASAPI loopback-to-UDP end-to-end tests.
- Run commands inside `c:\Projects\side-projects\lan-speaker\`:
  - Build: `dotnet build LanSpeaker.slnx`
  - Test: `dotnet test LanSpeaker.slnx`
  - Run tray app: `dotnet run --project src/LanSpeaker.App`
  - Publish single-folder app: `dotnet publish src/LanSpeaker.App -c Release -o publish`
