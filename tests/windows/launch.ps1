param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path $Executable).Path
$folder = Split-Path $exe

function Wait-ForSettings($process) {
    for ($i = 0; $i -lt 50; $i++) {
        $process.Refresh()
        if ($process.HasExited) { throw "The app exited before opening settings ($($process.ExitCode))." }
        if ($process.MainWindowTitle -eq 'Talk Password Fill') { return }
        Start-Sleep -Milliseconds 200
    }
    throw 'Talk Password Fill settings did not become visible.'
}

$clock = [Diagnostics.Stopwatch]::StartNew()
$foreground = Start-Process -FilePath $exe -WorkingDirectory $folder -PassThru
try {
    Wait-ForSettings $foreground
    Write-Host "Settings opened $($clock.ElapsedMilliseconds) ms after launch."
} finally {
    Stop-Process -Id $foreground.Id -ErrorAction SilentlyContinue
    $foreground.WaitForExit()
}

$background = Start-Process -FilePath $exe -WorkingDirectory $folder -ArgumentList '--background' -PassThru
try {
    Start-Sleep -Seconds 3
    $background.Refresh()
    if ($background.HasExited -or $background.MainWindowHandle -ne 0) {
        throw 'The background process exited or showed settings without user input.'
    }
    $clock.Restart()
    $secondLaunch = Start-Process -FilePath $exe -WorkingDirectory $folder -PassThru
    try {
        Wait-ForSettings $background
        Write-Host "The running copy showed settings $($clock.ElapsedMilliseconds) ms after the second launch."
        if (!$secondLaunch.WaitForExit(9000) -or $secondLaunch.ExitCode -ne 0) {
            throw 'The second launch did not hand off to the existing instance.'
        }
    } finally {
        Stop-Process -Id $secondLaunch.Id -ErrorAction SilentlyContinue
    }
} finally {
    Stop-Process -Id $background.Id -ErrorAction SilentlyContinue
}
Write-Host 'Manual start, background start, and reopening the running copy passed.'
