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

## Recording and files

- **Record** writes to an ASC file while measuring and includes everything since the start.
- **File > Save measurement** saves a measurement afterwards.
- ASC files open in CANalyzer and many other tools, and can be opened here again.
- CSV exports use a decimal point and commas in every region.
- A project (`.canacq`) stores the connection, databases, signals, filter, and transmit list as readable text.

After a crash, the application offers to recover the interrupted measurement.

## Status bar

- **Bus load (estimated)** is calculated from the frames received. Errors on the bus are not visible to the adapter's protocol and are not included.
- **Lost in software** counts overruns of the serial driver.
- **Damaged** counts packets that arrived incomplete.
- **Lost in adapter** is always "not reported", because the adapter does not tell.
