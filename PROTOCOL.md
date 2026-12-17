# Antec Flux Pro case display protocol

Source: device fingerprinting plus two interactive hardware probe runs (2026-08-02),
consistent with public community research on this device family.

## Device

- USB HID vendor-defined device: VID `0x2022`, PID `0x0522`
- Windows exposes it as a USB input device / HID-compliant vendor-defined device.
- The official service opens, writes, and closes the device every second. flux-display
  keeps the handle open instead.

## Report

The display accepts a 13-byte HID report: one report-ID byte followed by a 12-byte payload.

```text
[0]     0x00          HID report ID
[1]     0x55          sync
[2]     0xAA          sync
[3]     0x01          fixed; other values reject the packet
[4]     0x01          fixed; other values reject the packet
[5]     0x06          reserved; firmware ignores this byte
[6..8]  field 1: tens, ones, tenths (raw digits 0x00-0x09)
[9..11] field 2: tens, ones, tenths
[12]    checksum = sum(bytes[1..11]) mod 256
```

- Put `0xEE` in all three digits of a field to blank that field.
- The panel blanks after roughly 1–2 seconds without a report. Flux Display targets
  one report every 500 ms to leave room for scheduling and USB delays.
- The glass is a fixed two-field `XX.X` segmented display. It supports digits 0-9 only.
- Values must be scaled into `0.0-99.9`; flux-display clamps values above 99.9.

## Hardware-probe findings

Two interactive probe runs on 2026-08-02 established:

- Bytes 3 and 4 are strictly validated as `0x01, 0x01`.
- Byte 5 has no observable effect for values `0x00-0x0F`.
- Blanking works independently per field.
- Glyph values `0x0A-0x0F` render as `9`; there are no hidden letters or symbols.
- No brightness, alternate page, text, or graphics commands exist in the official service.

flux-display clamps values numerically to `99.9` before encoding, avoiding
overflow artifacts at the top of the display range.