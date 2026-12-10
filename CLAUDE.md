# CLAUDE.md

Guidance for AI agents (and humans) working in this repository.

**XPost32** is a fork of [PicoDurangoPOST](https://github.com/xboxoneresearch/PicoDurangoPOST)
maintained by alexminator. It is firmware for ESP32 / ESP32-S3 / ESP32-C3 boards that
listens to the Xbox One / Series POST bus as an I2C slave and reports POST codes over USB
serial, with an optional 0.96" 128x64 SSD1306 OLED showing them on the bench. On top of
upstream it adds a branded boot sequence, an idle Xbox-logo animation and a much faster
software I2C path for the display.

Keep the scope tight: this is a diagnostic tool. Codes must never be lost silently, the
serial output format is consumed by other tools, and flash/RAM headroom on the C3 matters.

## Hardware

The console talks to a MAX6958 7-segment driver; we are the I2C **slave** at
`MAX6958_ADDRESS`. The interface is the FACET connector (Xbox One/S/X) or AARDVARK
(Series S/X). Wiring tables, pin maps per board and the C3 strapping-pin caveats live in
`README.md` - read it before touching pins.

| env | chip | display bus |
| --- | --- | --- |
| `esp32` | ESP32 (dual core, 2x I2C) | hardware `Wire1` |
| `esp32s3` | ESP32-S3 | hardware `Wire1` |
| `waveshare_esp32s3_zero` | ESP32-S3 (USB CDC, PSRAM) | hardware `Wire1` |
| `esp32c3_supermini` | ESP32-C3 (1 core, **1x I2C**) | software I2C (bit-banged) |

`default_envs` builds all four. A new board usually needs only a new env (see "Adding a
new board" in `README.md`); the code branches on *capability* (`SOC_I2C_NUM`,
`SOC_CPU_CORES_NUM`), not on chip name.

## Repository layout

```
src/main.cpp     setup/loop, REPL, POST monitor, boot sequence, idle animation
src/common.cpp   RuntimeState: shared state + cross-core messaging
src/common.h     State enum, CodeFlavor, MAX6958 register map, RuntimeState
src/display.cpp  Display: u8g2 driver, layout, boot screens, XBM compositing, SW I2C
src/display.h    Display API + the dual/single bus split (DISPLAY_USES_SW_I2C)
src/post_anim.cpp/h  Xbox-logo idle animation frames (PROGMEM slices)
src/config.cpp/h EEPROM-backed settings with CFG_VERSION migrations
src/platform.cpp/h  per-SoC helpers (receiver task, pin validation, bootloader)
src/codes.h      code flavour table
src/colors.h     ANSI colours for serial output
app/             desktop monitor (Avalonia/.NET 10), alternative to XboxPostcodeMonitor
hooks/auto_firmware_version.py  PlatformIO pre-hook generating __FW_VERSION__/__BUILD_DATE__
.github/workflows/build.yml     CI build + release packaging
docs/            local planning docs - gitignored, never committed
```

## Build, flash, verify

```bash
pio run -e esp32c3_supermini -t upload --upload-port COM4   # build + flash
pio run -e esp32c3_supermini                                # build only
pio device monitor -b 115200
```

On this Windows machine PlatformIO lives at `~/.platformio/penv/Scripts/pio.exe` (bash
syntax). Always verify a flash by reading the boot log, not just by `SUCCESS`:

```
SSD1306 Display detected :) (I2C address 0x3C, 128x64)
FW: v0.5.0+1.g5e56cf7.dev 20261128
Display bus ACK failures: 0
Entering POST monitoring mode. Press CTRL+C to exit.
```

`Display bus ACK failures: 0` is the health check for the bit-banged display bus: a
missing panel, swapped SDA/SCL or a too-aggressive `BITBANG_DELAY_US` shows up as `No
display detected :(` or as a NACK count.

## Architecture

Two tasks, one shared `RuntimeState` (`runtimeState`):

- **core 0 - receiver task** (`platformStartReceiver`): hardware I2C slave, the
  `onReceive` handler decodes MAX6958 register writes (with auto-increment) into digits
  and segment codes. It owns nothing else. Started *before* the boot screens so codes
  arriving during the animation queue up instead of being dropped.
- **core 1 / Arduino loop** (`loop()`): the `State` machine in `common.h` - REPL, POST
  monitor, config show/save, display mirror, bootloader reset. Anything that must
  change the receiver's I2C pins goes through `CoreMailbox` (`RESET_TIMESTAMP`,
  `SET_I2C0_PINS`) instead of touching `Wire` from the loop task.

Phase reporting is `@state <phase> <detail>` (and the 4th field of `@pong`): `monitor`
alone cannot distinguish the wait animation from a console that is already sending, so the
detail adds `guide`, `anim`, `idle`, `wait` and `codes` (plus `splash`, `prompt`, `work`).
Older clients read the first token and ignore the rest.

