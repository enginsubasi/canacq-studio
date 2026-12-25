# Discussion notes

Running record of scoping discussions and the **primary reference when design starts**. It separates what the maintainer stated from what is only proposed. Not a design.

**Gate:** the maintainer started development on 2026-12-25.

## Stated by the maintainer

### 2026-12-24

**Problems with the vendor tool**

- It bloats and becomes unusable when CAN traffic is heavy.
- It looks amateurish and monotonous.
- The converter hardware appears more capable than the vendor software allows.

**Goals, in order**

1. Solve the problems above.
2. Come as close as feasible to tools from companies such as Vector and ETAS: a high-quality interface that gives good control.

**Also wanted**

- A control section dedicated to automotive OBD-2.

**Technology**

- Preference: reach the goals without installing anything new. If that is not possible, C# with Avalonia is approved.
- Outcome: C# with Avalonia on the already installed .NET 9 SDK. Avalonia is a NuGet package restored per project, not a system installation. .NET 9 went out of support in November 2026, so the project moved to .NET 10 LTS, supported until November 2028, on 2026-12-25 with the approval of the maintainer.

**Vendor tool slowdown**

- The maintainer suspects the user interface rather than the adapter.

**Interface questions**

- Deferred by the maintainer; to be settled later.

**OBD-2 scope and order** (follow-up)

- Agreed to proceed with the proposed first-release approach.
- OBD-2 follows: reading, then clearing trouble codes, then manufacturer-specific control if feasible.
- OBD-2 details are parked for a later discussion.

The first release is the core tool without OBD-2; the approved roadmap places OBD-2 in phase 4.

**Hardware**

- The maintainer has an adapter available for testing and serial capture.

**Project constraints**

- Open source, built specifically for the Waveshare USB-CAN-A.
- Everything in the repository is in English.

### 2026-12-25

- Vector CANalyzer is the main model for acquisition, display, plotting, and analysis; ETAS INCA is a further reference.
- Use open data formats and published protocols where they exist.
- The [roadmap](2026-12-25-roadmap-design.md) is approved: an MVP, then phases 2 to 5.
- The theme is selectable by design. Light comes first, dark later.
- Periodic transmit is part of the MVP.
- Phase 5, measurement and calibration, stays in the plan.
- The maintainer's existing bench DBC should be importable.

## Technical implications

Device facts are in [`docs/device/`](../device/).

- **Heavy traffic is the first acceptance criterion.** The calculated worst case is about 21,000 frames/s, for zero-length standard frames at 1 Mbps. Reception, storage, and display should be decoupled, with bounded memory and a display that redraws at a fixed rate rather than per frame.
- **The cause of the vendor slowdown is unconfirmed.** Its executable uses Qt's item-based table (`QTableWidget`, `insertRow`, `removeRow`) and has no visible thread usage, so per-frame row updates on the same thread that reads the serial port are the likely cause. If so, a slow display would also delay reading and could lose data. The serial link itself is not the limit: 4,300 eight-byte frames/s need at most 86,000 of 200,000 bytes/s.
- **The software cannot remove adapter limits.** No hardware timestamps, a 20-message buffer, no CAN FD, one channel. Precise timing analysis comparable to Vector or ETAS hardware is out of reach.
- **Silent mode is `0x02`, not `0x01` as the vendor wiki says.** Tested on the maintainer's adapter; that it never drives the bus still needs a second CAN node to confirm.
- **The adapter gives no feedback** on configuration commands or undelivered frames, at least in the encoding tested. The interface must not show a frame as delivered merely because it was sent.
- **The adapter silently drops transmitted frames sent in groups.** Sending must be evenly spaced; see the measurements in the protocol document.
- **The adapter must settle after configuration.** Sending too early can silently disable transmission for the whole session; see the protocol document.
- **Some hardware functions have no documented command**, including bus status and manual bit timing. Exposing them depends on capturing serial traffic from a real adapter.
- **OBD-2 on CAN needs a transport layer.** Responses longer than one frame use ISO-TP (ISO 15765-2), where the host must send flow control frames in time. Latency over the serial link needs measuring.
- **OBD-2 requests transmit on a vehicle bus.** Silent mode cannot be used for them. The vendor wiki also notes that the adapter's 120 ohm termination may need to be disconnected on vehicles.

## Technology alternatives considered

- C++ with Qt 6: highest performance ceiling, slower development. Fallback if a prototype misses the traffic target.
- Web UI (Electron or Tauri): easiest to style, but every high-rate stream crosses a process boundary.
- Python with PySide6: fastest to start, hardest to keep smooth under heavy traffic.

## Open questions

1. What does a typical working session look like?
2. Target operating systems for the first release?
3. Who is the audience besides the maintainer?

## Pending hardware work

The adapter was connected to the live bench on 2026-12-25. Listening works; sending makes the adapter miss received frames. Results are in [protocol.md](../device/protocol.md#2026-12-25-live-network). The maintainer allowed sending on the bench for that session; only an unused 29-bit identifier was sent.

The network is the maintainer's own test bench: 500 kbit/s, 11-bit IDs, 8-byte frames, about 2,700 frames/s at about 62% load, up to about 4,300 frames/s at full load. A DBC file exists. It has no extended frames.

Connection order, because the adapter was left in normal mode at 500 kbps and a wrong bit rate in normal mode can disturb a live network:

1. Plug in USB with the CAN terminal disconnected.
2. Set silent mode (`0x02`) and the network's bit rate.
3. Connect CAN_H and CAN_L. Check whether the adapter's 120 ohm termination is needed.

Tests:

- **Silent mode receives:** traffic arrives while in `0x02`.
- **Silent mode does not transmit:** a frame sent in `0x02` is not seen by another node.
- **Silent mode does not acknowledge:** power exactly one other node. In normal mode the adapter should receive its frames; in silent mode it should receive none, because an unacknowledged frame ends in an error. On a larger network, other nodes acknowledge and hide the result.
- **Vendor slowdown cause:** run the vendor tool on the busy network with the normal list and then with "Overlay display", watching CPU and memory. If only the normal list degrades, the display is the cause.
- **Heavy traffic:** the network can generate close to 100% bus load, which gives a real measurement of adapter frame loss.
- **Undocumented commands:** capture serial traffic from the vendor tool. No second node is needed; a serial monitoring tool must be chosen and installed.
