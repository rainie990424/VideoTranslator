# Kills the main program without warning and checks that the engines die with it.
param([string]$AppDir)
$ids = Join-Path $env:RUNNER_TEMP "engine-ids.txt"
$app = Start-Process "$AppDir\VideoTranslator.exe" -ArgumentList "--hold", "`"$ids`"" -PassThru
for ($i = 0; $i -lt 300 -and -not (Test-Path $ids); $i++) {
    if ($app.HasExited) { throw "app exited early with $($app.ExitCode)" }
    Start-Sleep 1
}
if (-not (Test-Path $ids)) { Stop-Process -Id $app.Id -Force; throw "engines did not start" }
Start-Sleep 1
$engineIds = (Get-Content $ids).Split(" ") | ForEach-Object { [int]$_ }
$before = @(Get-Process -Id $engineIds -ErrorAction SilentlyContinue).Count
Stop-Process -Id $app.Id -Force
Start-Sleep 5
$after = @(Get-Process -Id $engineIds -ErrorAction SilentlyContinue).Count
"Crash test: $before engines running before the app was killed, $after after." | Tee-Object -FilePath crash-report.txt
if ($before -ne 2 -or $after -ne 0) { exit 1 }
