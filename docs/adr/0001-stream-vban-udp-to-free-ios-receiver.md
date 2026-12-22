# 0001 — Send audio to VBAN Receptor Lite over unicast UDP

**Accepted** · 2026-12-22

## Context

lan-speaker sends Windows playback audio to one iPhone over local Wi-Fi. For video playback, the sound needs to stay close to the picture. For audio-only use, playback needs to continue when the phone locks. The first release should work with a free receiver that users can install from the App Store.

## Decision

Use **VBAN Receptor Lite** on the iPhone. Send a single VBAN audio stream directly to the phone over UDP. The user supplies an IPv4 address or a `.local` hostname. The default destination port is `6980`.

The [packetizer](../../src/LanSpeaker.Core/VbanPacketizer.cs) uses the following settings for receiver compatibility.

| Setting | Value |
| --- | --- |
| Stream name | `Stream1` |
| Audio format | 44.1 kHz stereo, signed 16-bit little-endian PCM |
| Samples per packet | 256 per channel, interleaved |
| Packet size | 28-byte VBAN header and 1,024 bytes of audio, totaling 1,052 bytes |

Each packet carries about 5.8 ms of audio (256 samples per channel at 44,100 samples per second). The [sender](../../src/LanSpeaker.App/Audio/PacedVbanSenderLoop.cs) uses that interval to pace transmission. Capture, network delivery, receiver buffering, and audio output all contribute to the delay a listener hears.

## Alternatives

- **A Safari receiver** would avoid an app install. We ruled it out for the first release because of the risk of playback delays from media buffering and interruptions when the screen locks.
- **A custom Swift receiver** would give the project control over buffering and the playback interface. It would also require maintaining and distributing an iOS app. A future receiver can use the same VBAN stream.
- **UDP broadcast** would avoid configuring a destination address. We chose unicast because only one phone needs the stream and we wanted to avoid delays from Wi-Fi access points buffering broadcast traffic.

## Consequences

The sender converts Windows playback audio to a fixed format even when the playback device uses a different sample rate. Changes to the stream name or format require a compatibility check with VBAN Receptor Lite.

The phone must be reachable at the configured address and port. If its address changes, the user may need to update the destination. The receiver controls playback buffering, so users can trade lower delay for smoother playback on an unreliable network.