`Config` in EEPROM (magic `CFG0`, `CFG_VERSION` 5) holds mirror/colour/timestamp flags
and the Xbox pin pair, with explicit migrations for older versions. v5 dropped the
portrait flag (the panel is fixed landscape); v4 blobs are migrated by discarding it,
which is why the migration reads the old 6-byte struct instead of the current one. When
you change the struct, bump `CFG_VERSION` and add a migration case - never let an old
blob be reinterpreted.

### Serial contract and protocol v2

The port is a 115200 8N1 ASCII console. The lines XboxPostcodeMonitor parses (`FW:`, the
`Notice:`/`Error:` pairs, the POST format) are frozen; everything new is additive and only
appears after `hello`, which starts a machine session (`proto2Active`):

- `hello` prints `@proto 2`, `@dev`, `@fw`, `@build`, `@chip <model> r<major>.<minor>
  <n>core`, `@mac` (eFuse), `@boot` (NVS counter), `@rst` (`esp_reset_reason`; `usb` is
  the DTR/RTS reset a host triggers), `@state`, `@uptime`, `@display` (panel, `present=`,
  `ackfail=` on the bit-banged builds), `@queue dropped=<total>`, `@cfg ...` and `@end`. It
  also enables the machine channel for the rest of the session.
- `@state` is the phase the loop task is in (`currentPhaseName()`): `boot` (splash and
  credits, i.e. `bootFinished == false`), `repl`, `monitor` (POST loop; codes may or may
  not be arriving) or `command` (one-shot REPL state). It rides in `hello` and in every
  `@pong`, and `state` prints it on demand, so the app's board card follows the firmware
  without a separate poll.
- `ping` replies `@pong <boot> <uptimeMs> <phase> <detail> dropped=<total>`; the running
  drop total rides the heartbeat so an overflow mid-session shows up without reconnecting
  (`@queue` only describes the moment of `hello`). `bye` replies `@ok bye`, drops the flag
  and restarts the monitor so the panel shows the logo again; `get cfg`; `set cfg
  key=value` (absolute, unlike the legacy toggles) with `@ok set` / `!err bad_args`.
- `@end` is the fix for the old contract, where the app had to guess that `config` had
  finished printing by counting keys. `@cfg` no longer carries `portrait=` (v5) and the
  app ignores the values anyway: the legacy reply ends on its last line, `Print colors`.
- While `proto2Active`, `STATE_POST_MONITOR` parses whole lines too, so the app can keep
  the link alive and say goodbye; without it the legacy single-key `r`/`l` stay immediate.
  CTRL+C clears the flag and drops the app guide, exactly like before.
- The REPL accepts `= - _ . :` as command characters (the echo has to match the input);
  without `=` a `set cfg ts=1` line arrived as `set cfg ts1`.
- `@boot` costs one NVS write per boot (`Preferences` namespace `xpost32`, key `boot`).
  That counter plus `@rst` is how the app tells "the board restarted" from "a different
  board", which the C3 cannot report over USB any other way.

The desktop app asks `hello` first and falls back to `CTRL+C` -> `version` -> `config` ->
`post` when the board answers `Unknown command` (legacy firmware), so one build speaks to
both. `version` keeps setting `appGuideActive` for the legacy path.

`MainWindow` is split by owner: a port bar (picker/Refresh/Connect only), an ESP32 board
card fed by the v2 identity + heartbeat, a separate Xbox console card (model, save/clear
log, last code) and the log. The console card's image slot has two tabs, *Consola*
(default) and *Diagrama*: the first shows `Assets/consoles/<code>.png` to confirm the
chosen model, the second `Assets/connections/*.png` with where the ESP32 clips into that
same model (the One Phat and One S share one drawing - same FACET pads - via
`ConsoleModel.WiringFile`). They are a view, not a selection: `_consoleShowsWiring`
survives a model change, and `ConsoleImage` caches per asset URI so both stay loaded. The tabs sit right-aligned in the card's title row, not on a row of their own, which kept the
card from growing past the board card beside it. Language and theme are header
toggles, not settings: the flag chip (current language) opens a flyout with Spain / USA /
Portugal and saves the pick at once; because `Texts` is built at startup, its confirmation
dialog restarts the app (the old process releases the COM, launches a fresh copy of
`Environment.ProcessPath` and shuts down) instead of asking for a manual restart. The
sun/moon switches and saves Dark/Light and follows a "System" config by reading the live
variant.
Help and Settings therefore live in the footer with the site link, leaving the header with
only the app's voice and those two chips. A small magnifier button in the picture's
bottom-right corner (the picture itself is not a hit target) opens `Views/ImageViewerDialog`,
which shows the image scaled to fit the window - no zoom or pan: the drawings are dense -
FACET pad numbers, SDA/SCL labels - and at card size they are not readable, while the model
list leaves no width to scale them in place. Board facts live in the board card; the header carries the
app's voice as notices, each prefixed with its actor (`ESP32:`, `Consola Xbox:`, `App:`) and
a severity badge (blue info, amber warning, red error via `noticeIcon-*`). `NoticeText` is
the one-line status, and while a session is open with no code yet a second `ConsoleNoticeText`
line tells the Xbox side what to do (`HasConsoleNotice`), which is why the console card and
the log header carry no prose (the empty-log explanation and the model prompt were removed
there).

