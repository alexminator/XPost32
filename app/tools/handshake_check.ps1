param([string]$Port = "COM4", [int]$Baud = 115200, [switch]$Proto2)

$sp = New-Object System.IO.Ports.SerialPort $Port, $Baud, "None", 8, "One"
$sp.ReadTimeout = 300
$sp.WriteTimeout = 300
$sp.DtrEnable = $false          # same as the app: keep the chip out of auto-reset
$sp.RtsEnable = $false
$sp.Open()
Start-Sleep -Milliseconds 300
$sp.DiscardInBuffer()

function Read-For([int]$ms) {
    $sb = New-Object System.Text.StringBuilder
    $end = (Get-Date).AddMilliseconds($ms)
    while ((Get-Date) -lt $end) {
        try { $sb.Append($sp.ReadExisting()) | Out-Null } catch {}
        Start-Sleep -Milliseconds 20
    }
    return $sb.ToString()
}

function Show([string]$label, [string]$text) {
    $clean = $text -replace "`e\[[0-9;]*m", ""
    Write-Host("=== $label ===")
    Write-Host($clean)
    Write-Host("=== fin $label ===")
}

$sp.Write([string][char]3)      # CTRL+C -> prompt
$r = Read-For 800
Show "prompt" $r
$ok = $r.EndsWith(">> ")

if ($Proto2) {
    # Protocol v2: one block with identity and config, then a heartbeat and the
    # goodbyes. A legacy firmware answers "Unknown command" here, which is also
    # what the app uses to fall back without waiting for a timeout.
    $sp.Write("hello`r`n")
    $h = Read-For 900
    Show "hello" $h

    $sp.Write("ping`r`n")
    Show "ping" (Read-For 400)

    $sp.Write("get cfg`r`n")
    Show "get cfg" (Read-For 400)

    $sp.Write("set cfg ts=1`r`n")
    Show "set cfg ts=1" (Read-For 400)

    $sp.Write("set cfg ts=0`r`n")
    Show "set cfg ts=0" (Read-For 400)
}

$sp.Write("version`r`n")
Show "version" (Read-For 700)

$sp.Write("config`r`n")
Show "config" (Read-For 700)

$sp.Write("post`r`n")
Show "post" (Read-For 1200)

if ($Proto2) {
    $sp.Write("bye`r`n")
    Show "bye" (Read-For 800)
}

$sp.Write([string][char]3)
Read-For 400 | Out-Null
$sp.Close()
Write-Host "HANDSHAKE_PROMPT_OK=$ok"
