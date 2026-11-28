param([string]$Port = "COM4", [int]$Baud = 115200)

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

$sp.Write("version`r`n")
Show "version" (Read-For 700)

$sp.Write("config`r`n")
Show "config" (Read-For 700)

$sp.Write("post`r`n")
Show "post" (Read-For 1200)

$sp.Write([string][char]3)
Read-For 400 | Out-Null
$sp.Close()
Write-Host("HANDSHAKE_PROMPT_OK=$ok")
