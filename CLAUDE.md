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
  monitor, config show/save, display rotate/mirror, bootloader reset. Anything that must
  change the receiver's I2C pins goes through `CoreMailbox` (`RESET_TIMESTAMP`,
  `SET_I2C0_PINS`) instead of touching `Wire` from the loop task.

`Config` in EEPROM (magic `CFG0`, `CFG_VERSION` 4) holds mirror/rotation/colour/
timestamp flags and the Xbox pin pair, with explicit migrations for older versions. When
you change the struct, bump `CFG_VERSION` and add a migration case - never let an old
blob be reinterpreted.

### POST monitor flow

`STATE_POST_MONITOR` → clears the panel, `startPostAnim()`, then drains the code queue
each iteration (`printCode`, which also stops the animation so the codes own the panel).
`servicePostAnim()` drives the animation by `millis()` deadlines, not `delay()`, so codes
keep flowing while it plays. Ctrl+C leaves the monitor (`STATE_RETURN_TO_REPL`), `r`
resets the timestamp, `l` prints the last codes.

### Display subsystem (`src/display.cpp`)

- Panel is a 128x64 **two-colour** SSD1306: rows 0-15 are yellow, the rest blue. The
  boot layout uses that seam deliberately (`YELLOW_BAND_ROWS = 16`, `BAND_BASELINE = 12`).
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
  `version`, `config`, `post` when the user clicks Connect. The `version` handler sets
  `appGuideActive` and is serial-only (drawing there delays the `config` reply the app reads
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
  → "a clone of" / "Pico Durango Post" → idle logo animation. Dwell times are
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
