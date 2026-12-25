<div align="center">

# CANAcq Studio

**An open-source CAN analyzer for the [Waveshare USB-CAN-A](https://www.waveshare.com/wiki/USB-CAN-A).**<br>
Trace, decode, plot, record, transmit, diagnose, and calibrate, without slowing down on a full bus.

[![Build](https://github.com/enginsubasi/canacq-studio/actions/workflows/build.yml/badge.svg)](https://github.com/enginsubasi/canacq-studio/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/enginsubasi/canacq-studio?include_prereleases&label=release)](https://github.com/enginsubasi/canacq-studio/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-1f64b4)](LICENSE)

[**Download**](https://github.com/enginsubasi/canacq-studio/releases) · [User guide](docs/user-guide/README.md) · [Changelog](CHANGELOG.md) · [Roadmap](docs/specs/2026-12-25-roadmap-design.md)

![Live measurement with trace, graphics, data, statistics and transmit panes](docs/images/live.png)

</div>

## Get started

1. Download the package for Windows or Linux from the [releases page](https://github.com/enginsubasi/canacq-studio/releases) and unpack it. .NET is included.
2. On Windows, install the CH341SER driver from the Waveshare wiki.
3. Start `CANAcqStudio`, choose the port and the bit rate, and press F5. The adapter only listens until you decide otherwise.

No adapter at hand? Choose one of the simulations in the port list: bus traffic, a vehicle with several control units, or an ECU with XCP.

The packages are not signed, so Windows may warn at the first start.

## What it does

| | |
|---|---|
| **Measure** | Chronological and fixed-position trace, filter and search, DBC decoding, live plots with two cursors, rate and cycle time per message, estimated bus load |
| **Record** | ASAM MDF 4, Vector BLF and ASC, CSV export, recording on trigger with time before and after the event, recovery after a crash |
| **Analyze** | Formulas over signals, histogram, scatter plot, comparison of two recordings, missing frames and wrong checksums found from the counters in the messages |
| **Stimulate** | Single and periodic frames, signal editing with waveforms, auto reply, replay, custom panels, C# scripts |
| **Diagnose** | OBD-2 live values, trouble codes, freeze frames, test results, readiness; control units of Volkswagen Group vehicles over UDS |
| **Calibrate** | A2L import, measurement and calibration of values, curves, and maps over XCP on CAN, with seed and key, pages, and data sets |

<table>
<tr>
<td width="50%"><img src="docs/images/diagnose.png" alt="Diagnose tab with live values, trouble codes and readiness monitors"></td>
<td width="50%"><img src="docs/images/calibrate.png" alt="Calibrate tab with a torque map, its curve and measured values"></td>
</tr>
<tr>
<td align="center">Diagnose, shown with the simulated vehicle</td>
<td align="center">Calibrate, shown with the simulated ECU</td>
</tr>
</table>

## How far it is

Version 0.2 is a beta. What has been shown, and what has not:

| Area | Evidence |
|------|----------|
| Listening | 2,424,984 frames in 15 minutes on a live 500 kbit/s network at 64% load, none missing |
| Recordings and decoding | MDF 4 and BLF files and 11,601 signal values agree with MATLAB |
| Processor load | About 3% of one core for receiving, 16 to 20% with the window at 2,700 frames/s |
| Transmitting | Works with the adapter alone; not yet confirmed by a second node on a bus |
| Diagnostics, calibration | Simulations only, no real vehicle or ECU yet |
| Linux | Automated tests only, not yet with an adapter |

Details are in the [progress notes](docs/development/progress.md).

### Limits of the adapter

One channel, no CAN FD, no clock, and no report of bus errors. Timestamps therefore come from the computer. While sending on a busy bus, the adapter misses some received frames, so measure in Silent mode when every frame matters.

## Safety

Transmitting has its own switch, which is off after every start. Trouble codes are cleared only after a confirmation, with the engine off and the vehicle standing. Writing to an ECU stays locked until you allow it. Coding, actuator tests, and security access of vehicles are not offered.

Read [connecting to a vehicle](docs/device/diagnostics.md#connecting) before you plug anything in. **Never connect pin 16** of the diagnostic connector: it carries the battery voltage.

## How it works

```mermaid
flowchart LR
  bus((CAN bus)) --> adapter[USB-CAN-A]
  adapter -- "serial, 2 Mbaud" --> receive[Receive thread]
  receive --> store[(Frame store on disk)]
  store --> statistics[Statistics]
  store --> signals[Signals and formulas]
  store --> checks[Counters and checksums]
  store --> recorder[Recorder]
  store --> dialogue[Diagnostics and XCP]
  statistics & signals & checks --> window[Window, about 15 times per second]
  dialogue --> gate[Transmit switch]
  window --> gate
  gate --> adapter
```

One thread does nothing but receive. Everything else follows the stored frames at its own pace, so a slow window cannot cause a loss.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet run --project src/CanAcq.App -c Release
dotnet test
```

Add `-- --demo` to the first command to start with simulated traffic.

| Path | Contents |
|------|----------|
| [`src/`](src/) | `CanAcq.Core` (protocol, storage, analysis) and `CanAcq.App` (user interface) |
| [`tests/`](tests/) | Unit, load, UI, and adapter tests |
| [`samples/`](samples/) | DBC and A2L files for the simulations |
| [`build/`](build/) | Packaging script |
| [`docs/device/`](docs/device/) | Serial protocol of the adapter, measured on hardware, and vehicle diagnostics |
| [`docs/development/`](docs/development/) and [`docs/specs/`](docs/specs/) | Progress, plans, and design documents |

## License

Released under the [MIT License](LICENSE). The packages contain [third-party software](THIRD-PARTY-NOTICES.md).

This is an independent project, not affiliated with or endorsed by Waveshare, Vector, ETAS, or Volkswagen.
