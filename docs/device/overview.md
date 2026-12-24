# Device overview

Facts about the Waveshare USB-CAN-A that shape this project. The source is the product wiki unless noted; see the [reference index](../references/README.md).

## Hardware

- USB to serial to CAN converter with an STM32 microcontroller
- USB ID `1a86:7523` (CH340/CH341 family), appearing as a COM port on Windows and `/dev/ttyUSB*` on Linux
- CAN 2.0A and 2.0B, 5 kbps to 1 Mbps; no CAN FD
- 120 ohm termination switch
- PWR, TXD, and RXD indicators
- 3-pin terminal: CAN_H, CAN_L, GND
- Reset button: hold while plugging in, then release, to restore factory settings including 2,000,000 baud
- At power-on, TXD and RXD flash together to show the stored serial rate: 1 = 2000000, 2 = 1228800, 3 = 115200, 4 = 38400, 5 = 19200, 6 = 9600

## Constraints on the software

- **Not a SocketCAN device.** It is a serial port and needs its own protocol layer.
- **No hardware timestamps.** Neither data encoding has a timestamp field, so timestamps are host-side and include USB and operating system latency.
- **Small buffer.** The adapter buffers up to 20 messages, and the vendor attributes packet loss to sending too fast. The interface must not imply lossless capture.
- **Variable-length encoding is the better fit for busy buses.** At 2,000,000 baud 8N1 the link carries 200,000 bytes/s. A 1 Mbps bus full of standard zero-length frames is about 21,000 frames/s (47 bits each, no stuffing): about 106,000 bytes/s variable-length, but about 425,000 bytes/s fixed. This is calculated, not measured.

## Vendor tool

Reference version: USBCAN V2.12 (English), a Qt 6 application for Windows. Function list taken from the wiki and the interface text in the executable.

| Area | Functions |
|------|-----------|
| Connection | Port and baud rate selection, port search, open and close |
| CAN setup | Bit rate presets, manual bit timing, mode, frame type, filter and mask, single-shot transmission, encoding |
| Transmit | Manual list, timed list with per-row interval, sequence, cycle |
| Auto reply | Match a received ID and send a predefined reply |
| Receive | Live table with time, direction, format, type, ID, length, data; receive only; overlay by ID; pause; clear |
| Export | Text or Excel, automatic save |
| Adapter | Bus status and error counters, stored baud rate, receive ID list of up to 50 entries |

It stores settings in comma-separated text files next to the executable:

| File | Fields | Example |
|------|--------|---------|
| `manual.txt` | ID, data, button label | `0x00000000,00 11 22 33 44 55 66 77,Send` |
| `auto.txt` | ID, data, interval in ms, enabled, button label | `0x00000100,00 11 22 33 44 55 66 77,100,1,Send` |
| `cfg.txt` | Serial and CAN settings | `2000000,Normal,Standard Frame,500K,...` |

The field meanings for `auto.txt` are inferred from the tool's column names.

The sample `cfg.txt` pairs BS1 = 6, BS2 = 5, prescaler 6 with 500 kbps, which implies a 36 MHz CAN clock: `36 MHz / (6 * (1 + 6 + 5))`. This is an inference.
