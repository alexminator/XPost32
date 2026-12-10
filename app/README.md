# XPost32 Monitor (desktop app)

Avalonia/.NET desktop monitor for XPost32 / PicoDurangoPOST. It replaces
XboxPostcodeMonitor while fixing the two things that break the connection on ESP32
boards.

## Why a new app

The original app (`PostCodeSerialMonitor`) opens the serial port with
`DtrEnable = true; RtsEnable = true;`. On ESP32 boards those lines drive EN/IO0, so
every Connect reboots the board; the app then reads the ROM boot log without waiting
and reports "Failed to enter REPL". This app:

- opens the port with **DTR and RTS deasserted**, so connecting never resets the board;
- waits for the `">> "` prompt (which has no trailing newline) with a timeout and
  retries, instead of reading whatever happens to be buffered;
- disconnects without pulsing the control lines, so the board keeps running.

## Window layout

The window is split by **owner**, so the ESP32 side and the Xbox side never mix:

- **Port bar** - port picker, *Refresh*, *Connect*. Nothing else: the console model and the
  settings used to sit here and made one row mean three things. *Refresh* is a labelled
  button (a bare glyph read as decoration) and exists only as a manual retry, because the
  list now refreshes itself.
- **ESP32 board card** (left) - live status and, once a handshake answers, model/revision,
  firmware and build date, and OLED state. Its first line is one badge with the port and its
  USB description ("COM5 · Silicon Labs CP210x USB to UART Bridge"), because the port picker
  above is a COM number only; *Modelo*, *Firmware* and *Pantalla* are badges too and their
  values stay plain text.
  The phase chip shows what the firmware is doing right now (`boot`, `repl`, `monitor`,
  `command`), fed by `@state` and by every `@pong`. Firmware v2 also sends a detail
  (`guide`, `anim`, `idle`, `wait`, `codes`) and the Xbox card uses it as its one-liner
  while the log is empty: it says whether the board is still animating, waiting for the
  console or already receiving, instead of a generic "no codes yet". Without a session the
  card shows an empty state instead of stale values. MAC, boot counter, reset reason and uptime are deliberately
  not shown: they are diagnostic facts nobody acts on, and they doubled the card height.
- **Xbox console card** (right) - the console model as five single-choice buttons (One
  Phat/S/X, Series S/X), plus a one-line summary of the last code. Beside them two tabs
  share one slot: *Consola* (default) shows the photo of the selected model to confirm it
  is the box on the bench, *Conexión* shows where the ESP32 clips into that same model
  (`Assets/connections/`; the One Phat and One S share the drawing because they expose the
  same pads). The tab is a view, not a selection: it survives a model change. The tabs are
  right-aligned in the card title row so the card keeps the height of the board card; the
  picture is clickable and opens a viewer with wheel zoom (1-6x), double click (1x/2.5x) and
  scroll bars, because the wiring drawings are unreadable at thumbnail size. Log actions
  (*Save log*, *Clear log*) live in the log header, because that is what they act on.
- **Log** below both cards, with its own actions, and a footer with the catalogue and app
  version only.
- **Help** (header) opens a scrollable guide with the wiring photos: FACET/AARDVARK pads per
  console revision, pin pairs for the C3/S3/ESP32, the optional OLED and what the panel shows.

The app also watches the port list every 2 s. When a port on an ESP32's own USB (VID
`303A`) **appears** while it is open, it is opened and asked `hello` without any user
action, and its identity fills the board card. Ports behind a generic USB-UART bridge
(CP210x, CH340/CH9102, FTDI) are listed and preselected, but never probed on their own:
those IDs are shared with unrelated hardware, so CTRL+C only leaves once you pick the port
and press *Connect*. Ports present at start-up are not probed either (that would open
whatever COM the machine already has); *Refresh* retries a board that failed the automatic
handshake.

## Feature parity with the original

The app now does what XboxPostcodeMonitor does (see `docs/ORIGINAL_APP.md` for the full
file-by-file analysis), with its own look and without its connection bugs:

