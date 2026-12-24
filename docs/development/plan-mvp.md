# MVP Implementation Plan

**Goal:** a working replacement for the vendor tool that stays responsive on a full bus.

**Architecture:** see the [MVP technical design](../specs/2026-12-25-mvp-design.md).

**Tech stack:** C#, .NET 9, Avalonia 12, DbcParserLib, System.IO.Ports, xUnit.

**Spec:** [roadmap](../specs/2026-12-25-roadmap-design.md), [protocol](../device/protocol.md)

## Global constraints

- English only. MIT, BSD, or Apache licensed packages only.
- Local commits on `main`, authored by the maintainer alone. No push.
- Unattended hardware tests use mode `0x03` only.
- Synthetic load target: 21,000 frames/s with no software loss and bounded memory.

## Review focus

1. Adapter unplugged during a measurement: the measurement ends cleanly and data is kept.
2. Garbage or partial bytes on the serial link: the parser resynchronizes and counts the error.
3. A frame shorter than the DBC message: signals outside the data are not shown.
4. ASC files written by other tools: other bases, extended IDs, remote and error lines, comments.
5. A regional format with a decimal comma: files are written and read identically.

## Tasks

Each task: failing tests, implementation, passing tests, commit.

- [ ] **1. Protocol.** `CanFrame`, `FrameCodec.Encode`, `AdapterConfig.ToBytes`, `StreamParser.Feed`. Tests use every example frame in the protocol document, split at every byte boundary.
- [ ] **2. Paged store.** `PagedStore<T>` with `Append`, `Count`, `Read`. Tests: more data than the cache, concurrent reader, recovery of a leftover file.
- [ ] **3. Device and measurement.** `IByteLink`, `SerialLink`, `SimulatedLink`, `Measurement`. Tests: order, timestamps, unplugging, 21,000 frames/s.
- [ ] **4. Statistics.** Rate, cycle minimum, average, and maximum per ID; estimated bus load.
- [ ] **5. Database.** DBC loading, decoding, and encoding, including Motorola byte order, signed, multiplexed, and float signals.
- [ ] **6. Recording.** ASC writer and reader, CSV export.
- [ ] **7. Transmit.** Single and periodic lists behind the transmit switch.
- [ ] **8. Project file.** Versioned JSON.
- [ ] **9. Application shell and theme.**
- [ ] **10. Trace, data, statistics, graphics, and transmit panes.**
- [ ] **11. Load test with the UI, adapter test in mode `0x03`, screenshots, user guide.**
