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
- A dedicated thread sends a report every 500 ms, independently of sensor polling
- Blanks the panel and tray readings after three poll intervals without a successful
  sample. Readings return automatically on the next successful poll.
- Holds the HID handle open (iUnity re-enumerates the device *every second*, seriously)
- Correct clamping at 99.9
- Optional fan RPM via the motherboard/SuperIO group, off by default because EC/SMBus
  polling is the expensive kind; you opt in knowingly

If the display blinks, open **View log** and look for `Display report delayed`.
The log shows the gap between completed reports and how long the last USB write took.
A gap of at least 1 second or a write taking at least 500 ms triggers a warning,
at most once every 30 seconds. A large gap with a short write indicates a delay
outside that write. Changing the sensor poll interval does not change the USB cadence.

## Metrics

Defaults are `cpu_temp` (field 1) and `gpu_temp` (field 2).

| id | source | default scale | shows as |
|---|---|---|---|
| `cpu_temp` | CPU package temp | 1 | °C |
| `gpu_temp` | GPU core (edge) temp | 1 | °C (resolution varies by GPU) |
| `gpu_hotspot` | GPU hot spot temp | 1 | °C (blank on GeForce RTX 50 cards, see below) |
| `cpu_load` | CPU total load | 1 | % |
| `gpu_load` | GPU core load | 1 | % |
| `cpu_clock` | CPU core clock | 0.001 | GHz |
| `gpu_clock` | GPU core clock | 0.001 | GHz |
| `gpu_power` | GPU package power | 0.1 | ×10 W |
| `ram_load` | physical RAM in use (`/ram`) | 1 | % (needs `EnableMemorySensors`) |
| `fan_rpm` | first motherboard fan, including 0 RPM | 0.01 | ×100 RPM (needs `EnableMotherboardSensors`) |

`gpu_hotspot` stays blank on GeForce RTX 50 cards. LibreHardwareMonitor 0.9.6 no longer
reports a hot spot for them. If you used it in v1.0.0, switch to `gpu_temp`.

## Run

Requires Windows x64 and administrator privileges. Install [PawnIO](https://pawnio.eu/)
for kernel-backed sensors, even if you previously installed iUnity. If flux-display
cannot detect PawnIO, it logs a warning before starting the sensors. You’ll see
the warning in the tray or in the startup error dialog. Other sensors may still
work. Restart flux-display after installing PawnIO.

Without PawnIO, some CPUs report 0 °C when the temperature is unavailable.
In that case the CPU field stays blank and the tray shows `--.-`. **Dump sensors**
keeps the raw reading for diagnosis. Zero values for other metrics, such as
CPU load or fan speed, still display normally.

Stop or uninstall the Antec iUnity service before launching flux-display.

```cmd
sc.exe stop "Antec iUnity Service"
flux-display.exe
```

The tray menu provides status, settings, pause/resume, restart, sensor dump,
configuration, log and exit options. Use **Dump sensors** to verify your readings.
For RAM usage, look for **Memory** under **Total Memory**. If the physical load
sensor is unavailable, the RAM field stays blank.

### Upgrading from v1.0.0

Version 1.0.0 used LibreHardwareMonitor 0.9.4 and WinRing0. Microsoft
[documents the WinRing0 security risk](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0).
Use **Exit** on the old tray icon before replacing the executable. This lets the
old version clean up its driver. Keep Defender enabled. The new build uses
LibreHardwareMonitor 0.9.6 with PawnIO and leaves existing drivers alone.

Check for a leftover driver **on every upgrade from v1.0.0**, even after a
clean exit. Before starting the new version, run these read-only checks in an
**Administrator Command Prompt**. The examples assume the original executable
name, `flux-display.exe`, and its driver file, `flux-display.sys`.

**Renamed executable?** Use the name you ran v1.0.0 under. The old library
normally prefixed the filename stem with `R0`, removed spaces and replaced
dots with underscores for the service name. The driver filename usually kept
the original stem. For example, `My Flux.1.exe` would normally use
`R0MyFlux_1` and `My Flux.1.sys`. Substitute your verified names in the
commands below. If you used multiple names, check each one separately.

```cmd
sc.exe qc R0flux-display
sc.exe query R0flux-display
```

- Error 1060 means that particular service is absent. Skip its service cleanup.
- If the service exists, check that `BINARY_PATH_NAME` points to
  the expected `.sys` file in your old flux-display installation folder. Stop here if
  the path differs, another tool uses the driver or you cannot verify ownership.
- For a verified, running service, run `sc.exe stop R0flux-display`. Check
  `sc.exe query R0flux-display` again and wait for `STOPPED` before continuing.
  If the driver cannot stop, leave it in place and investigate.

Only for the verified, stopped service, run
`sc.exe delete R0flux-display`. Windows may [defer service deletion](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/sc-delete)
until open handles close. Restart Windows if needed and confirm that
`sc.exe query R0flux-display` returns 1060. Once the service is gone, remove
only the leftover driver file you can verify belongs to that old install.
Leave PawnIO and other applications’ drivers in place.

If v1.0.0 started at logon, set that up again as described under [Autostart](#autostart).
The old task may point to an unsafe folder, and Windows stops it after three days.

## Build

Standard self-contained single-executable publish:

```cmd
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

Smaller compressed single-file publish (used for releases):

```cmd
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist\win-x64
```

The build leaves out native WPF and Unix libraries that the app never uses, so the
executable has nothing to unpack. If a new dependency adds a native library, ship it beside
the executable. Do not bundle it with `IncludeNativeLibrariesForSelfExtract`: that unpacks it
to a folder that programs without administrator rights can change.

WinForms is not trim-safe. Do **not** force `PublishTrimmed=true`; hardware testing showed
that it strips framework types needed by the tray message loop. Compression gets most of
the distribution-size win without turning the executable into a time-delayed corpse.

## Regression tests

From the repository root, run the suite with the .NET 8 SDK on Windows or Linux.

```sh
dotnet test tests/FluxDisplay.Tests.csproj -c Release
```

The tests compile the app's source against simulated sensors, a USB display and a tray.
They use temporary files and need no administrator rights, drivers or hardware.
The reconnect and shutdown tests exercise real worker timeouts, so allow about 20 seconds
after restore. With LibreHardwareMonitor 0.9.6, the suite also checks physical RAM selection
and PawnIO startup warnings. Verify real sensor readings and panel reconnects on Windows.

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

Windows starts flux-display as administrator at logon without asking. If other programs could
replace its files, they would get administrator rights too. Install it in a folder that only
administrators can change. In an **Administrator Command Prompt**, from the download folder:

```cmd
mkdir "C:\Program Files\flux-display"
copy flux-display.exe "C:\Program Files\flux-display"
```

Copy the file rather than moving it, because a moved file can keep its old owner and
permissions. To keep your settings, copy `flux-display.json` as well. Start the app from the new
folder, open Settings from the tray, tick **Start at logon** and save. Untick it to remove the
task. Both ask for confirmation.

Settings refuses to turn this on from an unsafe folder. If an existing task points to one or was
created by v1.0.0, flux-display warns you when it starts. Untick the box and save, then tick it
again from the new folder.

The task has no time limit, keeps running on battery or UPS power and uses normal priority.
A task created with `schtasks /sc onlogon` stops after 72 hours, so use Settings instead.

## License

flux-display is licensed under the [MIT License](LICENSE). Bundled dependencies retain
their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
