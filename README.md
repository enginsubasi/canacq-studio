# CANAcq Studio

An open-source CAN analyzer for the [Waveshare USB-CAN-A](https://www.waveshare.com/wiki/USB-CAN-A) adapter, built to stay responsive on a full bus.

![Live measurement with trace, graphics, data, statistics and transmit panes](docs/images/live.png)

> **Status:** beta, version 0.2. Listening was tested with real hardware on a live 500 kbit/s network: 2.4 million frames without a loss. Diagnostics and calibration ran only against simulations, not yet with a real vehicle or ECU. See the [changelog](CHANGELOG.md), [roadmap](docs/specs/2026-12-25-roadmap-design.md), and [progress](docs/development/progress.md).

## Features

- Trace in chronological or fixed-position view, with filter, search, and decoded signals
- DBC databases: Intel and Motorola byte order, signed, float, and multiplexed signals, value names
- Live signal plots with zoom and two cursors
- Rate, cycle time, and estimated bus load per message
- Recording and opening of ASAM MDF 4, Vector ASC, and Vector BLF files; export to CSV
- Recording on trigger with time before and after the event; replay to the bus
- Formulas over signals, scatter plot, histogram, and comparison of two recordings
- Single and periodic transmission behind a separate transmit switch
- Signal-level editing with waveforms, auto reply, custom panels, and C# scripts
- OBD-2 live values, trouble codes, freeze frames, test results, readiness, and VIN over ISO-TP
- UDS: finds the control units of Volkswagen Group vehicles, reads and clears their trouble codes
- A2L import; measurement and calibration of values, curves, and maps over XCP on CAN, with seed and key, pages, and permanent storage
- Finds missing frames and wrong checksums from the counters in the messages, with a report
- Listens silently by default
- Recovers measurements after a crash

The adapter has no clock, so timestamps come from the computer. It does not report frames it drops, and it misses some received frames while sending on a busy bus.

## Download

Packages for Windows and Linux are on the [releases page](https://github.com/enginsubasi/canacq-studio/releases). Unpack and start `CANAcqStudio`; .NET is included. Windows also needs the CH341SER driver from the Waveshare wiki. The packages are not signed, so Windows may warn at the first start. The Linux package has not been tried with an adapter.

## Run from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download). On Windows, also the CH341SER driver from the Waveshare wiki.

```sh
dotnet run --project src/CanAcq.App -c Release
```

No adapter at hand? Add `-- --demo` to the command to see simulated traffic. The [user guide](docs/user-guide/README.md) explains the rest.

## Repository layout

| Path | Contents |
|------|----------|
| [`src/`](src/) | `CanAcq.Core` (protocol, storage, analysis) and `CanAcq.App` (user interface) |
| [`tests/`](tests/) | Unit, load, UI, and adapter tests |
| [`samples/`](samples/) | Sample DBC and A2L files for the simulations |
| [`docs/device/`](docs/device/) | Device facts and serial protocol, with hardware measurements |
| [`docs/specs/`](docs/specs/) | Scope and design documents |
| [`docs/development/`](docs/development/) | Plans and progress |
| [`docs/references/`](docs/references/) | Index of source material |

## License

Released under the [MIT License](LICENSE).

This is an independent project, not affiliated with or endorsed by Waveshare.
