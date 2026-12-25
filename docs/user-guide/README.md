# User guide

## First measurement

1. Choose the port of the adapter. **Refresh** looks for ports again.
2. Choose the bit rate of your bus.
3. Keep the mode on **Silent**: the adapter listens and does not take part in the bus.
4. Press **Start** or F5.

If nothing arrives, check the bit rate, the wiring, and the termination. One silent adapter and a single other node is not enough: without a second node that acknowledges, the sender's frames end in errors.

| Mode | Receives | Drives the bus | Use |
|------|----------|----------------|-----|
| Silent | yes | no | Listening |
| Normal | yes | yes | Listening and transmitting |
| Loopback | only its own frames | yes | Testing the transmit path |
| Loopback + silent | only its own frames | no | Testing the adapter alone |

> A wrong bit rate in Normal mode can disturb a running network. Connect to an unknown bus in Silent mode first.

## Trace

- **Chronological** lists every frame. **Fixed position** keeps one line per message.
- Click the arrow or press Enter to show the signals of a frame. Double-click a signal to add it to Data and Graphics.
- **Follow** keeps the newest frame in view and ends when you scroll up. End resumes it.
- **Pause view** freezes the display. Capturing continues.

The filter and the search use the same syntax:

| Text | Selects |
|------|---------|
| `7A0` | One ID, hexadecimal |
| `100-2FF` | A range |
| `18DAF110x` | An extended ID |
| `Motor*` | Messages by name |
| `!210` | Everything except this |
| `tx` or `rx` | One direction |

Separate terms with commas. The filter changes only the display; all frames are kept.

## Graphics

- The wheel zooms, dragging moves, a double click shows everything, **Live** follows the newest data.
- Click to set cursor 1 and Shift+click to set cursor 2. Values and differences appear next to each signal.
- Long measurements are thinned out in the plot while keeping peaks. Recordings and exports always contain every frame.

## Transmit

1. Start in **Normal** mode.
2. Add messages by hand or from a database.
3. Turn on **Transmit**. Only now can anything be sent.
4. Use **Send once**, or tick **Active** to repeat with the given cycle.

**Sent** counts frames handed to the adapter. The adapter does not confirm that they reached the bus. The transmit switch turns off when a measurement stops and is never restored from a project.

The application leaves at least 0.6 ms between frames, because the adapter silently drops frames sent in groups. About 1,600 frames per second is the limit.

> While sending on a busy bus, the adapter misses some received frames, usually one or two around each sent frame and rarely for up to 0.7 s. Measure in Silent mode when every frame matters.

## Recording and files

- **Record** writes to a file while measuring and includes everything since the start.
- **File > Save measurement** saves a measurement afterwards.
- The file name decides the format: `.mf4` (ASAM MDF 4, default), `.asc` (Vector text), or `.blf` (Vector binary). All can be opened again.
- An MDF or BLF file is complete only after the recording ends. After a crash, recover the measurement instead.
- CSV exports use a decimal point and commas in every region.
- A project (`.canacq`) stores the connection, databases, signals, filter, and transmit list as readable text.

A measurement keeps all frames on disk until it is closed: 24 bytes each, about 230 MB per hour at 2,700 frames per second.

After a crash, the application offers to recover the interrupted measurement.

### Recording on trigger

**Measurement > Record on trigger** saves only the time around events. A trigger fires when a condition such as `MotorTorque > 200 && VehicleSpeed < 10` becomes true, when a frame arrives, or when a message stays away too long. Overlapping sections are joined.

### Replay

**Replay recording** in the Transmit pane sends a recording to the adapter with its original timing. The trace filter selects which frames are sent. Dense recordings fall behind, because the adapter accepts only about 1,600 frames per second.

## Missing frames and checksums

The adapter does not report frames it drops. Networks whose messages carry an alive counter reveal them anyway:

- After a database is added, a counter is found by its name, for example `AliveCounter`. The status bar then shows **Missing**.
- **Measurement > Counters and checksums** chooses the signals by hand and sets up the checksum. The choice is stored in the project.
- **File > Save report** writes one web page with losses, checksum errors, cycle times, and bus load. It works during and after a measurement and for opened recordings. For a live measurement it also lists when the serial connection lost data, so losses in the computer can be told from losses on the bus.

A counter shows that a frame did not arrive, not where it was lost. Losses of many messages at the same moment point to the adapter or this computer; losses of one message point to its sender. A message that stays away for more than ten cycles and half a second counts as interrupted, because its sender may have restarted.