Below the two cards the log shares its row with a **session summary** (316 px, right):
state dot plus `En espera / Recibiendo / Sin actividad / Detenido / Sin sesión` and the
session start and duration; one row per flavor with a Material glyph, a share bar and an
error badge; the last code with its catalogue name, description and age - that block yields to the error cards while the last code is itself an error (`ShowLastCode`), since both
would repeat the same code and diagnosis; one error card per errored flavor (`ErrorRows`,
`SessionErrorRow`), because a console can fail in SMC and CPU in the same boot and a single
pinned plate hid every flavor but the last (clicking a card selects that row via
`OnSummaryErrorClicked`), and the connection figures
(lines, codes/s over a 10 s window, `@queue dropped` in red, `@boot`). Counters are session
totals, not `Entries.Count` - trimming at 5000 must not change them (the log header's
`CodeCountText` is one of those totals for the same reason); `ClearLog` resets the
code side but keeps the clock and the connection figures, and `BuildLog` writes the same
summary into the exported file. `Sin actividad` also trusts the `@state` detail `codes`,
because the firmware cannot report "the Xbox stopped": it only says what it is doing.
A 2 s
`DispatcherTimer` watches `GetPortNames()`; a port on an ESP32's own USB (`303A:1001`,
`303A:0002`) that appears while the app is open is handshaked automatically (once per
appearance, never for ports present at start-up and never when a session is already open),
which is why `@state` and `@pong` carry live data. A CP210x/CH340/CH9102/FTDI port is
recognised in the picker (`PortInfo.IsUsbBridge`) but never probed: those bridge IDs are
shared with unrelated hardware, so CTRL+C only leaves once the user picks the port and
presses Connect. A user Disconnect adds the board to `_suppressedAutoReconnect`, because closing
the port reboots the C3 and its COM returns seconds later (Refresh/Connect clears it); a
port that vanished after an unplug is still reconnected when it reappears. A stray COM with
no USB identity is never preselected. `assets/` photos used by the Help window are copied to
`app/Assets/help/{facet-pads,panel,ssd1306}.jpg`.

Connection loss is reported with a reason (`DisconnectReason`), because a deliberate
Disconnect and a pulled cable used to look the same: `User` (button; writes `bye`),
`LinkLost` (three unanswered pings) and `DeviceGone` (read or write failure, the heartbeat
seeing a closed port, or the 2 s port watcher noticing the open device left the list - the
case Windows does not reliably surface through `SerialPort.IsOpen`). The header shows the
matching message, the board card empties (`ResetDeviceState()` clears firmware/build too),
and only one path reports per session (`_sessionActive` / `_closeSignalled`). A cable drop
reconnects automatically when the COM returns; a user Disconnect is suppressed for that
device until Connect or Refresh. A `DeviceGone` also puts the device's USB key in
`_vanishedPortKeys`, so the picker drops the COM immediately instead of keeping a dead
port for the seconds Windows needs to tear the USB node down (the entry returns once the
OS stops reporting it and the board is replugged; Refresh clears the marks by hand).

Connect is single-flight: the card is not "connected" until the handshake ends, so the
button still reads Connect while one runs, and a second press would otherwise start a
second session on the same COM. `_connectAttempt` cancels the attempt in flight (its own
CTS) and only the newest one applies its result; `SerialMonitor` mirrors this with
`_attempt`, so a superseded handshake cannot close or report on the newer port, and the
reader thread is bound to the port it was started for instead of re-reading the shared
field. Events are tagged by reality, not order: `OnDisconnected` ignores a late event when
`IsOpen` is true, and the 2 s watcher runs `ReconcileConnection()` so the card re-adopts an
open port (or drops a closed one) even if an event was lost - the state the user used to
reach by combining Refresh and Connect. `OpenPort()` retries twice, 120 ms apart, when
Windows still holds the COM or the just-rebooted C3 is re-enumerating, because that is the
other half of "pressing Connect again" failing with access denied.

### POST monitor flow

