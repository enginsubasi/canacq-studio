# References

Source material used to design and verify CANAcq Studio. Drop files into the matching directory:

| Directory | What goes here |
|-----------|----------------|
| `hardware/` | Datasheets, schematics, user manuals |
| `protocol/` | Serial frame format, command set, CAN specifications, captured traffic |
| `vendor-software/` | Vendor tools, sample code, drivers |
| `images/` | Device photos, screenshots, interface inspiration |

## Git policy

Files in these directories stay local: Git ignores them because vendor material may not be redistributable. This index is tracked, so record every file below with its source.

To publish a file whose license allows it, add it with `git add -f <file>`.

## Index

| File | Description | Version / date | Source |
|------|-------------|----------------|--------|
| `hardware/USB-CAN-A - Waveshare Wiki.pdf` | Product wiki: features, tool guide, Linux use, FAQ | Wiki revision 110827 | [Waveshare wiki](https://www.waveshare.com/wiki/USB-CAN-A) |
| `protocol/USB (Serial port) to CAN protocol defines.pdf` | Data frame encodings; no configuration command | Undated | [PDF](https://files.waveshare.com/wiki/USB-CAN-A/Demo/USB%20(Serial%20port)%20to%20CAN%20protocol%20defines.pdf) |
| `protocol/waveshare-secondary-development-protocol.html` | Data frame encodings and the configuration command | Wiki revision 104582 | [Waveshare wiki](https://www.waveshare.com/wiki/Secondary_Development_Serial_Conversion_Definition_of_CAN_Protocol) |
| `vendor-software/USBCANV2.12_English/` | Vendor Windows tool with its Qt runtime | 2.12 | [ZIP](https://files.waveshare.com/wiki/USB-CAN-A/Tool/USBCANV2.12_English.zip) |
| `vendor-software/demos/USB-CAN-A-linux-c.zip` | Linux C demo, MIT License | 2022-10-25 | [ZIP](https://files.waveshare.com/wiki/USB-CAN-A/Demo/USB-CAN-A.zip) |
| `vendor-software/demos/USB-CAN-A-linux-python.zip` | Linux Python demo | 2025-07-26 | [ZIP](https://files.waveshare.com/wiki/USB-CAN-A/Demo/python/USB-CAN-A-py.zip) |

Reviewed but not kept: the [Windows SDK demo](https://files.waveshare.com/wiki/USB-CAN-A/Demo/USBCANDemo.zip) (111 MB, mostly build output). Its dialog source only sends and parses variable-length data frames.

Findings are summarized in [`docs/device/`](../device/).
