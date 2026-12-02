# Checks a generated PST against real Outlook on this machine: read-back.ps1 opens it in Outlook and
# lists what Outlook sees, then scanpst.ps1 runs the Inbox Repair Tool over an untouched copy. Both
# results are printed. See README.md in this folder for the setup.
#
# WARNING: this closes Outlook and the Inbox Repair Tool if they are running, without saving. Run it
# on a test machine, from a logged-in desktop session.
param(
    # The PST to check. It is copied, so it can be on a network share and is left untouched.
    [Parameter(Mandatory = $true)][string]$Source,
    # A local folder for the copies and the logs. It is created if it is missing.
    [Parameter(Mandatory = $true)][string]$WorkDir,
    # How many items per folder to describe in detail.
    [Parameter(Mandatory = $true)][int]$DetailItems,
    # How many seconds to give Outlook, and then scanpst, before giving up.
    [Parameter(Mandatory = $true)][int]$Timeout
)

$ErrorActionPreference = 'Stop'
# The logs are UTF-8, and so is what this script prints
[Console]::OutputEncoding = [Text.Encoding]::UTF8
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$name = [IO.Path]::GetFileNameWithoutExtension($Source)
$outlookCopy = Join-Path $WorkDir "$name.outlook.pst"
$scanCopy = Join-Path $WorkDir "$name.scan.pst"
$readBackLog = Join-Path $WorkDir "$name.read-back.txt"
$scanpstLog = Join-Path $WorkDir "$name.scanpst.txt"

Get-Process OUTLOOK, SCANPST -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 2
Copy-Item $Source $outlookCopy -Force
Copy-Item $Source $scanCopy -Force
if (Test-Path $readBackLog) { Remove-Item $readBackLog -Force }

# Outlook runs in a separate process so a hanging mount can be cut off
$reader = Start-Process powershell -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'read-back.ps1'), '-Pst', $outlookCopy, '-Log', $readBackLog, '-DetailItems', $DetailItems
$state = 'TIMEOUT'
for ($i = 0; $i -lt $Timeout; $i++) {
    Start-Sleep 1
    if (Test-Path $readBackLog) {
        # The reader may be writing to the log at this moment; it is read again a second later
        try { $text = Get-Content $readBackLog -Raw -Encoding UTF8 } catch { continue }
        if ($text -match '(?m)^DONE') { $state = 'OK'; break }
        if ($text -match '(?m)^FATAL') { $state = 'FAILED'; break }
    }
}
if (-not $reader.HasExited) { $reader | Stop-Process -Force }
Get-Process OUTLOOK -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 2

Write-Output "===== Outlook read-back: $state"
if (Test-Path $readBackLog) { Get-Content $readBackLog -Encoding UTF8 }
if ($state -eq 'TIMEOUT') { Write-Output "Outlook did not finish within $Timeout seconds. If the log stops after the Outlook version, the mount call hung." }

& (Join-Path $PSScriptRoot 'scanpst.ps1') -Pst $scanCopy -Log $scanpstLog -Timeout $Timeout
Write-Output '===== scanpst'
Get-Content $scanpstLog
