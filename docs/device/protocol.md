# Serial protocol

How a host talks to the Waveshare USB-CAN-A. Compiled from vendor material; only the items under [Hardware tests](#hardware-tests) have been verified on a real adapter.

Sources, listed in the [reference index](../references/README.md):

- **[PDF]** USB (Serial port) to CAN protocol defines
- **[WEB]** Secondary Development Serial Conversion Definition of CAN Protocol
- **[WIKI]** USB-CAN-A product wiki
- **[C]** Linux C demo, `canusb.c`
- **[PY]** Linux Python demo, `send.py` and `receive.py`

## Transport

USB serial port, 8 data bits, no parity, 1 stop bit, 2,000,000 baud by default [PDF]. The adapter can store another rate: 1228800, 115200, 38400, 19200, or 9600 [WIKI].

Two mutually exclusive data encodings exist. The configuration command selects which one is active [WEB].

## Variable-length data frame

Used in both directions [PDF, section 1].

| Offset | Size | Field | Value |
|--------|------|-------|-------|
| 0 | 1 | Header | `0xAA` |
| 1 | 1 | Type | bits 7-6: `11`; bit 5: 0 standard, 1 extended; bit 4: 0 data, 1 remote; bits 3-0: data length, 0-8 |
| 2 | 2 or 4 | CAN ID | little-endian; 2 bytes standard, 4 bytes extended |
| 4 or 6 | 0-8 | Data | |
| last | 1 | End | `0x55` |

Total size is `5 + length` for standard and `7 + length` for extended frames. There is no checksum. `0xAA` and `0x55` may appear inside the ID or data, so parse by length, not by searching for the end byte.

| Frame | Bytes |
|-------|-------|
| Standard `0x123`, 8 bytes | `AA C8 23 01 11 22 33 44 55 66 77 88 55` |
| Standard `0x103`, 2 bytes | `AA C2 03 01 11 22 55` |
| Extended `0x1234567`, 8 bytes | `AA E8 67 45 23 01 11 22 33 44 55 66 77 88 55` |
| Extended `0x1033021`, 2 bytes | `AA E2 21 30 03 01 11 22 55` |

## Fixed 20-byte data frame

Used in both directions [PDF, section 2].

| Offset | Field | Value |
|--------|-------|-------|
| 0-1 | Header | `0xAA 0x55` |
| 2 | Type | `0x01` data |
| 3 | Frame type | `0x01` standard, `0x02` extended |
| 4 | Frame format | `0x01` data, `0x02` remote |
| 5-8 | CAN ID | little-endian |
| 9 | Data length | 0-8 |
| 10-17 | Data | |
| 18 | Reserved | `0x00` |
| 19 | Checksum | low 8 bits of the sum of bytes 2-18 |

| Frame | Bytes |
|-------|-------|
| Standard `0x123`, 8 bytes | `AA 55 01 01 01 23 01 00 00 08 11 22 33 44 55 66 77 88 00 93` |
| Extended `0x12345678`, 8 bytes | `AA 55 01 02 01 78 56 34 12 08 01 02 03 04 05 06 07 08 00 44` |

## Configuration command

Host to adapter, always 20 bytes [WEB, "CAN Configuration Commands"]. This is missing from the PDF.

| Offset | Field | Value |
|--------|-------|-------|
| 0-1 | Header | `0xAA 0x55` |
| 2 | Encoding | `0x02` fixed 20-byte, `0x12` variable-length |
| 3 | CAN bit rate | see below |
| 4 | Frame type | `0x01` standard, `0x02` extended |
| 5-8 | Filter ID | little-endian by analogy with data frames |
| 9-12 | Mask ID ("Block ID" in the source) | little-endian by analogy with data frames |
| 13 | CAN mode | `0x00` normal, `0x01` loopback, `0x02` silent, `0x03` loopback + silent. **[WEB] swaps `0x01` and `0x02`**; see [Hardware tests](#hardware-tests) |
| 14 | Retransmission | `0x00` automatic, `0x01` disabled |
| 15-18 | Reserved | `0x00` |
| 19 | Checksum | low 8 bits of the sum of bytes 2-18 |

| Code | Bit rate | Code | Bit rate | Code | Bit rate |
|------|----------|------|----------|------|----------|
| `0x01` | 1 Mbps | `0x05` | 250 kbps | `0x09` | 50 kbps |
| `0x02` | 800 kbps | `0x06` | 200 kbps | `0x0A` | 20 kbps |
| `0x03` | 500 kbps | `0x07` | 125 kbps | `0x0B` | 10 kbps |
| `0x04` | 400 kbps | `0x08` | 100 kbps | `0x0C` | 5 kbps |

Example constructed from this table: 500 kbps, extended, variable-length, normal mode, no filter:

`AA 55 12 03 02 00 00 00 00 00 00 00 00 00 00 00 00 00 00 17`

## Contradictions between sources

| Topic | Conflict | Position |
|-------|----------|----------|
| Mode codes `0x01` / `0x02` | [WEB] and [PY]: silent / loopback. [C]: loopback / silent. | Follow [C]: hardware shows `0x01` is loopback. Using the [WEB] value for silent would select loopback, which ignores the bus and can transmit on it. |
| ID byte order | [PDF] and [WEB] text says "high bytes at the front"; every example is little-endian. | Follow the examples. |
| Checksum range | Text says "from frame type", which is offset 3; the worked examples include offset 2. | Follow the examples: bytes 2-18. |
| Extended example `0xE2` | [PDF] text says bit 5 is 0; `0xE2` has bit 5 set. | Typo in the text. |
| Extended frame size | [C] treats every data frame as `5 + length`, which is wrong for extended frames. | Follow [PDF]. |

## Hardware tests

### 2026-12-24: CAN mode codes

One adapter on Windows (CH340), 2,000,000 baud, no bus traffic seen while listening. Configuration: 500 kbps, standard, variable-length, retransmission disabled. In each mode, three frames with unique payloads were sent and the serial port was checked for the same frame coming back. Three rounds.

| Mode byte | Frames echoed | Conclusion |
|-----------|---------------|------------|
| `0x00` | 0 of 9 | No loopback |
| `0x01` | 9 of 9 | **Loopback** |
| `0x02` | 0 of 9 | Not loopback; silent by elimination |
| `0x03` | 9 of 9 | Loopback, consistent with loopback + silent |

Also observed:

- The adapter sent no reply to any configuration command.
- Sending in modes `0x00` and `0x02` produced no error or failure message, so the host cannot tell that a frame did not reach the bus.
- Variable-length encoding and the configuration command work as documented.

Not tested: that `0x02` never drives the bus, not even to acknowledge. This needs a second CAN node, and should be done before silent mode is described to users as safe.

### 2026-12-25: frame types, remote frames, filters, transmit rate

All in mode `0x03`, so nothing reached a bus. Results on a live network may differ.

| Question | Result |
|----------|--------|
| Frame type `0x01` (standard) | Standard **and** extended frames came back |
| Frame type `0x02` (extended) | Only extended frames came back |
| Remote frame with length 4 | Must carry 4 data bytes. Without them the adapter also swallowed the next frame. Data bytes in received remote frames are leftovers from earlier frames |
| Filter `0x123`, mask `0x7FF` | `0x123` passes |
| Filter `0x100`, mask `0x7FF` | `0x123` is blocked |
| Filter `0x120`, mask `0x7F0` | `0x123` passes, so mask bits set to 1 must match |
| Fixed 20-byte encoding | Output is as documented; the adapter accepted input in both encodings |

Frames sent one at a time, evenly spaced, with 8 data bytes:

| Bit rate | Rates tried | Lost |
|----------|-------------|------|
| 250 kbps | 1,000/s | 0 |
| 500 kbps | 900 to 1,700/s | 0 |
| 1 Mbps | 1,500 and 2,000/s | 0 |

The same frames written in groups were lost heavily: at 500 kbps, groups of 4 averaging 2,000/s lost half, and larger groups up to 92%. Nothing reported the loss. **Send frames singly and evenly spaced.** These tests say nothing about the receive limit on a live bus.

**The adapter needs time after a configuration command.** Frames sent within about 60 ms were lost, and in 8 of 24 such runs the adapter then transmitted nothing at all until the next configuration. It gave no sign of this. With 100 ms or more, all frames of every run came back (8 of 8 runs). Leave a clear margin; the application waits 250 ms. The retransmission setting made no difference.

### 2026-12-25: live network

A test bench with five nodes, 500 kbit/s, 2,686 frames/s, about 64% load. Every message carries an alive counter and a checksum. The computer was in ordinary use.

| Situation | Result |
|-----------|--------|
| Silent, 9 min 49 s | 4 of 1,581,765 frames missing, all within 0.1 s. The serial driver reported 3 overruns and one packet was damaged, so the loss was probably between adapter and computer |
| Silent, 15 min, without the window | 0 of 2,424,984 frames missing, no overrun |
| Silent, further runs of 50, 25, and 6 s | nothing missing after the start |
| Normal, 25 s without sending | nothing missing |
| Normal, sending one 29-bit frame at a time | **received frames go missing around the sent ones** |

**Sending makes the adapter miss received frames.** At 5 frames/s, 36 of 51 sent frames were followed by missing frames within 25 ms, against none in an equal window 50 ms later. At 1 frame/s it was 4 of 11. Usually one or two frames are missing, but one run had a pause of 0.7 s and another of 68 ms. With and without automatic retransmission, losses occurred. Reception returned by itself each time.

The bus itself kept running as far as can be told: nodes that detect a silence of 100 ms reported no fault after the 0.7 s pause, and traffic resumed at its usual rate without a backlog. Whether the sent frames reached the bus was not verified with another node. Rates above 20 frames/s were not tried on the live network. The cause inside the adapter is unknown.

Consequence: use Silent mode when every received frame matters.

**After a configuration command the adapter pauses.** It first delivers frames received with the previous configuration, then nothing for about 50 ms. The application discards everything until the 250 ms settling time is over, because the pause looks like a loss.

Stray bytes: during 3,000 looped-back frames the adapter inserted 33 extra `0x00` bytes **between** packets. No packet was damaged. A parser must skip them and must not count them as lost frames.

## Undocumented

The vendor tool offers these functions, but no source at hand gives their commands:

- CAN bus status and error counters
- Adapter receive ID list: upload only, do not upload, upload all
- Changing the stored serial baud rate
- Manual bit timing: prescaler, BS1, BS2, SJW

Also unknown:

- Whether the adapter reports bus errors or buffer overflow
- Which settings persist after power loss

Capturing serial traffic between the vendor tool and a real adapter should answer most of these.
