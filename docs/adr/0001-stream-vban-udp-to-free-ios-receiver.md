# 0001 — Stream VBAN over Unicast UDP to Free VBAN Receptor Lite

- **Status:** Accepted
- **Date:** 2026-12-22
- **Scope:** Audio transport protocol and Phase 1 iOS receiver strategy

## Context

The host Windows 11 PC has broken physical audio hardware while Windows still renders audio internally to `Speakers (Realtek(R) Audio)`. The goal is a $0 daily-use replacement that streams all PC audio to an iPhone 11 over local Wi-Fi with:

- Near-zero latency (tight enough for video lip-sync and everyday desktop use).
- Reliable playback while the iPhone screen is locked.
- Zero Apple Developer Program cost ($99/yr) and a Windows-only development machine (no Mac).

## Decision

Build a custom Windows sender that captures system audio via WASAPI loopback, resamples to **44.1 kHz, 16-bit signed stereo PCM**, and emits **VBAN** packets (28-byte header + 1,024-byte payload = 1,052 bytes, 256 samples/packet, ~5.8 ms/packet, stream name `Stream1`) over **unicast UDP port `6980`** to the free App Store app **VBAN Receptor Lite**.

Keep the Windows sender cleanly decoupled so an optional **Phase 2** custom sideloaded Swift iOS receiver can later consume the exact same 28-byte VBAN packet format without changing the PC sender.

## Alternatives Considered

1. **iOS Safari web client (Rejected):**
   - Standard HTML `<audio>` streaming survives screen lock reliably, but CoreMedia/AVFoundation buffers **2–5+ seconds** (LL-HLS ~1–2 s), failing the near-zero-latency goal by an order of magnitude.
   - WebRTC receive-only and WebSocket + `AudioWorklet` can achieve ~30–100 ms on LAN, but both require **HTTPS** on non-localhost LAN IPs (installing and trusting a custom CA certificate on the iPhone) and remain fragile when the screen locks (WebKit Ambient audio-session defaults, background JS/socket throttling, Low Power Mode and interruption drops).
2. **Custom sideloaded Swift iOS app on Day 1 via Free Apple ID (Deferred to optional Phase 2):**
   - Verified viable: Apple's free Personal Team permits `UIBackgroundModes: audio` + `AVAudioSession` `.playback`; unsigned `.ipa` builds run on GitHub Actions `macos-latest`; Sideloadly or SideStore can refresh signatures over Wi-Fi.
   - Deferred because free Personal Teams impose a **7-day expiration**, a **3-app sideload limit**, and multi-minute cloud-CI debug loops without a local Mac. Starting with free VBAN Receptor Lite solves broken PC audio immediately while preserving the same wire format for a future custom iOS client.
3. **UDP Broadcast (`255.255.255.255` / subnet `.255`) instead of Unicast (Rejected):**
   - Wi-Fi access points and iOS aggressively throttle/buffer broadcast frames for power saving, causing stutter and packet loss. Direct unicast to the iPhone's IPv4 address or `.local` mDNS hostname provides stable low-latency delivery.

## Consequences

- **Hard wire limits:** Free VBAN Receptor Lite strictly requires stream name `Stream1` and caps audio at **44.1 kHz, 16-bit, stereo** (`VBAN_SRList[16] = 0x10`, `VBAN_DATATYPE_INT16 = 0x01`). Because Windows playback endpoints commonly run at 48 kHz float32, the sender must resample and convert on the fly.
- **Expected latency:** ~35–75 ms end-to-end on healthy 5 GHz Wi-Fi (WASAPI capture ~10–20 ms + 5.8 ms packetization + ~2–10 ms LAN + ~15–40 ms VBAN Receptor Lite *Fast/Optimal* buffer) when using iPhone speakers or wired earphones. Bluetooth earphones paired to the iPhone add their own ~100–200 ms codec delay independently of Wi-Fi.
- **Firewall & network:** PC and iPhone must be on the same Private Wi-Fi LAN with UDP port `6980` permitted by Windows Defender Firewall.
- **Third-party iPhone UI in Phase 1:** Audio reception relies on VBAN Receptor Lite until/unless Phase 2 replaces it with a custom Swift app.