`STATE_POST_MONITOR` → clears the panel, `startPostAnim()`, then drains the code queue
each iteration (`printCode`, which also stops the animation so the codes own the panel).
The queue is **not** cleared on entry: the receiver task starts before the boot screens,
so it already holds the first codes of a console powered up while they played.
`servicePostAnim()` drives the animation by `millis()` deadlines, not `delay()`, so codes
keep flowing while it plays. Ctrl+C leaves the monitor (`STATE_RETURN_TO_REPL`), `r`
resets the timestamp, `l` prints the last codes.

### Display subsystem (`src/display.cpp`)

- Panel is a 128x64 **two-colour** SSD1306: rows 0-15 are yellow, the rest blue. The
  boot layout uses that seam deliberately (`YELLOW_BAND_ROWS = 16`, `BAND_BASELINE = 12`).
- The panel is **always landscape**. Portrait mode (and the `rotate` command, the config
  flag and `@cfg portrait=`) existed for the 128x32 modules and are gone; `printCode` uses
  the extra rows instead: flavor and the session's code number (`#N`) in the band, the two
  previous codes in 6x10 at baselines 26/36, the newest one in `profont22` at the bottom.
  `resetCodeHistory()` runs when the monitor starts, so a new reading does not open with
  the previous boot's codes. `mirror` is still U8G2_R2 (a 180-degree flip) and now also
  invalidates `panelShadow`.
- `%_2ND_HW_I2C` when the chip has a second I2C controller, `%_SW_I2C` otherwise; the C3's
  only controller is the POST bus. `DISPLAY_USES_SW_I2C` selects the variant and enables
  the NACK counter.
- Software I2C is open-drain bit-banging with `gpio_set_level` (not `digitalWrite`, which
  costs microseconds per call) and `BITBANG_DELAY_US = 1`. Measured full 128x64 refresh:
  ~470 ms at 10 us, ~218 ms at 5 us, ~165 ms at 3 us, ~113 ms (~9 fps) at 1 us, all with
  zero NACKs. Do not go below: the loop overhead alone sets the clock and the bus leaves
  the SSD1306's 100 kHz spec.
- Every screen ends with `Display::push()` (never `display->sendBuffer()`): it diffs the
  framebuffer against a shadow copy of what the panel holds and sends only the changed
  column run of each dirty page, through `u8g2_UpdateDisplayArea()` (tile granularity,
  which is why the dirty range is widened to whole 8-px tiles). Only the first push after
  `begin()` - and the fallback when u8g2 is not in full-buffer mode - sends all 1 kB.
- u8g2's full framebuffer here is **page-major**: `page = row/8`, 128 bytes per page (one
  byte per column, bit 0 = top row of the page). Slicing it any other way silently
  updates nothing, so `pageBytes` is the panel width, not `width/8`.
- `drawXbm()` + `flush()` split compositing from transmission so an animation frame is
  one refresh, not two; they only need to draw, `push()` figures out what to send.
- Measured per-frame transfer on the C3 with partial updates: 38 / 19 / 13 / 20 ms for
  the four logo frames instead of ~113 ms each, and boot dropped from 13.4 s to 12.0 s.
- `printAppGuide()` draws a band title plus three centred steps in the blue area. It is
  what the panel shows when the desktop monitor app is attached.
- App detection: XboxPostcodeMonitor (`SerialService.ConnectAsync`) sends CTRL+C, then
  `version`, `config`, `post` when the user clicks Connect. Our app uses CTRL+C + `hello` +
  `post` instead, so the v2 `hello` handler sets `appGuideActive` too (legacy `version`
  keeps doing it) and the monitor paints the guide once even if it was already running.
  The `version` handler is serial-only (drawing there delays the `config` reply the app reads
  100 ms later, and the panel redraw used to flash the FW banner over the screen the guide
  needs). The REPL also echoes `">> "` on CTRL+C itself, not only after a command line:
  that is the first thing the app reads. The flag clears on the first POST code and on any
  CTRL+C. **Not** on
  `STATE_RETURN_TO_REPL`: `version` sets it and the state machine passes through that case on
  the way to `post`, so clearing it there made the guide never appear (the panel flashed the
  FW banner and then replayed the logo animation instead). Steps start from an open port -
  the console model is chosen in the app *before* Connect.
- Boot screens are interruptible: `Display::setBootWaitHook()` pre-empts the waits behind
  `printFwBanner`/`printBootTitle`/`printBootAuthor`/`printBootLines`, and `setup()` hands the
  port to the REPL as soon as a byte arrives. The hook has to fire in **well under a
  millisecond** to be usable: `SerialService.GoToREPL()` in XboxPostcodeMonitor reads whatever
  is already in the buffer (`ReadUntilEnd()` does not wait), tries twice and gives up, so a
  reply that needs a few milliseconds already loses the race. That is why the hook is
  checked per I2C byte in `slowSwI2CByte()` (aborting the frame with a STOP, ~40 us, and
  invalidating `panelShadow`) as well as in the 1 ms `waitMs()` and between author-slide
  frames; a blocking 128x64 refresh alone takes ~110 ms. `setup()` prints the boot
  diagnostics *before* the `">> "` handoff prompt, and skips them when the boot was
  interrupted, because the app decides success with `buf.EndsWith(">> ")` - any line after
  the prompt makes that check fail. Measured with a replication of the app's (non-waiting)
  handshake: connect succeeds on its first attempt at +0.5 s, +2 s, +4 s, +7 s and +9.5 s
  into the boot.
