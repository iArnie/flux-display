# flux-display

Lightweight open-source replacement for Antec iUnity's service, driving the Antec
Flux Pro case display (USB HID VID `0x2022` / PID `0x0522`) on Windows.

Why: iUnityService.exe burns ~22% of a CPU core continuously (95% of it kernel time)
and ships a 204 MB Electron companion app. flux-display does the same job, plus
more metrics, as a single tray app with a tiny footprint.

Protocol documented in [`PROTOCOL.md`](PROTOCOL.md) and verified on hardware.

## Features

- Shows any two metrics the panel can hold, not just CPU/GPU temp
  (the glass is a two-field `XX.X` segment display, range 0.0–99.9; any number works)
- Configurable per-field metric, scale, and blanking (`flux-display.json`)
- Independent sensor poll interval (display refresh stays 1 Hz to feed the panel watchdog)
- Blanks the panel and tray readings after three poll intervals without a successful
  sample. Readings return automatically on the next successful poll.
- Holds the HID handle open (iUnity re-enumerates the device *every second*, seriously)
- Correct clamping at 99.9
- Optional fan RPM via the motherboard/SuperIO group, off by default because EC/SMBus
  polling is the expensive kind; you opt in knowingly

## Metrics

Defaults are `cpu_temp` (field 1) and `gpu_temp` (field 2).

| id | source | default scale | shows as |
|---|---|---|---|
| `cpu_temp` | CPU package temp | 1 | °C |
| `gpu_temp` | GPU core (edge) temp | 1 | °C (resolution varies by GPU) |
| `gpu_hotspot` | GPU hot spot temp | 1 | °C (when exposed by the GPU) |
| `cpu_load` | CPU total load | 1 | % |
| `gpu_load` | GPU core load | 1 | % |
| `cpu_clock` | CPU core clock | 0.001 | GHz |
| `gpu_clock` | GPU core clock | 0.001 | GHz |
| `gpu_power` | GPU package power | 0.1 | ×10 W |
| `ram_load` | memory load | 1 | % (needs `EnableMemorySensors`) |
| `fan_rpm` | first motherboard fan, including 0 RPM | 0.01 | ×100 RPM (needs `EnableMotherboardSensors`) |

## Run

Requires Windows x64 and administrator privileges. Install [PawnIO](https://pawnio.eu/)
for kernel-backed sensors, even if you previously installed iUnity. If PawnIO is
missing, the tray app warns at startup and logs the problem. Other sensors can
still work. Restart flux-display after installing the driver.

### Upgrading from v1.0.0

Version 1.0.0 used LibreHardwareMonitor 0.9.4 and WinRing0. Microsoft
[documents a security risk with WinRing0](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0).
Exit the old tray app before replacing it and keep Defender enabled. If Windows
still reports the old driver, check its location and which software owns it
before removing any leftover service or file. The new build uses
LibreHardwareMonitor 0.9.6 with PawnIO.

After restarting, use **Dump sensors** in the tray menu to check the sensor
names and readings for your hardware.

```cmd
sc.exe stop "Antec iUnity Service"     :: or uninstall iUnity entirely
flux-display.exe
```

Tray icon: status, settings, pause/resume, restart, open config, view log, exit.

## Build

Standard self-contained single-executable publish:

```cmd
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Smaller compressed single-file publish (used for releases):

```cmd
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\win-x64
```

WinForms is not trim-safe. Do **not** force `PublishTrimmed=true`; hardware testing showed
that it strips framework types needed by the tray message loop. Compression gets most of
the distribution-size win without turning the executable into a time-delayed corpse.

## Config (`flux-display.json`, created on first run)

Edit from the tray (Settings) or by hand. If the file cannot be parsed or
validated, flux-display logs the reason, leaves the file in place and runs on
defaults. Correct the file before restarting. Explicitly saving in Settings
replaces the existing file.

Use a nonnegative GPU index, a poll interval from 0.5 to 60 seconds and finite
numbers for any scale overrides. The default configuration looks like this.

```json
{
  "Field1": { "Metric": "cpu_temp", "Enabled": true },
  "Field2": { "Metric": "gpu_temp", "Enabled": true },
  "PollIntervalSeconds": 2.0,
  "GpuIndex": 0,
  "EnableMotherboardSensors": false,
  "EnableMemorySensors": false
}
```

Per-field `"Scale"` overrides the metric default.

GPU temperatures require a matching `GPU Core` or `GPU Hot Spot` sensor.
An unavailable temperature stays blank. Use **Dump sensors** to check the names
exposed by your hardware. To pin a particular adapter, set `"GpuMatch": "RTX"`
(or another unique name fragment). It overrides `GpuIndex`. If the requested
adapter or index is absent, GPU fields stay blank until it is available.

## Autostart

Easiest: tray > settings > tick **Start at logon** (creates the elevated Scheduled Task
for you; untick to remove it - both ask for confirmation).

Manual equivalent (elevated prompt):

```cmd
schtasks /create /tn "flux-display" /tr "\"C:\path\to\flux-display.exe\"" /sc onlogon /rl highest
```

## License

flux-display is licensed under the [MIT License](LICENSE). Bundled dependencies retain
their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