Supported checksums: XOR, sum, and CRC-8 with the polynomials 1D, 2F, and 07. Calculations that include a data ID, such as the AUTOSAR E2E profiles, are not supported.

## Analyze

![Analyze tab](../images/analyze.png)

- **Overview** shows the bus load of the whole measurement and marks trigger events. Click to move the visible range.
- **Add formula** computes a value from signals, for example `MotorTorque * MotorSpeed * 2 * pi / 60000`. Write `Message.Signal` if a name is not unique.
- **Scatter plot** and **Histogram** use the signals of the Data pane and the cycle times of all messages. Point at a mark to read it.
- **Compare** opens a second recording next to the current data. Tinted rows differ by more than 10% in cycle time or exist only once.

## Stimulate

![Stimulate tab](../images/stimulate.png)

- **Signals** edits a message of the transmit list by signal. A waveform changes the value over time. **Counter** counts transmissions, as many networks expect in an alive counter.
- **Auto reply** answers a received frame after a delay. A reply must not match the frame it answers.
- **Panel** shows received signals and controls transmitted ones. Messages that are not active are sent on every change.
- **Script** runs C# against the measurement. See below.

Nothing here sends while Transmit is off.

### Scripts

A script is one class derived from `MeasurementScript`:

| Member | Purpose |
|--------|---------|
| `OnStart`, `OnStop` | Called once |
| `OnFrame(frame, message)` | Called for every received frame |
| `OnTimer(name)`, `SetTimer(name, ms)` | Repeated work |
| `Signal(message, signal)` | Latest received value, NaN before the first |
| `SendMessage(message, (signal, value), ...)`, `Send(id, bytes)` | Sending |
| `CreateFrame(message, ...)` | Builds a frame, for example to add a checksum before sending |
| `Time`, `Log(text)` | Seconds since the start; output |

> A script has the same rights as you on this computer. Run only scripts you trust. Opening a project loads its script but never runs it.

## Diagnose

![Diagnose tab](../images/diagnose.png)

> Diagnostics sends requests on the vehicle's bus. Use it only with the vehicle parked. If the vehicle's bus is already terminated, switch off the adapter's 120 ohm resistor.

1. Start in Normal mode with the vehicle's bit rate, usually 500 kbit/s, and turn on Transmit.
2. **Connect** finds the ECUs, the VIN, and the supported values.
3. **Read live values** polls the chosen values, about 50 per second in total.
4. **Read codes** shows stored, pending, and permanent trouble codes.

**Clear codes** erases codes, freeze frames, and readiness results. It asks first and saves a report before anything is sent. This cannot be undone.

**Manufacturer values** reads a UDS data identifier. Writing, actuator tests, and security access are not offered.

The port "Simulation, OBD-2 vehicle" lets you try all this without a car.

## Calibrate

![Calibrate tab](../images/calibrate.png)

> Changed parameters act on the running ECU at once. They can move actuators and damage hardware. Use an A2L file that belongs to exactly the software version in the ECU.

1. **Open A2L** loads the description of the ECU. It must contain the XCP on CAN identifiers.
2. Start in Normal mode, turn on Transmit, and press **Connect**.
3. Choose a parameter to read it. The underline marks values that differ from those found when the parameter was first read.
4. **Measure** lets the ECU send the chosen values by itself. If the ECU provides times, they are used instead of arrival times.

Writing stays locked until you press **Allow writing** and confirm. Then:

- Select cells with the mouse or Shift+arrows, type a number, and press Enter. `+5`, `*1.1`, and `/2` change the selected values. Use `*-1` or a plain number for negative steps.
- **Interpolate** fills the selection between its corners. **Undo** and **Restore** go back.
- Every write is limited to the range in the A2L file and read back to check it.

**Save data set** stores all parameters. **Load data set** shows how many differ and asks before writing.

Not supported: seed and key, flash programming, fixed measurement lists, CCP, and ECUs that address words.

The port "Simulation, ECU with XCP" works with `samples/demo_ecu.a2l`.

## Panes

**Detach** shows a pane in its own window, for example on a second screen. Closing that window brings it back.

## Status bar

- **Bus load (estimated)** is calculated from the frames received. Errors on the bus are not visible to the adapter's protocol and are not included.
- **Lost in software** counts overruns of the serial driver.
- **Damaged** counts packets that arrived incomplete.
- **Lost in adapter** is always "not reported", because the adapter does not tell.