- Disconnect is **not** detectable on the ESP32-C3: the USB-Serial-JTAG offers SOF, BUS_RESET
  and DTR/RTS *change* interrupts only (no readable DTR level, and `HWCDC::isConnected()` is
  SOF-based, so it stays true once the host closes the port). A host closing the COM port is
  therefore invisible to the firmware; making it work needs the app to send a goodbye command
  (or an ESP32-S3 build, whose `USBCDC` does expose `dtr()`).
- The boot credits exist for the board used **without** the PC: any host byte pre-empts
them (see the boot hook) so the app can handshake in well under a second, and the panel
then shows the app guide instead. Do not "restore" the credits for app sessions - that
would make Connect wait for the whole ~12 s boot.
- While the logo is held and no code arrives, `serviceIdleHint()` scrolls one of the two
  `IDLE_HINTS` through the yellow band (`drawBandMarquee()`):
  "Con la aplicacion abierta y conectado al PC: elige puerto, modelo de Xbox y presiona
  conectar" and "Sin conexion al PC: enciende la Xbox One y los codigos apareceran aqui".
  `IDLE_HINT_DELAY_MS` (5 s) after the animation settles, then 2 px every
  `MARQUEE_STEP_MS` (60 ms, i.e. 33 px/s) until the message leaves on the left,
  `IDLE_HINT_GAP_MS` (5 s) pause while `idleHintIndex` advances, so the two messages
  alternate and each pass takes 12-17 s. The band is free because the art inks y 20..56, and each step only pushes
  the 16 band rows. The last step draws at `-width - 1`, which clears the band (a smaller
  bound left a pixel of the final "r" on the panel for the whole pause). The burn-in redraw
  re-draws the marquee at its current offset.
- Connect/disconnect resets are **not** a firmware bug: the USB-Serial-JTAG decodes DTR/RTS
  like esptool's auto-reset, so a serial app that asserts them reboots the chip
  (`rst:0x15 (USB_UART_CHIP_RESET)`, normal SPI boot or the ROM downloader depending on the
  DTR level at the edge, measured). The drop happens when the app closes the port, which is
  why Disconnect restarts the board; it is silicon behaviour, so it cannot be disabled from
  the sketch (no `USB_UART_CHIP_RST_DIS` on the C3). What the firmware can do - and now does
  - is answer the app during that reboot: reconnect right after Disconnect succeeds while
  the boot screens are still running (verified).
- Boot sequence (`printFwVersion` + `printCredits` in `main.cpp`): FW banner → "XPost32"
  alone in blue → "Presented by" in the band with "Alexminator" sliding in from the right
  → "a fork of" / "Pico Durango Post" → idle logo animation. Dwell times are
  `CREDITS_*_MS`; the whole thing costs several refreshes, so it dominates boot time on
  the C3 (~12 s with the 1 us bus and partial updates).

### Idle animation (`src/post_anim.cpp`)

- 16 table entries, each a **slice** of the canvas (`{y, rows, data}`, 16 bytes per row,
  XBM packed). The source frames have huge blank margins, so slices keep the whole
  animation in a few kB instead of 1 kB per frame.
- Frame 0-3 are black (`rows = 0`, no array). Frames 8-16 differ by <1% of their pixels
  and **share one bitmap** (the final logo + caption), and `servicePostAnim()` skips the
  redraw when the bitmap did not change.
- The animation plays **once** and holds the last frame (logo with the caption centred at
  x=63.5) until the first POST code arrives.
- Everything is drawn `POST_ANIM_Y_OFFSET` (6) rows lower than the exported frames: the
  topmost ink of any frame is canvas row 10 and the panel's first 16 rows are the yellow
  band, so without the offset the sprite starts inside the band. With it the art inks
  y 16..56 and x 45..82, entirely in the blue area.
- A static panel burns in, so once the hold starts `serviceBurnInShift()` redraws the frame
  through four offsets (`BURN_IN_OFFSETS`, first after `ANTI_BURN_IN_DELAY_MS` = 2 min,
  then every `ANTI_BURN_IN_STEP_MS` = 1 min) and stops as soon as a code arrives or the
  user leaves the monitor. The offsets only move **down and sideways** - the art already
  touches the band seam, so any upward step would put it back in the yellow.
