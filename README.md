[![PlatformIO CI](https://github.com/xboxoneresearch/PicoDurangoPOST/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/xboxoneresearch/PicoDurangoPOST/actions/workflows/build.yml)
![GitHub Downloads (all assets, latest release)](https://img.shields.io/github/downloads/xboxoneresearch/PicoDurangoPOST/latest/total)
[![GitHub latest Tag](https://img.shields.io/github/v/tag/xboxoneresearch/PicoDurangoPOST)](https://github.com/xboxoneresearch/PicoDurangoPOST/releases/latest)

# Durango POST-Code reader via ESP32

This software flashed to an ESP32 / ESP32-S3 / ESP32-C3 board allows for monitoring of POST codes, which is useful for fault diagnosis on the hardware.

- [Durango POST-Code reader via ESP32](#durango-post-code-reader-via-esp32)
  - [Supported consoles](#supported-consoles)
  - [Technical infos:](#technical-infos)
  - [Usage](#usage)
    - [How to interact ?](#how-to-interact-)
  - [Videos / Tutorials](#videos--tutorials)
  - [Connection diagram](#connection-diagram)
    - [Optional: OLED Display (SSD1306)](#optional-oled-display-ssd1306)
  - [Screenshots](#screenshots)
  - [Develop](#develop)
    - [VS Code](#vs-code)
    - [Zed Editor](#zed-editor)

## Supported consoles

Via FACET connector

- ✅ Xbox One PHAT
- ✅ Xbox One S
- ✅ Xbox One X

Via AARDVARK connector

- ✅ Xbox Series S
- ✅ Xbox Series X

## Technical infos:

- [POST bus on Xbox One - Wiki page](https://xboxoneresearch.github.io/wiki/hardware/post/)

- [List of error codes](https://errors.xboxresearch.com)

## Usage

> [!NOTE]  
> Starting with firmware v0.3.0, some obsolete functionality was removed in favor of [XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor).
> 
> See <https://github.com/xboxoneresearch/PicoDurangoPOST/pull/11> for details.

- Download [latest release](https://github.com/xboxoneresearch/PicoDurangoPOST/releases/latest)
- Flash the firmware over serial (`durango_post_monitor_esp32.bin`, `durango_post_monitor_esp32s3.bin`, `durango_post_monitor_esp32s3_zero.bin` or `durango_post_monitor_esp32c3_supermini.bin`):
  - From source: `pio run -e esp32 -t upload` (or `-e esp32s3` for ESP32-S3, `-e waveshare_esp32s3_zero` for the Waveshare ESP32-S3-Zero, `-e esp32c3_supermini` for the ESP32-C3 SuperMini)
  - From a release: `esptool write-flash 0x0 <file>.bin`, or with the board already in download mode

> [!NOTE]
> See [pin mapping](#connection-diagram) below.
>
> Any other ESP32 board can reuse one of those envs by overriding `PIN_SDA_XBOX` / `PIN_SCL_XBOX` / `PIN_SDA_DISP` / `PIN_SCL_DISP`, or by re-pinning the Xbox bus at runtime with `i2c0 <sda> <scl>`.

- Listen on the exposed USB Serial interface, Baudrate: **115200** via Serial monitor software
  - [XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor) is recommended
    - Has errorcode auto-updating from <https://errors.xboxresearch.com>
    - Multi-console compatibility
  - PuTTY or any other generic serial monitor software
    - PuTTy: Check this [Link](https://www.ssh.com/academy/ssh/putty/windows)
    - Tip: Make use of **Saving a session configuration**, no need to re-type Serial-port and baudrate each time!
    - Downside: No multi-console functionality, no errorcode updating

### How to interact ?

> [!NOTE]
> When you have no console connected or incorrectly wired, the Serial terminal won't show any output.
>
> To verify that your board is working, hit **CTRL+C** to enter the menu, then type **help**, press **[ENTER]**
> To resume POST monitoring, type **post** and hit **[ENTER]**.

> [!IMPORTANT]
> The console needs to be at least receiving standby power to start the Southbridge. If, due to
> a hardware fault this is not possible, the underlying issues have to be eliminated first, to be able to use
> this tool.

Check [Screenshots](#screenshots) to see how the sofware output looks.

Generally:

- On Startup, it directly goes into POST monitoring mode.
- If you hit "CTRL+C" you will be brought into the REPL-menu.
- Here you can set various options
- Check out the "help" command.

Jump to the [Connection diagram](#connection-diagram)

## Videos / Tutorials

Check out the videos from [@craftbenmine](https://github.com/craftbenmine)

[![craftbenmine YouTube video](https://img.youtube.com/vi/BuPhxKdxU0g/hqdefault.jpg)](https://www.youtube.com/watch?v=BuPhxKdxU0g)

and [@ACE Console Repairs](https://github.com/ACE-AU)

[![ACE Console Repairs Video](https://img.youtube.com/vi/b2gaV6t57Mc/hqdefault.jpg)](https://www.youtube.com/watch?v=b2gaV6t57Mc)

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
> The FACET port on these consoles require additional components to be populated for it to work.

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
> The C3 has a single I2C controller and it is used for the POST bus, so the optional OLED is driven
> over software I2C (slower refreshes).
>
> Unlike the S3, GPIO8/GPIO9 are strapping pins on the C3: GPIO9 is the BOOT button and GPIO8 also
> drives the onboard LED. Boot needs both lines high, which the bus pull-ups provide while the console
> is connected/powered - with the console fully unpowered and the FACET cable attached, the board may
> come up in download mode instead of running the firmware.
>
> The `i2c0` command refuses GPIO11-17 (SPI flash) and GPIO18/19 (USB serial) on this board; if GPIO8/9
> are inconvenient, re-pin at runtime with e.g. `i2c0 20 21` (UART0 RX/TX, unused because Serial runs
> over the native USB port).

![Facet I2C diagram - all revs](./assets/all_revs_diagram_ACE.jpg)

Thx to [@ACE-AU](https://github.com/ACE-AU) for the diagram

### Optional: OLED Display (SSD1306)

Model: SSD1306, monochrome, **0.96" 128x64** (the I2C modules with four pins: VCC, GND, SDA, SCL).

ESP32:

- ESP32 3V3 -> Display VCC
- SDA: ESP32 **GPIO18** -> Display **Pin SDA**
- SCL: ESP32 **GPIO19** -> Display **Pin SCL**
- GND -> GND

ESP32-S3:

- ESP32-S3 3V3 -> Display VCC
- SDA: ESP32-S3 **GPIO4** -> Display **Pin SDA**
- SCL: ESP32-S3 **GPIO5** -> Display **Pin SCL**
- GND -> GND

ESP32-C3 SuperMini:

- ESP32-C3 3V3 -> Display VCC
- SDA: ESP32-C3 **GPIO5** -> Display **Pin SDA**
- SCL: ESP32-C3 **GPIO6** -> Display **Pin SCL**
- GND -> GND

> [!NOTE]
> SDA/SCL on the module are not always labelled in the same order, and a swapped pair is the
> classic "answered at 0x3C but stayed dark" failure: the address probe still ACKs while every
> frame is lost. Check the module's own labels before trusting the pin order.

![OLED Display with POST code](./assets/display.jpg)

NOTE: This image is showing firmware v0.2.3 - starting with v0.3.0 POST code names are not shown on display anymore, see note in [Usage](#usage).

## Screenshots

This is showing the output of firmware v0.2.0.

![Example output](./assets/screenshot2.png)

NOTE: This screenshot is showing firmware v0.2.3 - starting with v0.3.0 POST code names are not shown via serial anymore, see note in [Usage](#usage).

## Develop

### VS Code

- Use **VS Code** as your IDE / Code Editor
- Install the extension [**PlatformIO**](https://platformio.org/)
- Edit the code
- Change to the **PlatformIO**-tab in VS Code and choose **Upload and Monitor** to compile and upload the code

### Zed Editor

- Use **Zed** as your IDE / Code Editor
- Install [**PlatformIO Core (CLI)**](https://docs.platformio.org/en/latest/core/installation/index.html)
- Generate a compilation database so `clangd` can resolve includes: `pio run -e esp32 -t compiledb` (for the ESP32-C3 use `-e esp32c3_supermini`, its RISC-V toolchain lives in `packages/toolchain-riscv32-esp/bin/*`)
- Add a `.zed/settings.json` pointing `clangd` at the Xtensa/RISC-V toolchain so it picks up the cross-compiler's built-in headers:
  ```json
  {
    "lsp": {
      "clangd": {
        "binary": {
          "arguments": [
            "--query-driver=<path-to-.platformio>/packages/toolchain-xtensa-esp-elf/bin/*"
          ]
        }
      }
    }
  }
  ```
- Edit the code
- Compile and upload with `pio run -e esp32 -t upload`, monitor with `pio device monitor -b 115200`
- Re-run the `compiledb` command whenever `platformio.ini` deps/envs change, since the database goes stale otherwise

### Adding a new board

The code is split by capability (cores, I2C controllers) instead of by chip, so a new ESP32 variant is
mostly a new environment:

- `platformio.ini`: copy the closest env, then pick `extends = esp32_dual_bus` when the chip has a second
  I2C controller available for the OLED, or `esp32_single_bus` when it has a single one (the POST bus takes
  it and the display falls back to software I2C). Set `board` and the pin `-D` flags, done there.
- `src/platform.h`: nothing to do for the number of cores, it comes from `SOC_CPU_CORES_NUM` and the receiver
  task always runs on core 0, while the Arduino loop task keeps core 1 wherever the chip has one.
  `isValidI2C0Pin()` is derived from the SoC GPIO masks; only add a `I2C0_RESERVED_PINS` range when the board
  wires the SPI flash or the USB pins to something the user must not pick.
- `.github/workflows/build.yml`: add the env to the build job and to the `merge-bin` step (`0x0` with
  `80m 4MB` for ESP32-S3/RISC-V parts, `0x1000` with `40m 2MB` for classic ESP32).

## Releases and versioning

The firmware version is not written by hand and not stored in a header. It is generated at build time
by `hooks/auto_firmware_version.py`, a PlatformIO/SCons hook (`pre:` in `platformio.ini`) that appends two
`-D` flags to every environment and prints them in the build log:

- `__FW_VERSION__` - derived from git, shown by the `version` command / at boot as `FW: <version> <date>`.
- `__BUILD_DATE__` - the **commit date** (UTC, `YYYYMMDD`), not the clock, so rebuilding a commit always
  produces the same firmware. `src/main.cpp` falls back to `unknown version` / `0` if the hook did not run
  (e.g. compiling outside PlatformIO).

The version follows semver and depends on where `HEAD` sits relative to the nearest tag:

| Situation | Reported version |
| --- | --- |
| Clean tree, `HEAD` is exactly a tag (a release) | `v0.5.0` |
| 3 commits after that tag | `v0.5.0+3.g77aed66` |
| ... with uncommitted changes | `v0.5.0+3.g77aed66.dev` |
| No tag reachable (shallow clone, source tarball) | `0.0.0+77aed66` |

The `+...` part is semver build metadata: two builds from the same tag compare equal, yet every commit - i.e.
**every improvement - gets its own version string**, so a running device can always be traced back to a commit.

### Cutting a release

1. Commit the changes on `main` and make sure the tree is clean (`git status`).
2. Bump the version with an annotated tag: `git tag -a v0.5.0 -m "v0.5.0"` (patch for fixes, minor for new
   boards/features, and remember that dropping a supported board is a breaking change).
3. Push the tag: `git push origin v0.5.0`. This is what triggers the `release` job in
   `.github/workflows/build.yml` - it builds all four envs, merges each image with `esptool merge-bin` and
   publishes `durango-post-<tag>.zip` on the GitHub release page. A plain push (no tag) only produces the
   `build-artifacts` artifact, never a release.

The CI checks out with `fetch-depth: 0` on purpose: a shallow clone has no tags, and every build would report
`0.0.0-...`.

### Why a tag matters

[XboxPostcodeMonitor](https://github.com/xboxoneresearch/XboxPostcodeMonitor) parses the `FW:` line and
requires at least `v0.4.0`. A firmware reporting `0.0.0+<hash>` is rejected, so a tag reachable from `HEAD` is
what makes the serial monitor connect - it is not cosmetic.
