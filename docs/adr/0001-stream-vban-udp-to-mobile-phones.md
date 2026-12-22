# 0001 — Send audio to VBAN Receptor Lite over unicast UDP

**Accepted** · 2026-12-22

## Context

lan-speaker sends Windows playback audio to one mobile phone over local Wi-Fi. For video playback, the sound needs to stay close to the picture. For audio-only use, continued playback with the screen locked is desirable. Users should be able to install a free receiver from their phone's app store.

## Decision

Use [VBAN Receptor Lite](https://shop.vb-audio.com/en/ios-android/26-vban-receptor-lite.html) on iOS or Android. Send a single VBAN audio stream directly to the phone over UDP. Use the local IPv4 address displayed in the receiver, or a `.local` hostname if Windows can resolve it. The default destination port is `6980`.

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

The phone must be reachable at the configured address and port. If its address changes, the user may need to update the destination. The receiver controls playback buffering, so users can trade lower delay for smoother playback on an unreliable network. Verify playback with the screen locked on each target device. Matching the audio format alone cannot guarantee background playback.