- Bit order gotcha: image2cpp exports **MSB-first** (Adafruit GFX), `drawXbm`/u8g2 XBM is
  **LSB-first**, and getting it wrong renders every frame as vertical stripes. Bit-reverse
  the bytes when pasting a new export.
- To swap in a new final frame: take `y` = first non-blank row, `rows` = slice height,
  bit-reverse each byte, and check the caption's ink is centred under the logo (it is baked
  into the bitmap - the panel cannot re-centre it).

## Desktop monitor app (`app/`)

Avalonia/.NET 10 Windows app, an alternative to XboxPostcodeMonitor. It talks to the same
REPL over the serial port: CTRL+C, then `hello` (protocol v2) with a fallback to
`version` / `config` / `post`. Once the board answered `hello` the app sends `ping` every
3 s (three unanswered pings = link lost, because a POST session can be silent for
minutes) and `bye` on Disconnect, which is the only disconnect signal the C3 can receive.
`PortEnumerator` reads `Enum\USB\VID_PID\instance` so each port carries its VID:PID and
its stable instance path; `LastDevicePath` in `config.json` lets the app preselect the
same board after Windows renumbers the COM, and a single ESP32-family candidate is selected
automatically (never when two are plugged in). The footer shows the chip model ("ESP32-C3
r0.4 1core") from `@chip` next to the firmware version.

- Port identity is three-valued in `PortInfo` (`Models/Definitions.cs`): `IsEsp32` = the
  chip's own USB endpoints (`303A:1001`, `303A:0002`), `IsUsbBridge` = CP210x/CH340/CH9102/
  FTDI and `IsEspFamily` = either. Only `IsEsp32` may be handshaked by the 2 s watcher: a
  bridge ID is shared with printers, modems and Arduinos, so sending CTRL+C there would open
  a stranger's port. Bridges are still tagged `(ESP32)` in the picker and count for the
  preselect and the notices. The cost is deliberate: a classic ESP32 dev board behind a
  CP2102 no longer auto-connects, the user picks it and presses Connect.
- Notices follow the same split. With nothing selected, `ToggleConnectionAsync` names the
  boards in the list (`StatusMultipleBoards`) instead of the old `NoPortSelected` ("no board
  connected"), which only stays for an empty list; `IdleNoticeText` says "ready" with the
  selected port, or lists several candidates; `ShowSelectionNotice` warns when the selected
  port is not an ESP32-family port; `UpdateOtherBoardNotice` warns while connected that a
  second board is waiting. After a button Disconnect, `OnDisconnected` names the other boards
  (`StatusDisconnectedOther`), because the user did choose to leave one; with a single board
  it keeps the plain `StatusDisconnected`.
- Separate version line from the firmware: `app/XPost32Monitor.csproj` `<Version>` (published
  as `app-vX.Y.Z` tags, firmware stays on `vX.Y.Z`); `UpdateChecker` filters GitHub releases
  by tag prefix because `releases/latest` mixes both families.
- Brand assets live in `app/Assets/`, included with `<AvaloniaResource Include="Assets/**" />`:
  `brand/xpost32-logo.png` and `brand/xpost32-logo-light.png` (the wordmark, one per
  theme) and one `icons/favicon.ico` with real alpha at
  16/24/32/64, used as the exe `ApplicationIcon` and the icon of every window. Do not fan it
  out into per-size files again: Windows picks the frame it needs. The language flags are
  `Assets/flags/{es,us,pt}.png`, rasterised at 128x96 from the flag-icons SVG masters in
  `assets/flags/`; they replaced the hand-drawn rectangles, which had no coat of arms or
  stars, and the frame is 20x15 (the sources' 4:3) so nothing is stretched.
- The header (`Border.header` in `App.axaml`) is neutral: the green gradient band and the
  light plate behind the wordmark were both removed on request, so the logo sits straight on
  the app background above a hairline. Its dark green "POST" therefore reads faintly on the
  dark theme - a deliberate trade-off, not a rendering bug; do not reintroduce a background
  behind the image. The light theme swaps in `Assets/brand/xpost32-logo-light.png` instead:
  the stock wordmark's "32" is silver, so it disappears on a light green field, and that
  variant recolours the metallic glyphs from x=535 (first grey column) to deep green while
  keeping their shading. Same canvas size, so the header never shifts; `IsDarkTheme` /
  `IsLightTheme` pick the image.
- Footer metadata (firmware / catalogue / app) uses one green `Border.tag` per *label* with
  its value as plain text beside it: labels are fixed-width so the row stays aligned, while
  values change length (a full timestamp, "not connected") and would stretch the pill with
  them. That tag is the header's old version badge - it lives only here now, since the header
  repeated the app version a second time. The App tag is a `Button.tag` because five clicks
  still unlock the debug tools. The only link there is a `Button.primary pill` on the right
  opening xboxresearch.com; the Ko-fi donate link was removed.
- Settings (`Views/ConfigurationDialog`) is a 500x560 DIP dialog with the three update
  checks grouped under *Updates*, in start-up order (app, then firmware, then catalogue),
  and the proxy under *Network*. All three checks say the same thing (*notify about new
  ...*): none of them installs anything on its own.
  The app and firmware notices only offer a link to GitHub; the catalogue one asks
  first, then downloads in-app, which is why its button is the only one named as an
  action ("Actualizar catálogo") instead of a second "check". That button forces the
  check even when the automatic one is off, and passes the dialog itself as modal
  owner - parented to the main window, the confirmation opened behind the dialog and
  looked dead. The outcome is printed inline (`CatalogueUpdateResult`: updated / up to
  date with its date / server unreachable / error); `MetadataService.LastCheckFailed`
  separates "up to date" from "offline", which the old single bool conflated.
- Start-up order is app notice, then the catalogue question, then - on the first board
  connection - the firmware notice. Each is about a different thing, and a question
  about replacing files should not come before the user knows the app is current.
  `MainWindowViewModel.CheckAppUpdateAsync` / `RefreshCatalogueAsync` /
  `CheckFirmwareUpdateAsync` own them; the last one runs on connect because until then
  the board's version is the one thing the app cannot know.
- Network: `Services/HttpClients` builds the client for the catalogue download and the
  release checks from the *Network* section (or Windows' own proxy when the switch is
  off). It is built per request because the dialog can change the proxy while the app
  runs, and the browser links are deliberately not there: `UseShellExecute` already
  follows the system proxy. Under the *Proxy* header the form is server + port side by
  side (a separate port box cannot contradict the host, and the port is the one thing
  always needed), then name, then password; the three switches (use a proxy, HTTP,
  HTTPS) and "Probar la conexión" close the block. The scheme switches need
  `SchemeWebProxy` because `HttpClientHandler` only knows "proxy on" or "off"; the test
  button sends one headers-only request to the catalogue's meta.json through the values
  as typed, so a pass means the catalogue will be reachable and not some unrelated
  host. The password is plain text in `config.json` and the UI says so. These keys did
  not bump `AppConfiguration.CurrentFormatVersion`: a config.json without them
  deserializes to the defaults, while a bump would discard every user's settings.
- Debug builds set `UseAppHost=false`. Windows 11 Smart App Control blocks a locally
  built exe because the build patches Microsoft's signed apphost, which invalidates the
  signature, and the binary has no reputation; without an apphost `dotnet run` goes
  through the signed dotnet muxer. `RestartApplication` adds the entry assembly when
  `ProcessPath` is `dotnet`, or the language change would relaunch bare `dotnet.exe`.
  Release/publish keep the exe, so a published build is still unsigned and a machine with
  Smart App Control on will refuse it until it is signed with a CA in the Trusted Root
  Program (or Smart App Control is turned off, which is one-way).
- The log's column titles (time, type, code, name) are a small `TextBlock.logHeader` row
  with the same widths as the rows, and the time cell follows `ShowTimestamps`. Fluent
  paints a checked box with the system accent (blue by default), so every theme
  dictionary overrides `CheckBoxCheckBackgroundFillChecked*`, `CheckBoxCheckGlyphForegroundChecked`
  and the unchecked stroke with the green family.
- Buttons are one green family in three weights, not "green primary + grey everything
  else": `Button.primary` is the filled accent (Connect, auto-scroll, the site link),
  `Button.secondary` the accent as a tinted surface with an accent outline and accent text
  (Refresh, Save log, dialog actions), and `Button.quiet` the neutral surface for chrome
  that should not compete with the session (Help, Settings, Clear log, Debug). All three
  share `MinHeight` 30 and centre their content so a mixed row lines up. Only `primary` is
  filled: three filled buttons side by side would read as three primary actions, which is
  why the lighter weights keep the outline.
- The light theme is the same green family in light tones, not an inversion of the dark
  one: `#bdd4b5` window, `#dbead4` cards, `#b0cca8` insets, `#102310` text and `#0a4f0a`
  green text. Keep enough separation between window, card and inset for the layout to keep
  reading as depth, and **never fall back to white** - no white text either: ink on the
  accent fill is the mint `AppAccentInkBrush` (`#eaf7e3`, 4.8:1 on `#107c10`). That fill is
  only for `Button.primary` and the notice badge glyphs, though: a selected console model or
  active tab cannot carry it, because the only ink that stays legible on `#107c10` is a
  near-white mint. Those use `AppSelectionBrush` / `AppSelectionHoverBrush` /
  `AppSelectionInkBrush` / `AppSelectionBorderBrush` (`#9ecb93` fill, `#0b2a0b` SemiBold
  text, 8.5:1), which the dark dictionary overrides with the old accent-fill look.
- The log is a terminal, not a card: `Border.panel.logPanel` paints `AppLogBackgroundBrush`
  (`#0f1c0e` in the light theme) with its own `AppLogTextBrush` / `AppLogWarningBrush` /
  `AppLogErrorBrush`, because the light severity colours are unreadable on a dark well. Its
  hover and selection boxes are `AppLogHoverBrush` / `AppLogSelectionBrush` for the same
  reason: the app-wide `AppAccentSoftBrush` selection would swallow the light text.
  Each log row is the code only (time, flavor, hex, catalogue name); the diagnosis of the
  selected row is the panel under the log, and the summary's error cards carry the error
  descriptions. The old Inline/NewLine/BottomPanel setting is gone with that split.
- Fluent's own chrome is recoloured per theme via `Application.Resources` theme
  dictionaries (they are resolved before `Application.Styles`, so they beat FluentTheme):
  `ComboBox*`, `ComboBoxItem*`, `FlyoutPresenter*`, `TextControl*` and `ToolTip*` in the
  Light dictionary keep the port drop-down, the language flyout, the settings fields and
  the tooltips green instead of white. If Avalonia renames one of those keys the surface
  silently reverts to Fluent's palette, so check them against the Fluent `Controls/*.xaml`
  when bumping Avalonia.
- Window sizes are a preference, not a fixed frame: every window calls
  `WindowSizing.FitToScreen` (`app/Utils/`) so it opens inside its monitor's working area
  and shrinks again when the monitor or its resolution changes (it never grows, so a size
  the user picked survives). The main window passes `fillHeight: true`: on the first open
  its height follows the work area, because on a 1080p screen the extra rows all go to
  the log and the old 800 DIP left empty space below it; dialogs keep their XAML height.
  Both the size and the position keep a 24 DIP gap per edge, so the frame never sits
  flush against the screen border or the taskbar.
  The fit also re-clamps the window position, because `CenterOwner` centres a dialog with
  its *old* size - shrinking the 980x760 image viewer afterwards left its title bar (the
  only close button) above the work area on a 768-row screen.
- `assets/xpost32-logo.png` is the full-res 1495x375 master of the wordmark;
  `app/Assets/brand/xpost32-logo.png` is the 748x188 downscale the UI loads, and
  `xpost32-logo-light.png` is the light-theme variant (silver "32" recoloured green).
  Console photos follow the same pattern: `assets/consoles/<code>.png` (xop/xos/xox/xss/xsx)
  and the copies the UI ships in `app/Assets/consoles/`.
- `ViewModels/MainWindowViewModel.cs` survived a corrupted working copy by decompiling the
  last built DLL, so some locals still carry decompiler names (`list2`, `flag2`) and the XML
  comments are gone; behaviour is the shipped one, and the leftovers that mattered
  (`//IL_...`, `if (1 == 0) { }`) are already removed. Rename as you touch a method, but keep
  changes mechanical: there is no test suite to catch a restructure.

## Conventions

- Comments and identifiers in **English**, and they explain *why* (a constraint, a
  measurement, a hardware quirk) rather than restating the code. Match the existing voice.
- Keep PROGMEM small and do not add dependencies: `U8g2` + `CRC` are the only libs, both
  pinned in `platformio.ini` (`[common]`).
- Serial output is a contract: `FW: <version> <date>` and the POST line format are parsed
  by [XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor).
- Don't silently drop codes; `takeDroppedCodeCount()` exists to report a full queue.
- No test suite. Verification = build + boot log over serial (and, for UI work, the user
  watching the panel - state clearly when a visual result was not verified).
- **Never build, publish, tag or create releases on your own initiative.** The user runs
  the desktop app with `dotnet run` from `app/` and decides when to compile the firmware
  or cut a release; do it only when they explicitly ask. Do not leave `publish` folders
  or version bumps behind from a build nobody requested.

## Versioning and git

- The version is generated by `hooks/auto_firmware_version.py` from git tags/commits
  (`v0.5.0+N.gHASH[.dev]`); never hardcode it. `__BUILD_DATE__` is the commit date so
  rebuilds are reproducible.
- A tag on `main` triggers the release job; CI uses `fetch-depth: 0` because a shallow
  clone has no tags and the serial monitor rejects `0.0.0+hash` (needs >= v0.4.0).
- `origin` = alexminator/XPost32 (this fork), `upstream` = xboxoneresearch/PicoDurangoPOST.
- Commit subjects follow the existing conventional style (`fix(display): ...`,
  `feat: ...`, `ci: ...`).

## Plan and roadmap

Staged plans, pending tasks and open ideas live in **`docs/`**, which is **gitignored** so
the working notes stay local. Start from `docs/PLAN.md` (stage status + backlog) before
proposing new work, and keep it updated when a stage is finished or the direction changes.
