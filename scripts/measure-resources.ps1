param(
    [Parameter(Mandatory)][string]$Executable,
    [string]$Output = 'artifacts/resource-sample.json',
    [ValidateSet('Hidden', 'Compact', 'Strip', 'Detailed')][string]$View = 'Hidden',
    [ValidateRange(10, 14400)][int]$DurationSeconds = 60,
    [ValidateRange(1, 120)][int]$WarmupSeconds = 15,
    [ValidateRange(1, 60)][int]$IntervalSeconds = 5,
    [string]$Label = 'demo'
)

$ErrorActionPreference = 'Stop'
$executablePath = (Resolve-Path -LiteralPath $Executable).Path
$assemblyPath = [IO.Path]::ChangeExtension($executablePath, '.dll')
if (-not (Test-Path -LiteralPath $assemblyPath) -or
    -not [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($assemblyPath)).Contains('DemoSessionOptions')) {
    throw 'This executable does not support isolated demo sessions. Build the current Windows project first.'
}
$outputPath = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
$samplePath = $outputPath + '.samples.jsonl'
[IO.File]::WriteAllText($samplePath, '', [Text.UTF8Encoding]::new($false))
$sessionId = [Guid]::NewGuid().ToString('N')
$sessionDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "Fanito\demo-sessions\$sessionId"
$statePath = Join-Path $sessionDirectory 'session.json'
$samples = [Collections.Generic.List[object]]::new()
$benchmark = $null
$failure = $null
$watch = [Diagnostics.Stopwatch]::new()
$state = $null
$report = [ordered]@{
    status = 'starting'
    label = $Label
    view = $View
    capturedUtc = [DateTime]::UtcNow.ToString('o')
    executable = $executablePath
    assemblySha256 = (Get-FileHash -LiteralPath $assemblyPath -Algorithm SHA256).Hash
    operatingSystem = [Environment]::OSVersion.VersionString
    sessionId = $sessionId
    sessionDirectory = $sessionDirectory
    sampleLog = $samplePath
    logicalProcessors = [Environment]::ProcessorCount
    warmupSeconds = $WarmupSeconds
    requestedDurationSeconds = $DurationSeconds
    intervalSeconds = $IntervalSeconds
}
function Save-Report {
    $temporaryPath = $outputPath + '.tmp'
    [IO.File]::WriteAllText($temporaryPath, ($report | ConvertTo-Json -Depth 7), [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($temporaryPath, $outputPath, $true)
}
Save-Report
try {
    # Separate events and data keep both a real instance and the ordinary demo untouched.
    $windowStyle = if ($View -eq 'Hidden') { 'Hidden' } else { 'Normal' }
    $benchmark = Start-Process -FilePath $executablePath -ArgumentList @('--demo', "--demo-session=$sessionId", "--demo-view=$View") -PassThru -WindowStyle $windowStyle
    $report.processId = $benchmark.Id
    Save-Report
    Start-Sleep -Seconds $WarmupSeconds
    $benchmark.Refresh()
    if ($benchmark.HasExited) { throw 'Isolated demo exited during warmup.' }
    if (-not (Test-Path -LiteralPath $statePath)) { throw 'Isolated demo did not confirm its startup state.' }
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    $expectedStyle = if ($View -eq 'Hidden') { 'Compact' } else { $View }
    if ($state.processId -ne $benchmark.Id -or $state.session -ne $sessionId -or -not $state.demo -or
        $state.style -ne $expectedStyle -or $state.visible -ne ($View -ne 'Hidden') -or
        $state.detailedViewCreated -ne ($View -eq 'Detailed')) {
        throw 'The running demo did not match the requested process, visibility or style.'
    }
    $report.confirmedState = $state
    $report.status = 'running'
    Save-Report
    $lastCpu = $benchmark.TotalProcessorTime.TotalMilliseconds
    $watch.Start()
    $lastTime = 0.0
    while ($watch.Elapsed.TotalSeconds -lt $DurationSeconds) {
        $remainingMs = [Math]::Max(1, [Math]::Ceiling(($DurationSeconds - $watch.Elapsed.TotalSeconds) * 1000))
        Start-Sleep -Milliseconds ([int][Math]::Min($IntervalSeconds * 1000, $remainingMs))
        $benchmark.Refresh()
        if ($benchmark.HasExited) { throw 'Demo instance exited during measurement.' }
        $now = $watch.Elapsed.TotalSeconds
        $cpu = $benchmark.TotalProcessorTime.TotalMilliseconds
        $sample = [pscustomobject][ordered]@{
            elapsedSeconds = [Math]::Round($now, 3)
            cpuPercent = [Math]::Round(($cpu - $lastCpu) / (($now - $lastTime) * 1000) / [Environment]::ProcessorCount * 100, 4)
            privateMiB = [Math]::Round($benchmark.PrivateMemorySize64 / 1MB, 2)
            workingSetMiB = [Math]::Round($benchmark.WorkingSet64 / 1MB, 2)
            handles = $benchmark.HandleCount
            threads = $benchmark.Threads.Count
        }
        $samples.Add($sample)
        [IO.File]::AppendAllText($samplePath, ($sample | ConvertTo-Json -Compress) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
        $lastCpu = $cpu
        $lastTime = $now
    }
    $report.status = 'completed'
}
catch {
    $failure = $_
    $report.status = 'failed'
    $report.error = $_.Exception.Message
}
finally {
    $watch.Stop()
    if ($null -ne $benchmark) {
        if (-not $benchmark.HasExited) {
            $exitSignal = $null
            try {
                $exitSignal = [Threading.EventWaitHandle]::OpenExisting("Fanito.Demo.Session$sessionId.Exit")
                $exitSignal.Set() | Out-Null
                $report.gracefulExit = $benchmark.WaitForExit(10000)
            }
            catch { $report.gracefulExit = $false }
            finally { if ($null -ne $exitSignal) { $exitSignal.Dispose() } }
            if (-not $benchmark.HasExited) {
                # This Process object belongs to the exact child started above; never use --exit.
                Stop-Process -Id $benchmark.Id
                $benchmark.WaitForExit()
            }
        }
        $report.exitCode = $benchmark.ExitCode
        $benchmark.Dispose()
    }
    $report.durationSeconds = [Math]::Round($watch.Elapsed.TotalSeconds, 3)
    if ($samples.Count -gt 0) {
        $report.cpuPercentMean = [Math]::Round(($samples | Measure-Object -Property cpuPercent -Average).Average, 4)
        $report.privateMiBMean = [Math]::Round(($samples | Measure-Object -Property privateMiB -Average).Average, 2)
        $report.privateMiBChange = [Math]::Round($samples[$samples.Count - 1].privateMiB - $samples[0].privateMiB, 2)
        $report.handleChange = $samples[$samples.Count - 1].handles - $samples[0].handles
    }
    $logPath = Join-Path $sessionDirectory 'log.txt'
    $report.applicationErrors = @(if (Test-Path -LiteralPath $logPath) {
        Get-Content -LiteralPath $logPath | Where-Object { $_ -match 'fatal:|ui:|poll:|task:|failed:' }
    })
    if ($report.status -eq 'completed' -and ($report.applicationErrors.Count -gt 0 -or
        $report.exitCode -ne 0 -or -not $report.gracefulExit)) {
        $report.status = 'failed'
        $report.error = 'Demo logged an error or did not shut down cleanly; inspect the session log.'
        $failure = [InvalidOperationException]::new($report.error)
    }
    $report.samples = $samples
    Save-Report
}
[pscustomobject]$report | Select-Object status, label, view, cpuPercentMean, privateMiBMean, privateMiBChange, handleChange, durationSeconds | Format-List
Write-Output "Saved $outputPath"
if ($null -ne $failure) { throw $failure }
