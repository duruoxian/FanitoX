param(
    [Parameter(Mandatory)][string]$Executable,
    [string]$Output = 'artifacts/resource-sample.json',
    [ValidateRange(10, 3600)][int]$DurationSeconds = 60,
    [ValidateRange(1, 120)][int]$WarmupSeconds = 15,
    [string]$Label = 'demo-hidden'
)

$ErrorActionPreference = 'Stop'
$executablePath = (Resolve-Path -LiteralPath $Executable).Path
$outputPath = [IO.Path]::GetFullPath($Output)
$samples = [Collections.Generic.List[object]]::new()
$benchmark = $null
try {
    # Demo mode never opens hardware or changes fan control. Do not use --exit:
    # that command would also signal a user's independently running real instance.
    $benchmark = Start-Process -FilePath $executablePath -ArgumentList '--demo' -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds $WarmupSeconds
    $benchmark.Refresh()
    if ($benchmark.HasExited) { throw 'Demo instance exited; close an existing demo before measuring.' }
    $lastCpu = $benchmark.TotalProcessorTime.TotalMilliseconds
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lastTime = 0.0
    while ($watch.Elapsed.TotalSeconds -lt $DurationSeconds) {
        Start-Sleep -Seconds 5
        $benchmark.Refresh()
        if ($benchmark.HasExited) { throw 'Demo instance exited during measurement.' }
        $now = $watch.Elapsed.TotalSeconds
        $cpu = $benchmark.TotalProcessorTime.TotalMilliseconds
        $samples.Add([pscustomobject][ordered]@{
            elapsedSeconds = [Math]::Round($now, 2)
            cpuPercent = [Math]::Round(($cpu - $lastCpu) / (($now - $lastTime) * 1000) / [Environment]::ProcessorCount * 100, 4)
            privateMiB = [Math]::Round($benchmark.PrivateMemorySize64 / 1MB, 2)
            workingSetMiB = [Math]::Round($benchmark.WorkingSet64 / 1MB, 2)
            handles = $benchmark.HandleCount
            threads = $benchmark.Threads.Count
        })
        $lastCpu = $cpu
        $lastTime = $now
    }
    $report = [pscustomobject][ordered]@{
        label = $Label
        capturedUtc = [DateTime]::UtcNow.ToString('o')
        executable = $executablePath
        logicalProcessors = [Environment]::ProcessorCount
        warmupSeconds = $WarmupSeconds
        durationSeconds = [Math]::Round($watch.Elapsed.TotalSeconds, 2)
        cpuPercentMean = [Math]::Round(($samples | Measure-Object -Property cpuPercent -Average).Average, 4)
        privateMiBMean = [Math]::Round(($samples | Measure-Object -Property privateMiB -Average).Average, 2)
        samples = $samples
    }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
    [IO.File]::WriteAllText($outputPath, ($report | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    $report | Select-Object label, cpuPercentMean, privateMiBMean, durationSeconds | Format-List
    Write-Output "Saved $outputPath"
}
finally {
    if ($null -ne $benchmark -and -not $benchmark.HasExited) {
        Stop-Process -Id $benchmark.Id
    }
    if ($null -ne $benchmark) { $benchmark.Dispose() }
}
