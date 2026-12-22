# Glossary

Shared domain terms for `lan-speaker`.

- **Audio Source Mode (`Follow Default` vs. `Pinned Device`)**: Whether capture automatically switches when Windows changes its default playback endpoint (`Follow Default`) or stays locked to one selected playback device such as `Speakers (Realtek(R) Audio)` (`Pinned Device`).
- **Loopback Capture (WASAPI Loopback)**: Recording the mixed audio stream Windows renders to a playback endpoint rather than a physical microphone; Windows stops firing capture callbacks whenever no application is playing audio.
- **Unicast Target**: The mobile phone that receives audio directly from the Windows sender. Identify it by its local IPv4 address or a hostname that resolves to that address.
- **VBAN Stream (`Stream1`)**: A real-time UDP audio stream using VB-Audio's 28-byte header and raw PCM frames on UDP port `6980` by default. **VBAN Receptor Lite** on iOS and Android requires the stream name `Stream1` and supports up to 44.1 kHz, 16-bit stereo.
