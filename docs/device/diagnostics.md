# Diagnostics on real vehicles

What the application relies on when it talks to a vehicle, and where that knowledge comes from. Nothing here has been confirmed on a real vehicle by this project yet.

## Adapter

The adapter misses received frames around the moment it sends, see [protocol.md](protocol.md#2026-12-25-live-network). Diagnostics is a dialogue, so an answer can lose a frame. Therefore:

- Requests that only read are sent up to three times if the answer is incomplete or missing. The second and third time the ECU is asked to pause 5 or 10 ms between frames.
- Requests with an effect, such as clearing, are never repeated, except when the ECU answered that it is busy and did nothing.
- ECUs that answered once but then stay silent are named, so that a lost answer does not look like "no codes".

Behind a gateway, the diagnostic connector usually carries little other traffic, which makes such losses rarer than on the test bench.

## Addresses

| Range | Request | Answer | Used for |
|-------|---------|--------|----------|
| Standard, 11-bit | `7DF` to all, `7E0` to `7E7` to one | request + `8` | Emission-related ECUs of all makes |
| Standard, 29-bit | `18DB33F1` to all, `18DAxxF1` to one | `18DAF1xx` | Same, other makes |
| Volkswagen Group, 11-bit | `700` to `774` | request + `6A` | All other control units |

The Volkswagen Group rule and the identifiers of single units agree in two independent sources: a [list of UDS identifiers](https://github.com/ConnorHowell/vag-uds-ids) and the scanner [dtcsweep](https://github.com/NinjaStyle82/dtcsweep), which was tested on one car of 2026. Unit names in the application are the usual workshop convention. The name a unit reports itself (`F197`) is more reliable.

Not searched: the 29-bit identifiers `17FC00xx` and `17FE00xx`, which newer Volkswagen Group vehicles use in addition.

## Services

| Service | Purpose | Effect on the vehicle |
|---------|---------|-----------------------|
| `01`, `02`, `03`, `06`, `07`, `09`, `0A` | OBD-2 reading | none |
| `04` | Clear emission-related codes in all ECUs | erases codes, freeze frames, readiness |
| `3E 00` | Search for units | none |
| `22` | Identification: `F197`, `F187`, `F189`, `F191`, `F18C`, `F19E`, `F190` | none |
| `19 01`, `19 02`, `19 04`, `19 06` | Codes and their environment data | none |
| `14 FFFFFF` | Clear the codes of one unit | erases codes |
| `10 03`, then `10 01` | Extended session, only if a unit refuses to clear without it, never for the airbag unit | temporary |

Coding, adaptation, actuator tests, security access, and programming are not implemented.

## Trouble codes over UDS

Service `19` returns three bytes and a status. Under SAE J2012-DA the first two bytes are a code such as P0301 and the third is the kind of failure. Volkswagen Group units instead use their own numbers, which scan tools show in decimal: `05A250` is 369232. The application does not turn them into P, C, B, or U codes, because the result would be a wrong code. It shows the decimal number and the bytes. For the engine and the transmission, OBD-2 service `03` still gives the standard codes.

Status bits that only say "not tested yet" are not reported as faults.

## Connecting

- Check the pins of the cable with a multimeter: 6 is CAN high, 14 is CAN low, 5 is signal ground. Published pin charts of cables have been wrong.
- Leave pin 16 unconnected and insulated. It carries the battery voltage permanently and can destroy the adapter.
- Switch off the adapter's 120 ohm termination. The vehicle's bus is already terminated.
- A notebook running on its battery avoids currents between the vehicle and the mains.
