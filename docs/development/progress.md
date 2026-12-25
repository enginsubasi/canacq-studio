# Development progress

Development was started by the maintainer on 2026-12-25. This file lets work resume after an interruption.

## Limits for unattended work

- Local commits on `main`, authored by the maintainer alone. They are pushed directly since the maintainer allowed it on 2026-12-25.
- The adapter is used only in mode `0x03` (loopback and silent).
- NuGet packages only under MIT, BSD, or Apache licenses.
- Decisions made on the maintainer's behalf are recorded in the design documents.

## Status

- [x] Phase 1: MVP implemented, see [plan](plan-mvp.md). Open: the live network tests below
- [x] Phase 2: measurement and analysis. MDF, BLF, and signal decoding agree with MATLAB, see below
- [x] Phase 3: stimulation and automation
- [x] Phase 4: diagnostics, tested only against a simulated ECU. Extended in 0.2 with the control units of Volkswagen Group vehicles, see [diagnostics.md](../device/diagnostics.md). Writing UDS services other than clearing codes are left for a decision by the maintainer
- [x] Phase 5: measurement and calibration over XCP, tested only against a simulated ECU. Extended in 0.2 with seed and key, pages, storage, events, and a software check. Not done: CCP

## Measured

| What | Result |
|------|--------|
| Simulated 21,000 frames/s in the real window, 50 s, release build | 10 to 16% of one CPU core, about 210 MB, stable |
| 15.5 million frames, one hour of a full 500 kbit/s bus | processed at 870,000 frames/s, managed memory grew by 9 MB, 372 MB on disk |
| Real adapter, mode `0x03`, 1,650 frames/s | 4,965 of 4,965 frames returned, median round trip 1.6 ms |
| Real adapter, mode `0x03`, own Windows serial layer, silent bus | 4,598 of 4,598 frames returned in 3 s, none damaged, median round trip 1.6 ms; also through the window |
| Real adapter, one write | 0.2 ms, up to 45 ms on a busy computer. Frames start 0.6 ms apart and at least 0.3 ms after the previous write ended, about 1,570 frames/s, 12,669 of 12,669 returned |
| Live bench, 2,686 frames/s, receiving and storing without a window | about 3% of one core with the own Windows serial layer, 21 to 26% before with `System.IO.Ports`. Same number of reads (2,200 per second) and the same timestamp quality |
| Live bench, own serial layer, 5 minutes in silent mode while the tests ran | 814,157 frames, none missing, no overruns, no wrong checksums |
| Live bench with the window, six plotted signals, vehicle standing still | 16 to 20% of one core from about 20 s after the start, 21 to 34% before plot lines were shortened. During the first 15 s about 35%, because .NET still compiles in the background; the packaged version is compiled in advance and needs about 18%. Earlier values of 57 to 116% included that phase, screen automation, or a busy computer |
| Process killed during a measurement | all frames up to the last second recoverable |

## Counter and checksum checks

The checks were compared with frames built by independent C code for a 4-bit counter and an XOR checksum: 5,000 frames without a false alarm, 49 of 49 removed frames counted, 50 of 50 detectable bit errors found. With 3% random losses and uneven arrival the count is exact. On the live bench, 4 of 1,581,765 frames were missing in ten minutes of listening with the window, and 0 of 2,424,984 in 15 minutes without it; see [protocol.md](../device/protocol.md#2026-12-25-live-network).

## Compared with MATLAB

Checked on 2026-12-25 with R2024b and its Vehicle Network Toolbox, which reads DBC and BLF through Vector libraries.

| What | Result |
|------|--------|
| Our `.mf4`, 50,006 frames including remote and error frames | identical in content and time; `canMessageTimetable` converts all 50,004 data frames |
| Our `.blf`, same frames | identical in content and time; MATLAB does not show the direction |
| A `.blf` written by MATLAB, 1,999 frames | read identically by our reader |
| Signal values of the sample DBC, the bench DBC, and a generated DBC with 699 signals | 11,601 of 11,601 common values equal: Intel and Motorola, signed, float, double, multiplexed, extended IDs |

Vector libraries refuse a DBC whose `CM_` lines follow its `BA_` lines, with only "Unspecified error". Our reader accepts it. The bench DBC has this order; a copy with `CM_` moved before `BA_DEF_` opens.

## Waiting for the maintainer

In a sensible order:

1. **Sending seen by another node.** Send slowly on the live network while another node or tool shows the frames, and check that the bus is not disturbed.
2. **One hour on the live network** to finish phase 1. Ten minutes are done. Set up the checksum under Measurement > Counters and checksums, and save the report at the end.
3. **Silent mode proof** with exactly one other node.
4. **Open a recorded `.mf4` and `.blf`** in CANalyzer or asammdf. MATLAB already reads both.
5. **Serial capture of the vendor tool** for bus status, ID list, and manual bit timing.
6. OBD-2 on a real vehicle, parked, following the [first connection](../user-guide/README.md#first-connection-to-a-vehicle). Reading first; clearing only after a saved report.
7. XCP on a real ECU; one bench board needs a small XCP slave first.

Decisions to review:

- The choices in the [MVP design](../specs/2026-12-25-mvp-design.md)
- Whether detachable panes are enough or full docking is wanted
- Whether writing UDS services should ever be offered
- Whether CCP is needed next to XCP

## Known limits

- On Linux only the automated tests ran, on GitHub and without the timing tests. The adapter and a real window were tried only on Windows.
- While sending on a busy bus, the adapter misses received frames; see [protocol.md](../device/protocol.md#2026-12-25-live-network). The application cannot prevent it.
- On Windows the serial port is read through the Windows API, elsewhere through `System.IO.Ports`. With the Windows layer, sending works in mode `0x03`; sending on a real bus and unplugging the adapter were not yet tried.
- Plotting signals that change with every sample costs more than the measured value above. Horizontal parts of a line cost almost nothing.
- Seed and key was tried with a small library built for the test, not with one of a manufacturer.
- Transmitting is limited to about 1,600 frames per second by the adapter.
- The custom-drawn tables are not readable by screen readers.
- Tests that use the adapter run only when `CANACQ_HARDWARE_PORT` names its port. They use mode `0x03` only.
- Run the App tests and the timing tests of the core one after the other, without other load. Above roughly 60% processor load the checks for a responsive window and for periodic sending fail.

## Next step

Items 1, 2, and 6 above. The self-test with the new serial layer passed, so the vehicle session can start with silent listening and reading. Without the network: CCP if it is needed.
