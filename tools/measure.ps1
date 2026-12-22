<#
.SYNOPSIS
  Measures what a running Bench costs: private memory, working set and CPU over a period.
.DESCRIPTION
  Start Bench, leave it in the state to be measured (window open, minimised or in the tray), then run this script.
#>
param([int]$Seconds = 120)

$ErrorActionPreference = 'Stop'
$process = Get-Process Bench | Select-Object -First 1
$cpuBefore = $process.TotalProcessorTime
$clock = [Diagnostics.Stopwatch]::StartNew()
$samples = while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
    Start-Sleep -Seconds 2
    $process.Refresh()
    [pscustomobject]@{ Private = $process.PrivateMemorySize64 / 1MB; WorkingSet = $process.WorkingSet64 / 1MB }
}
$cpu = ($process.TotalProcessorTime - $cpuBefore).TotalSeconds

[pscustomobject]@{
    Seconds             = [math]::Round($clock.Elapsed.TotalSeconds)
    PrivateAverageMB    = [math]::Round(($samples.Private | Measure-Object -Average).Average, 1)
    PrivateMaximumMB    = [math]::Round(($samples.Private | Measure-Object -Maximum).Maximum, 1)
    WorkingSetAverageMB = [math]::Round(($samples.WorkingSet | Measure-Object -Average).Average, 1)
    CpuPercent          = [math]::Round(100 * $cpu / $clock.Elapsed.TotalSeconds / [Environment]::ProcessorCount, 2)
}
