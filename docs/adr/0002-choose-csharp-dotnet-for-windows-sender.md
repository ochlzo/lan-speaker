# 0002 — Use C# (.NET 10) for the Windows Audio Sender

- **Status:** Accepted
- **Date:** 2026-12-22
- **Scope:** Windows sender language, runtime, audio capture, and system-tray shell

## Context

Phase 1 requires a lightweight Windows 11 system-tray daemon that:

- Captures all system audio via Windows WASAPI loopback and tracks default playback device switches.
- Resamples arbitrary Windows mix formats (commonly 48 kHz float32) to 44.1 kHz 16-bit stereo PCM.
- Sends fixed 1,052-byte VBAN UDP packets every ~5.8 ms with minimal jitter.
- Provides a native system-tray icon, context menu, and a simple dialog to set the target iPhone IP or `.local` hostname.

The host machine already has **.NET 10 SDK (`10.0.103`)** and **Node.js (`v22.23.2`)** installed, and does not have `rustup` or Visual Studio C++ Build Tools installed. A core goal is shipping software that is easy to trace, verify, and modify.

## Decision

Implement the Windows sender in **C# (.NET 10)** using **`NAudio`** for Windows WASAPI loopback, device notifications, and resampling, paired with native Windows Forms (`NotifyIcon` + lightweight input dialog) for the system-tray shell and `System.Net.Sockets.UdpClient` for VBAN UDP transport.

## Alternatives Considered

1. **Rust (`wasapi` + `rubato` + `tray-icon`) (Rejected for v1):**
   - Strong zero-GC determinism and smaller runtime footprint (~3–5 MB `.exe`, ~10 MB RAM).
   - Rejected because it requires a one-time ~2–4 GB toolchain install (`rustup` + Visual Studio C++ Build Tools), wires together multiple smaller community crates plus custom Win32/GUI glue for the IP prompt, and adds ownership/COM FFI complexity that makes tracing audio/threading bugs harder — while Wi-Fi jitter (~5–20 ms) and iOS buffering (~15–40 ms) completely dwarf sub-millisecond runtime differences.
2. **Node.js (Rejected):**
   - Lacks native Windows WASAPI loopback support, requiring native C++ addons or spawning an external capture helper binary.

## Consequences

- **Zero toolchain setup:** Builds immediately with the installed `.NET 10` SDK and ~1–2 s incremental rebuilds.
- **Mature Windows audio & tray support:** `NAudio` handles Windows audio driver quirks, format conversion, and default-device change events cleanly, while WinForms provides native tray and input dialog controls out of the box.
- **GC discipline required on hot path:** To avoid allocation-induced jitter during 5.8 ms packet intervals, the capture/packetize/send path must reuse pre-allocated buffers.
- **Footprint:** Slightly higher idle RAM (~35–50 MB vs. ~10 MB in Rust) and relies on the local .NET 10 runtime unless published self-contained — an acceptable trade-off for maintainability on a Windows 11 desktop.
