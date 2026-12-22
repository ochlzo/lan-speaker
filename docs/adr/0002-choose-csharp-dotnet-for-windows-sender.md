# 0002 — Build the Windows sender with C# and .NET 10

**Accepted** · 2026-12-22

## Context

The sender runs in the Windows 11 system tray. It needs to capture the audio playing through a selected device, follow changes to the default device when requested, and keep sending audio while the user interacts with the tray menu.

The [VBAN stream](0001-stream-vban-udp-to-free-ios-receiver.md) carries about 5.8 ms of audio per packet. Windows can deliver captured audio in larger batches. Sending each batch immediately would make packets arrive in bursts.

## Decision

Use **C# and .NET 10** for the sender. NAudio provides access to Windows Audio Session API (WASAPI) loopback capture, playback device notifications, and resampling. Windows Forms provides the tray icon, menu, and settings dialog. Together they let us handle capture, device changes, and user actions in one process.

Keep Windows integration separate from the audio format and network code.

- [LanSpeaker.App](../../src/LanSpeaker.App/) owns capture, device selection, packet scheduling, and the tray interface. A dedicated sender thread reads from a bounded queue so capture callbacks and UI events do not set the transmission rate.
- [LanSpeaker.Core](../../src/LanSpeaker.Core/) groups samples into frames, builds VBAN packets, resolves the destination, and sends packets through a .NET UDP socket. These components can be tested without a Windows playback device.

## Alternatives

- **Rust** would offer direct control over memory allocation. The proposed implementation would require integrating separate libraries for capture, resampling, and the tray, plus Windows-specific code for the settings dialog. We preferred the smaller integration effort with NAudio and Windows Forms.
- **Node.js** would require a native binding or a separate process for WASAPI capture. That would add another interface to maintain and debug when playback devices change.

## Consequences

The desktop app targets Windows. A framework-dependent build requires the .NET 10 Desktop Runtime on the host. A self-contained build can bundle the runtime at the cost of a larger download.

Garbage collection can interrupt time-sensitive work. The [sender loop](../../src/LanSpeaker.App/Audio/PacedVbanSenderLoop.cs) reuses audio and packet buffers to reduce allocations. The bounded queue limits how much delay can accumulate when the sender falls behind.
