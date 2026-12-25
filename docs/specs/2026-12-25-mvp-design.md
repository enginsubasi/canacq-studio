# MVP technical design

Implements phase 1 of the [roadmap](2026-12-25-roadmap-design.md). The maintainer was away while this was written and delegated these choices, so they are decisions made on their behalf and open to revision.

## Approaches

1. **UI-independent core library with a disk-backed frame store and polling views** (chosen). Reception never waits for the display, memory stays bounded, and every part is testable without a window.
2. **Event stream to view models.** Common in desktop applications, but each frame costs a UI notification: the failure this project exists to avoid.
3. **In-memory ring buffer only.** Simplest and fast, but old frames disappear during a long measurement.

## Structure

| Project | Responsibility |
|---------|----------------|
| `src/CanAcq.Core` | Protocol, device connection, frame store, statistics, databases, recordings, transmit scheduling, project files. No UI dependency. |
| `src/CanAcq.App` | Avalonia application |
| `tests/CanAcq.Core.Tests` | Unit and load tests of the core |
| `tests/CanAcq.App.Tests` | Headless UI tests |

## Data flow

A dedicated thread reads bytes, parses frames, assigns times, and appends to the frame store. The store, statistics, signal series, and recorder consume batches from it. Views poll at a fixed rate and read only the visible rows.

- **Frame:** 24 bytes, holding time in nanoseconds since measurement start, ID, flags, length, and data.
- **Paged store:** append-only file with a small page cache. It also holds the index of frames matching a filter. It is the crash recovery file.
- **Timestamps:** taken when a read completes, then corrected by the wire time of the bytes that followed each frame. Never decreasing.
- **Signal series:** bounded; when full, neighboring samples are merged while keeping minima and maxima.

## Safety rules

- The adapter starts in silent mode. Transmitting needs normal or loopback mode and a separate transmit switch.
- The transmit switch turns off on disconnect and is never restored from a project file.
- A sent frame is labeled as sent to the adapter, never as delivered.
- Software loss, parse errors, and buffer level are always visible. Adapter loss is shown as not reported.

## Choices

- .NET 10 (first built on .NET 9), Avalonia 12, DbcParserLib, System.IO.Ports, xUnit.
- The trace and graphics are custom-drawn controls, because general-purpose tables and charts are the main performance risk.
- All colors are theme resources. Only the light theme is offered at first.
