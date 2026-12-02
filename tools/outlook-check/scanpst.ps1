# Runs Microsoft's Inbox Repair Tool (SCANPST.EXE) over a PST and writes its verdict and its log to
# a log file. The tool has no command line, so its window is driven with keystrokes: this must run
# on an interactive desktop, and nobody should type in that session while it runs. The file is only
# scanned, never repaired. The last line of the log is DONE, or FATAL with the error.
param(
    # The PST to scan. Use a copy on a local disk that Outlook has never opened, as Outlook changes
    # the file when it mounts it.
    [Parameter(Mandatory = $true)][string]$Pst,
    # The log file to write.
    [Parameter(Mandatory = $true)][string]$Log,
    # How many seconds to wait for the scan to finish.
    [Parameter(Mandatory = $true)][int]$Timeout
)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, Microsoft.VisualBasic
Set-Content $Log "scanpst of $Pst"
function Note($s) { Add-Content $Log $s }

try {
    $exe = Get-ChildItem 'C:\Program Files\Microsoft Office', 'C:\Program Files (x86)\Microsoft Office' -Recurse -Filter SCANPST.EXE -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $exe) { throw 'SCANPST.EXE was not found; it is installed with classic Outlook' }

    # The tool writes its log next to the file, with the same name
    $scanLog = [IO.Path]::ChangeExtension($Pst, '.log')
    if (Test-Path $scanLog) { Remove-Item $scanLog -Force }

    $process = Start-Process $exe.FullName -PassThru
    $element = [System.Windows.Automation.AutomationElement]
    $scope = [System.Windows.Automation.TreeScope]
    $any = [System.Windows.Automation.Condition]::TrueCondition
    $ofProcess = New-Object System.Windows.Automation.PropertyCondition($element::ProcessIdProperty, $process.Id)

    # The tool's controls are not standard ones: they only expose their text, so they are found by it
    function Texts() {
        foreach ($window in $element::RootElement.FindAll($scope::Children, $ofProcess)) {
            foreach ($e in $window.FindAll($scope::Descendants, $any)) {
                if ($e.Current.Name) { $e.Current.Name -replace '&', '' }
            }
        }
    }
    function Shows($pattern) { @(Texts | Where-Object { $_ -match $pattern }).Count -gt 0 }

    $ready = $false
    for ($i = 0; $i -lt 30 -and -not $ready; $i++) { Start-Sleep 1; $ready = Shows '^Start$' }
    if (-not $ready) { throw 'The Inbox Repair Tool window did not appear' }

    # The file name box has the focus when the window opens; Alt+S is the Start button
    [Microsoft.VisualBasic.Interaction]::AppActivate($process.Id)
    Start-Sleep 1
    [System.Windows.Forms.SendKeys]::SendWait(($Pst -replace '([+^%~(){}\[\]])', '{$1}'))
    Start-Sleep 1
    [System.Windows.Forms.SendKeys]::SendWait('%s')
    Start-Sleep 3

    # The result page is the one offering a repair; an error shows as a dialog with an OK button
    $finished = $false
    for ($i = 0; $i -lt $Timeout -and -not $finished; $i++) {
        Start-Sleep 1
        $finished = (Shows '^Repair$') -or (Shows '^OK$')
    }
    if (-not $finished) { throw "The scan did not finish within $Timeout seconds" }

    Note 'verdict:'
    Texts | Where-Object { $_ -match 'found|error|inconsisten|cannot|not recogni' } | ForEach-Object { ($_ -split "`r?`n") | Where-Object { $_.Trim() } | ForEach-Object { Note ("  " + $_.Trim()) } }

    if (Test-Path $scanLog) {
        $lines = Get-Content $scanLog | Where-Object { $_.Trim() }
        Note 'flagged log lines (!! is an error scanpst would repair, ?? is an action it would take):'
        $flagged = @($lines | Where-Object { $_ -match '!!|\?\?' } | ForEach-Object { $_.Trim() })
        if ($flagged.Count -eq 0) { Note '  (none)' } else { $flagged | Group-Object | ForEach-Object { Note ("  " + $_.Count + " x " + $_.Name) } }
        Note 'full log:'
        $lines | ForEach-Object { Note ("  | " + $_) }
    }
    else {
        Note 'scanpst wrote no log file'
    }
    Note 'DONE'
}
catch {
    Note ('FATAL: ' + $_.Exception.Message)
}
finally {
    Get-Process SCANPST -ErrorAction SilentlyContinue | Stop-Process -Force
}
