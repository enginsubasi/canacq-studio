# Development progress

Development was started by the maintainer on 2026-12-25. This file lets work resume after an interruption.

## Limits for unattended work

- Local commits on `main`, authored by the maintainer alone. No push.
- The adapter is used only in mode `0x03` (loopback and silent).
- NuGet packages only under MIT, BSD, or Apache licenses.
- Decisions made on the maintainer's behalf are recorded in the design documents.

## Status

- [x] Phase 1: MVP implemented, see [plan](plan-mvp.md). Open: the live network tests below
- [ ] Phase 2: measurement and analysis

## Measured

| What | Result |
|------|--------|
| Simulated 21,000 frames/s in the real window, 50 s, release build | 10 to 16% of one CPU core, about 210 MB, stable |
| 15.5 million frames, one hour of a full 500 kbit/s bus | processed at 870,000 frames/s, managed memory grew by 9 MB, 372 MB on disk |
| Real adapter, mode `0x03`, 1,650 frames/s | 4,965 of 4,965 frames returned, median round trip 1.6 ms |
| Process killed during a measurement | all frames up to the last second recoverable |

## Waiting for the maintainer

- Phase 0 tests on the live network
- One-hour MVP test on the live network
- Review of the decisions in the [MVP design](../specs/2026-12-25-mvp-design.md)

## Next step

Phase 2: MDF4 and BLF files.