- **Xbox model selector** (One Phat/S/X, Series S/X); the catalogue is filtered by it.
- **Online code catalogue**: downloads `meta.json` + `postcodes.csv` / `errormasks.csv` /
  `oserrors.csv` from `errors.xboxresearch.com` (base URL configurable), caches them and
  offers the new version on startup. Decoding follows the original's three passes (exact
  code, postcode bitmask, generic error mask) plus the `oserrors.csv` pass the original
  downloaded but never used.
- **Severity colours** (info/warning/error) and the three description layouts (same line,
  next line, bottom panel), optional timestamps.
- **Save log** with the original's three-section format (metadata, raw log, decoded log),
  clear log, and auto-scroll that stops when you scroll up and offers "scroll to end".
- **Settings dialog**: update checks (app/codes/firmware), catalogue URL, timestamps,
  description mode, theme (dark/light/system) and language (es/en/pt-BR, applied on
  restart).
- **Update notices**: GitHub `releases/latest` for this app and for PicoDurangoPOST, with
  a link to the releases page.
- **Hidden debug tools** (five clicks on the version): fill the log with test rows and
  decode a single code against all four flavors.
- **Device state**: with v2 firmware the identity comes in one `hello` block; a legacy
  board falls back to `version`, `config` and `post`, and that reply ends on its last line
  (`Print colors`), so nothing sleeps guessing where it stopped. The app deliberately does
  *not* send `colors`: that command toggles the setting, so the original app turned colours
  off whenever they were already on. The board's panel and log settings are not kept - no
  screen shows them.

Settings and the catalogue cache live in `%LOCALAPPDATA%\XPost32Monitor`
(`config.json`, `meta/`), not next to the exe: Program Files is read-only and the
single-file build runs from `%TEMP%`.

## Build and run

```bash
cd app
dotnet run                 # debug run
dotnet build -c Release    # binary in bin/Release/net10.0/
```

### Standalone .exe

`dotnet build -c Release` already leaves `bin/Release/net10.0/XPost32Monitor.exe`
(~160 kB apphost), but it needs the .NET runtime and `DOTNET_ROOT` set to start from
Explorer. For a file that runs on any Windows box with nothing installed, publish
self-contained single-file (~96 MB, first start extracts to `%TEMP%`):

