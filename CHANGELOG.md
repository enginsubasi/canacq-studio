# Changelog

## 0.2.0

First packaged version. Diagnostics and calibration have been tested only against simulations, not yet with a real vehicle or ECU.

### Diagnostics

- Finds the control units of Volkswagen Group vehicles, reads their identification and trouble codes, and clears the codes of one unit after a confirmation
- Freeze frames, software identification with checksums, and the ECU's own test results including misfires per cylinder
- About 40 more live values, read six at a time, with a chart and CSV export
- Codes are cleared only while the vehicle stands still with the engine off
- An ECU that does not answer is reported instead of looking free of codes
- Requests that only read are repeated when the adapter missed part of the answer

### Calibration

- Unlocks ECUs with seed and key through the manufacturer's key library
- Compares the software in the ECU with the A2L file and keeps writing locked if they differ
- Changes between calibration pages, resets the working page, and stores parameters permanently
- Offers the measurement events of the ECU, measures ECUs without measurement lists by asking, and exports measured values as CSV
- Repeats commands whose answer was lost

### Measurement

- An own serial layer on Windows reduces the processor time for receiving from about 25% to 3% of one core
- Plots and statistics are drawn with less work
- False "missing" frames at the start of a measurement are gone
- The report lists when the serial connection lost data

## 0.1.0

Trace, databases, graphics, statistics, transmission, recording in MDF 4, BLF, and ASC, triggers, replay, formulas, scripts, panels, OBD-2 basics, and XCP basics.
