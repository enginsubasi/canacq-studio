# Roadmap: MVP and phases toward CANalyzer and INCA

**Status:** approved by the maintainer on 2026-12-25. Development starts only when the maintainer explicitly says so.

**Goal:** a CANalyzer-like tool for the Waveshare USB-CAN-A that stays fluid on a full bus. C# with Avalonia, open formats.

**Lesson from Vector:** at high load its manual describes a ring buffer, a fill indicator, cyclic display updates and a visible data-loss warning. We build these in from day one.

## Phase 0: Hardware facts (bench, no product code)
- Confirm silent mode, measure adapter frame loss, find the cause of the vendor tool's slowdown.
- Capture the undocumented commands: bus status, manual bit timing, ID list. They decide which hardware features we can offer.

## Phase 1: MVP, replaces the vendor tool
- **Theme:** all colors come from one theme file. Light ships first; dark is added later without touching the screens.
- **Connection:** port, bit rate, mode, filter. Starts in silent mode; transmitting is a separate, visible switch.
- **Trace:** chronological and fixed-position views, absolute and delta time, filter, search, pause without stopping capture.
- **Decoding:** load DBC files; signal values in the trace and in a Data window.
- **Graphics:** live signal curves with zoom, a measurement cursor and a difference cursor.
- **Statistics:** estimated bus load, rate and cycle time per ID.
- **Logging:** record to ASC, reopen it offline in the same windows, export CSV.
- **Transmit:** single frames and periodic lists (confirmed).
- **Project file:** readable, versioned JSON holding the connection, databases, layout, filters and transmit lists.
- **Done when:** one hour at about 4,300 frames/s on the test bench and a synthetic 21,000 frames/s run show no loss in our software, bounded memory and a responsive window.

## Phase 2: Measurement and analysis (CANalyzer and ETAS MDA level)
- MDF4 becomes the default recording format; BLF read and write; logging triggers with pre- and post-trigger time, replay.
- Dockable workspaces, calculated signals, scatter plot, histograms, statistics report, comparison of recordings.

## Phase 3: Stimulation and automation (CANalyzer Pro level)
- Interactive generator with signal-level editing and waveforms, auto reply, user-built panels, C# scripting in place of CAPL.

## Phase 4: Diagnostics
- ISO-TP, then OBD-2 reading, then clearing trouble codes with confirmation, then UDS and manufacturer-specific control if feasible.

## Phase 5: Measurement and calibration (INCA level, confirmed)
- **5a, measuring only:** A2L import, CCP and XCP connection, ECU-side timestamps where the ECU provides them.
- **5b, calibration:** parameter, curve and map editing, data set comparison, write protection until explicitly unlocked.
- Needs an ECU that supports XCP or CCP; one of the bench boards gets a small XCP slave as the test target.

## Formats and libraries
- **Databases:** DBC from the MVP, several files at once, read-only. Our own open definitions for standard OBD-2 values in Phase 4. A2L in Phase 5.
- **Recordings:** ASC in the MVP because it is plain text, streams safely and opens in Vector tools. MDF4, the ASAM standard, from Phase 2 because it is smaller and also opens in ETAS tools. BLF for exchange with Vector users, CSV for Excel and MATLAB.
- **While recording:** frames also go to a temporary binary file, so scrolling back does not fill memory and a crash does not lose the session.
- DBC, A2L, MDF4, XCP and CCP have usable published specifications or established open parsers. ASC and BLF are Vector formats supported through community work.
- MIT-licensed candidates: Avalonia, Dock, ScottPlot, DbcParser, mdflib (its .NET part is Windows-only, so we may write our own MDF4 writer). Avoid the GPLv3 `vector_blf` code.

Estimated ASC size on the test bench is about 0.6 GB per hour.

## Limits no phase removes
- One channel, no CAN FD, no hardware timestamps, and losses inside the adapter. Error frames and bus status depend on Phase 0. CDD, ODX, ARXML, LIN, FlexRay and Ethernet are out of scope.

## Decided
- Theme is selectable by design, light first. Periodic transmit is in the MVP. Phase 5 stays in the plan.

Concept mockups of each phase exist outside the repository; they are illustrations, not specifications.

Sources: [CANoe manual 4.1, old but it shares CANalyzer's windows](https://data.kemt.fei.tuke.sk/Automobilova_elektronika/_materialy/CANoe_Manual_EN.pdf), [CAN analysis deck](https://indico.esa.int/event/162/contributions/1184/attachments/1162/1375/Analysis_and_Test_of_CAN_Applications.pdf), [ETAS MDA V8 manual](https://www.manualslib.com/manual/2614823/Etas-Mda-V8-6.html), [INCA standards at ASAM](https://www.asam.net/members/product-directory/detail/etas-inca), [python-can on BLF](https://python-can.readthedocs.io/en/3.3.3/_modules/can/io/blf.html), [mdflib](https://github.com/ihedvall/mdflib)