```bash
cd app
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The result is `app/publish/XPost32Monitor.exe` plus the release-named copy
`app/publish/XPost32Monitor-<version>-win-x64.exe` (the `Publish` target renames it the same
way `release-app.yml` does), both gitignored. Pass `-p:Version=X.Y.Z` to override the
version the csproj hardcodes. The first restore pulls the
win-x64 runtime pack and took ~6 min on this machine; later publishes are seconds.

Requires the .NET SDK (built against 10.0.404, installed per-user in `~/.dotnet`).
`DOTNET_ROOT` is set at user level so the produced `.exe` also starts from Explorer.
Restart VS Code after installing the SDK so its terminals see the new `PATH`.

On this machine NuGet restore hangs on signature verification over a slow link, so builds
run with `DOTNET_NUGET_SIGNATURE_VERIFICATION=false` and `--no-restore` once restored:

```bash
export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
export DOTNET_NUGET_SIGNATURE_VERIFICATION=false
dotnet build -c Debug --no-restore
```

The package cache lives in `~/.nuget/packages`, outside the repo.

## Serial contract

The firmware's output is parsed as-is, ANSI colours included (they are stripped):

```
FW: v0.5.0+12.gc993025 20261128
I2C0 pins (Xbox bus):   SDA=21 SCL=22
CPU: 0x10ff (+1234.567 mS)
SP : 0x2
```

Flavor names are padded to three characters (`SP `, `OS `) and the timestamp is
optional (it follows the device's `ts` setting).

On connect the app sends CTRL+C, then `hello`. Firmware with protocol v2 answers with a
machine block and the app goes straight to `post`:

```
@proto 2
@dev xpost32
@fw v0.5.1+4.g2f85312.dev
@build 20261129
@chip ESP32-C3 r0.4 1core
@mac FC:1F:6D:F1:6E:20
@boot 7
@rst usb
@state repl
@uptime 12000
@display ssd1306 128x64 present=0 ackfail=0
@queue dropped=0
@cfg mirror=0 ts=1 colors=1 sda=8 scl=9
@end
```

A legacy board answers `Unknown command`, and the app falls back to `version`, `config`
and `post` without waiting for a timeout, so the same binary talks to both. With v2 the
app also sends `ping` every 3 s (three unanswered pings mean the board restarted or was
unplugged) and `bye` on Disconnect, which returns the panel to the logo. `@pong` carries
`<bootId> <uptimeMs> <phase> <detail> dropped=<total>`, so the board card's phase and
uptime stay current and a queue overflow mid-session reaches the summary without a
reconnect; the
firmware additionally prints `@state <phase>` in the `hello` block and on demand with
`state` (closed by `@end`).

### Port selection

The port list carries each port's USB VID:PID and instance path (read from the registry,
no extra dependency), and the picker keeps two kinds apart:

- **Native USB** (`VID 303A` - the C3's USB-Serial-JTAG and the S3's USB CDC). Those IDs
  belong to an ESP32 and nothing else, so these are the only ports the app opens on its own.
- **USB-UART bridges** (CP210x, CH340/CH9102, FTDI). The classic ESP32 dev boards use them,
  and so do printers, modems and Arduinos, so they count as ESP32-family for the preselect
  and the notices but are never probed: CTRL+C only leaves once you pick the port and press
  *Connect*. The picker shows the COM name (the USB description is its tooltip).

The board used last time is preselected by its instance path (stable across COM renumbering;
remembered in `config.json` as `LastDevicePath`) and a single ESP32-family candidate is
selected automatically; two boards are never guessed between, and a stray COM (COM1) is
never preselected. *Connect* without a selection names the boards it can see instead of
claiming that none is plugged in, and a selected port that is not part of the family is
warned about before the handshake. A board plugged in while the app is open is detected by
the 2 s watcher and connected automatically (see *Window layout*). Pressing *Disconnect*
suppresses the automatic reconnect for that board, because closing the port reboots the C3
and its COM disappears and returns; the notice names any other board still waiting ("to use
another one, pick its port and press Connect"), so switching is one click away without
unplugging anything. *Refresh* or *Connect* lifts the suppression. A board that dropped
because it was unplugged is reconnected when it comes back.

## Verified

Tested against a real ESP32-C3 board (`USB\VID_303A&PID_1001`, USB-Serial-JTAG) running
firmware `v0.5.0+11.g4a16550.dev`, Xbox bus on `SDA=8 SCL=9`:

- Connect and Disconnect both work: no hang, no exception, no "Failed to enter REPL".
- The sequence CTRL+C -> `version` -> `config` -> `post` answers on the first try and the
  board prints no boot log, i.e. opening the port does not reset it.
- Reported FW and pins match what the firmware prints over a plain terminal.

`tools/handshake_check.ps1` replays that sequence from PowerShell (same DTR/RTS handling)
so the serial link can be checked without the GUI:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File app/tools/handshake_check.ps1 -Port COM4
```

It ends with `HANDSHAKE_PROMPT_OK=True` when the board answered the prompt. Add `-Proto2`
to also exercise `hello`, `ping`, `get cfg`, `set cfg` and `bye`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File app/tools/handshake_check.ps1 -Port COM4 -Proto2
```

Caveat on the C3: closing the port still pulses DTR/RTS, and the USB-Serial-JTAG decodes
that as esptool's auto-reset, so the chip reboots and runs its boot screens again (~12 s).
That is silicon behaviour, not an app bug; the app's prompt retry is what lets a
reconnect land during that boot.

## Limits

- No history persistence: the log lives in memory until you save it.
- Windows only for now (Avalonia would build elsewhere, but only Windows was tested and
  the friendly port names come from the Windows registry).
- The catalogue hash in `meta.json` is not verified, same as the original; a broken CSV is
  reported in the status bar and the rest of the catalogue still loads.
- The console model cannot be changed while connected (the selector is disabled until you
  disconnect), because it decides how each new line is decoded.
- The friendlier port names are read from the Windows registry, so on other systems ports
  appear by name only.
- Visual check of the rewrite was not done on a real screen; the serial handshake and the
  catalogue/decoder pipeline were verified headless (468 postcodes, 5 error masks,
  1 OS error, `SMC 0xE001` -> `SMC_FATAL_V12`).
