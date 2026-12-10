[![PlatformIO CI](https://github.com/alexminator/XPost32/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/alexminator/XPost32/actions/workflows/build.yml)

# XPost32 - Durango POST-code reader on ESP32

Firmware for **ESP32 / ESP32-S3 / ESP32-C3** boards that listens to the Xbox One /
Series POST bus (MAX6958 emulation) and prints the codes over USB serial, with an
optional **0.96" SSD1306 OLED** that keeps the last codes on screen plus a screen that
tells you what to do.

It is a fork of [PicoDurangoPOST](https://github.com/xboxoneresearch/PicoDurangoPOST)
by [@xboxoneresearch](https://github.com/xboxoneresearch) and is used with its desktop
counterpart [XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor).
The work here is tuned around the **ESP32-C3 SuperMini + 128x64 OLED** combo: boot
presentation, idle animation, on-panel help and a connect that works at any moment.

- [XPost32 - Durango POST-code reader on ESP32](#xpost32---durango-post-code-reader-on-esp32)
  - [What this fork adds](#what-this-fork-adds)
  - [Supported consoles](#supported-consoles)
  - [Technical infos](#technical-infos)
  - [Usage](#usage)
    - [Connecting with XboxPostcodeMonitor](#connecting-with-xboxpostcodemonitor)
    - [Using a plain serial terminal](#using-a-plain-serial-terminal)
    - [REPL commands](#repl-commands)
  - [Connection diagram](#connection-diagram)
    - [Optional: OLED Display (SSD1306)](#optional-oled-display-ssd1306)
  - [Build and flash](#build-and-flash)
  - [Screenshots](#screenshots)
  - [Develop](#develop)
  - [Releases and versioning](#releases-and-versioning)

## What this fork adds

- **Boot presentation** on the OLED: `FW` + version + build date, `XPost32`, then the
  credits (`Presented by` / `Alexminator`, `a fork of` / `Pico Durango Post`). The
  yellow band at the top of these modules is used for labels, the blue area for the
  large text.
- **POST layout for the 128x64 panel**: the flavor and the session's code number in the
  yellow band, the two codes before the current one in the blue area and the newest one
  large at the bottom, so a burst can be read back without the serial log. A new code no
  longer wipes the panel.
- **Idle Xbox-logo animation** once POST monitoring starts, followed by two reminders that
  alternate through the yellow band: "Con la aplicacion abierta y conectado al PC: elige
  puerto, modelo de Xbox y presiona conectar" and "Sin conexion al PC: enciende la Xbox
  One y los codigos apareceran aqui". The held logo is also nudged a couple of pixels every minute to spare
  the OLED; the reminders scroll inside the band and leave the logo untouched.
- **On-panel guide** while the desktop app is connected and the console has not sent a
  code yet: `APP CONECTADA` → `1 Enciende la Xbox`, `2 Reinicia la consola`,
  `3 Mira la app`.
- **Connect at any time**: the app can attach during the boot screens, not only when
  the idle logo is up. Pressing Connect a second after Disconnect already works.
- **Configurable POST-bus pins** at runtime (`i2c0 <sda> <scl>` + `save`), so a board
  with the console wired to other GPIOs does not need a rebuild.
- **Version string from git**: every build reports the tag/commit it came from.

## Supported consoles

Via FACET connector

- ✅ Xbox One PHAT
- ✅ Xbox One S
- ✅ Xbox One X

Via AARDVARK connector

- ✅ Xbox Series S
- ✅ Xbox Series X

## Technical infos

- [POST bus on Xbox One - Wiki page](https://xboxoneresearch.github.io/wiki/hardware/post/)
- [List of error codes](https://errors.xboxresearch.com)
- MAX6958 emulated as I2C slave on address `0x38`; the POST code is assembled from
  the digit registers / segment register exactly like the real driver chip.

## Usage

> [!NOTE]
> Starting with firmware v0.3.0 (inherited from upstream), POST code *names* are no
> longer looked up on the device: the serial monitor does that against
> <https://errors.xboxresearch.com>. The panel shows the raw code and its flavor
> (`CPU`, `SP`, `SMC`, `OS`).

1. Wire the board to the console (see [Connection diagram](#connection-diagram)) and,
   optionally, the OLED.
2. Flash the firmware ([Build and flash](#build-and-flash)).
3. Open the USB serial port at **115200 baud** with
   [XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor) and
   press **Connect**.
4. Power / restart the console and watch the codes.

The board boots straight into POST monitoring: the boot screens run once, the logo
animation plays and then holds. Nothing else is required from you, but the monitor app
answers to `version`, `config` and `post` whenever it connects - including in the
middle of the boot animation.

### Connecting with XboxPostcodeMonitor

- Pick the COM port of the board (it shows up as a native USB serial device) and your
  console model, then press **Connect**.
- If the app is attached, the panel switches from the logo to the step guide above
  until the first POST code arrives; from then on it shows codes.
- **Disconnect resets the board.** This is hardware, not firmware: closing the port
  drops DTR, and the ESP32-C3's USB-Serial-JTAG decodes that like esptool's auto-reset
  (`rst:0x15 (USB_UART_CHIP_RESET)`). The board restarts from scratch, which this
  firmware now tolerates: you can press Connect again immediately, even while the boot
  screens are still running.

### Using a plain serial terminal

- If no console is connected or the wiring is wrong, no codes appear - that is
  expected.
- Hit **CTRL+C** to reach the REPL, type `help` and press ENTER.
- Type `post` + ENTER to go back to POST monitoring.
- While monitoring, `r` resets the timestamp reference, `l` prints the last cached
  CPU / SP / SMC / OS codes, CTRL+C returns to the REPL.

> [!IMPORTANT]
> The console needs at least standby power for its Southbridge to talk. If a hardware
> fault prevents that, the underlying issue has to be fixed before this tool can help.

### REPL commands

| Command | Effect |
| --- | --- |
| `post` | Start POST monitoring (codes are printed and shown on the panel) |
| `version` | Print `FW: <version> <build date>` over serial only, panel untouched |
| `config` | Show the current settings |
| `save` | Persist the current settings in flash (EEPROM emulation) |
| `mirror` | Flip the panel 180 degrees (for an upside-down mount) |
| `colors` | Toggle ANSI colours in the serial output |
| `ts` | Toggle the `(+mS)` timestamp suffix on each code |
| `i2c0 <sda> <scl>` | Re-pin the POST bus at runtime, e.g. `i2c0 20 21` (validated per SoC) |
| `help` | List the commands |
| `bootsel` | Restart the board (flashing itself uses esptool's reset) |
| CTRL+C | Leave the current mode and return to the REPL |

`i2c0` refuses GPIOs the board itself needs (on the C3: GPIO11-17 for SPI flash and
GPIO18/19 for the native USB serial). Config changes stay in RAM until `save`.

## Connection diagram

> [!CAUTION]
> LOOK AT THE PIN MARKINGS ON THE FACET HEADER before soldering!
>
> Pin 1 is marked with a white dot, pins 2, 25, 26 by numbers!
>
> FACET connector orientation DOES CHANGE between console revisions!

> [!IMPORTANT]
> For Xbox Series S / X use the AARDVARK port (shown in the diagram).
>
> The FACET port on these consoles requires additional components to be populated to
> work.

ESP32 (env `esp32`) -> FACET / AARDVARK

- SDA: ESP32 **GPIO21** -> FACET **Pin 26** (AARDVARK **Pin 3** on Series S/X)
- SCL: ESP32 **GPIO22** -> FACET **Pin 25** (AARDVARK **Pin 1** on Series S/X)
- GND -> GND

ESP32-S3 (envs `esp32s3` / `waveshare_esp32s3_zero`) -> FACET / AARDVARK

- SDA: ESP32-S3 **GPIO8** -> FACET **Pin 26** (AARDVARK **Pin 3** on Series S/X)
- SCL: ESP32-S3 **GPIO9** -> FACET **Pin 25** (AARDVARK **Pin 1** on Series S/X)
- GND -> GND

ESP32-C3 SuperMini (env `esp32c3_supermini`) -> FACET / AARDVARK

- SDA: ESP32-C3 **GPIO8** -> FACET **Pin 26** (AARDVARK **Pin 3** on Series S/X)
- SCL: ESP32-C3 **GPIO9** -> FACET **Pin 25** (AARDVARK **Pin 1** on Series S/X)
- GND -> GND

> [!NOTE]
> The C3 has a single I2C controller and the POST bus needs it, so the optional OLED is
> driven over software I2C (slower refreshes, still ~9 fps for the animation).
>
> Unlike the S3, GPIO8/GPIO9 are strapping pins on the C3: GPIO9 is the BOOT button and
> GPIO8 also drives the onboard LED. Boot needs both lines high, which the bus pull-ups
> provide while the console is connected/powered - with the console fully unpowered and
> the FACET cable attached, the board may come up in download mode instead of running
> the firmware.
>
> If GPIO8/9 are inconvenient, re-pin at runtime with e.g. `i2c0 20 21` (UART0 RX/TX,
> unused because Serial runs over the native USB port) and `save` it.

![Facet I2C diagram - all revs](./assets/all_revs_diagram_ACE.jpg)

Thanks to [@ACE-AU](https://github.com/ACE-AU) for the diagram.

### Optional: OLED Display (SSD1306)

Model: SSD1306, monochrome, **0.96" 128x64**, the four-pin I2C modules (VCC, GND, SDA,
SCL). The panel is two-colour: its top 16 rows light up yellow and the rest blue, and
the firmware uses that split deliberately (labels in the band, large text below).

ESP32:

- ESP32 3V3 -> Display VCC
- SDA: ESP32 **GPIO18** -> Display **SDA**
- SCL: ESP32 **GPIO19** -> Display **SCL**
- GND -> GND

ESP32-S3:

- ESP32-S3 3V3 -> Display VCC
- SDA: ESP32-S3 **GPIO4** -> Display **SDA**
- SCL: ESP32-S3 **GPIO5** -> Display **SCL**
- GND -> GND

ESP32-C3 SuperMini:

- ESP32-C3 3V3 -> Display VCC
- SDA: ESP32-C3 **GPIO5** -> Display **SDA**
- SCL: ESP32-C3 **GPIO6** -> Display **SCL**
- GND -> GND

The firmware probes both `0x3C` and `0x3D` (the address strap differs between
modules) and prints what it found at boot. A missing panel is not fatal: the board
keeps working as a serial-only reader.

> [!NOTE]
> SDA/SCL on the module are not always labelled in the same order, and a swapped pair
> is the classic "answered at 0x3C but stayed dark" failure: the address probe still
> ACKs while every frame is lost. Check the module's own labels before trusting the pin
> order.

![OLED Display with POST code](./assets/display.jpg)

The photos in this repository were taken with firmware v0.2.3: the band labels and the
large code look the same, but the POST screen now also keeps the two previous codes and
the session's code number, so the photo only shows the bottom line.

## Build and flash

Requires [PlatformIO](https://platformio.org/) (CLI or the VS Code extension).

```sh
# build every default environment (esp32, esp32s3, waveshare_esp32s3_zero, esp32c3_supermini)
pio run

# build and flash one board
pio run -e esp32c3_supermini -t upload --upload-port COM4

# serial monitor (115200)
pio device monitor -e esp32c3_supermini -b 115200
```

Environment to board mapping:

| Env | Board | Notes |
| --- | --- | --- |
| `esp32` | classic ESP32 | Two I2C controllers, OLED on the second bus |
| `esp32s3` | ESP32-S3 DevKitC-1 | Two I2C controllers, native USB serial |
| `waveshare_esp32s3_zero` | Waveshare ESP32-S3-Zero | Same wiring as `esp32s3`, smaller flash config |
| `esp32c3_supermini` | ESP32-C3 SuperMini | Single I2C controller, OLED bit-banged, native USB serial |

From a release, merge/flash the single image with
`esptool write-flash 0x0 <file>.bin` (RISC-V / S3 builds) or
`esptool write-flash 0x1000 <file>.bin` (classic ESP32).

Any other ESP32 board can reuse one of these envs by overriding `PIN_SDA_XBOX` /
`PIN_SCL_XBOX` / `PIN_SDA_DISP` / `PIN_SCL_DISP`, or by re-pinning the POST bus at
runtime with `i2c0 <sda> <scl>`.

## Screenshots

Serial output (firmware v0.2.x; since v0.3.0 the code names are looked up by the
desktop app instead of being printed by the board):

![Example output](./assets/screenshot2.png)

## Develop

### VS Code

- Install the [PlatformIO](https://platformio.org/) extension
- Open the project folder
- *Upload and Monitor* to build, flash and watch the boot log

### Zed Editor (or any clangd setup)

- Install [PlatformIO Core](https://docs.platformio.org/en/latest/core/installation/index.html)
- Generate a compilation database: `pio run -e esp32c3_supermini -t compiledb`
  (the RISC-V toolchain lives in `packages/toolchain-riscv32-esp/bin/*`)
- Point `clangd` at the cross toolchain with `--query-driver=<path-to-.platformio>/packages/toolchain-xtensa-esp-elf/bin/*`
- Build/flash with `pio run -e esp32c3_supermini -t upload`, monitor with
  `pio device monitor -b 115200`
- Re-run `compiledb` whenever `platformio.ini` changes, the database goes stale otherwise

### Adding a new board

The code is split by capability (cores, I2C controllers) instead of by chip, so a new
ESP32 variant is mostly a new environment:

- `platformio.ini`: copy the closest env, then pick `extends = esp32_dual_bus` when the
  chip has a second I2C controller available for the OLED, or `esp32_single_bus` when it
  has a single one (the POST bus takes it and the display falls back to software I2C).
  Set `board` and the pin `-D` flags there.
- `src/platform.h`: nothing to do for the number of cores, it comes from
  `SOC_CPU_CORES_NUM` and the receiver task always runs on core 0, while the Arduino
  loop task keeps core 1 wherever the chip has one. `isValidI2C0Pin()` is derived from
  the SoC GPIO masks; only add to `I2C0_RESERVED_PINS` when the board wires the SPI flash
  or the USB pins to something the user must not pick.
- `.github/workflows/build.yml`: add the env to the build job and to the `merge-bin`
  step.

## Releases and versioning

The firmware version is not written by hand and not stored in a header. It is generated
at build time by `hooks/auto_firmware_version.py`, a PlatformIO/SCons hook (`pre:` in
`platformio.ini`) that appends two `-D` flags to every environment and prints them in
the build log:

- `__FW_VERSION__` - derived from git, printed by the `version` command and at boot as
  `FW: <version> <date>`.
- `__BUILD_DATE__` - the **commit date** (UTC, `YYYYMMDD`), not the clock, so rebuilding a
  commit always produces the same firmware. `src/main.cpp` falls back to
  `unknown version` / `0` if the hook did not run (e.g. outside PlatformIO).

| Situation | Reported version |
| --- | --- |
| Clean tree, `HEAD` is exactly a tag (a release) | `v0.5.0` |
| 3 commits after that tag | `v0.5.0+3.g77aed66` |
| ... with uncommitted changes | `v0.5.0+3.g77aed66.dev` |
| No tag reachable (shallow clone, source tarball) | `0.0.0+77aed66` |

The `+...` part is semver build metadata: two builds from the same tag compare equal,
yet every commit - i.e. every improvement - gets its own version string, so a running
device can always be traced back to a commit.

### Cutting a release

1. Commit the changes on `main` and make sure the tree is clean (`git status`).
2. Bump the version with an annotated tag: `git tag -a v0.5.1 -m "v0.5.1"` (patch for
   fixes, minor for new boards/features).
3. Push the tag: `git push origin v0.5.1`. That triggers the `release` job in
   `.github/workflows/build.yml`, which builds all four envs, merges each image with
   `esptool merge-bin` and publishes the zip on the GitHub release page. A plain push
   only produces the `build-artifacts` artifact, never a release.

CI checks out with `fetch-depth: 0` on purpose: a shallow clone has no tags, and every
build would report `0.0.0-...`.

### Why a tag matters

[XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor) parses the
`FW:` line and requires at least `v0.4.0`. A firmware reporting `0.0.0+<hash>` is
rejected, so a tag reachable from `HEAD` is what makes the desktop app connect - it is
not cosmetic.
