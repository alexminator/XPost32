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

## Build and run

```bash
cd app
dotnet run                 # debug run
dotnet build -c Release    # binary in bin/Release/net10.0/
```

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
optional (it follows the device's `ts` setting). On connect the app sends CTRL+C,
`version`, `config` and `post` - the same sequence the original app uses, so the
firmware needs no changes.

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

It ends with `HANDSHAKE_PROMPT_OK=True` when the board answered the prompt.

Caveat on the C3: closing the port still pulses DTR/RTS, and the USB-Serial-JTAG decodes
that as esptool's auto-reset, so the chip reboots and runs its boot screens again (~12 s).
That is silicon behaviour, not an app bug; the app's prompt retry is what lets a
reconnect land during that boot.

## Limits

- No error-name lookup yet: codes are shown raw, as the panel does. The original app
  resolves names against <https://errors.xboxresearch.com>.
- No history persistence.
- Windows only for now (Avalonia would build elsewhere, but only Windows was tested).
