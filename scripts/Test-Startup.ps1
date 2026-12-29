$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path "$PSScriptRoot/../artifacts/app/PaperLoom.exe").Path
$first = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
try {
    Start-Sleep -Seconds 6
    if ($first.HasExited) {
        Get-Content -LiteralPath "$PSScriptRoot/../artifacts/app/startup.log" -ErrorAction SilentlyContinue
        throw "Initial launch exited with $($first.ExitCode)"
    }
    $second = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
    if (-not $second.WaitForExit(15000)) { throw 'The second instance did not exit.' }
    if ($second.ExitCode -ne 0 -or $first.HasExited) { throw "Second launch returned $($second.ExitCode)" }
    Write-Host 'The original process remains, the second process exited.'
} finally {
    if (-not $first.HasExited) { [void]$first.CloseMainWindow() }
}
