<#
.SYNOPSIS
  Installs the built setup, opens every page of Bench, measures it and uninstalls it again.
.DESCRIPTION
  Meant for the build machine: it needs administrator rights and an interactive desktop, and it removes an
  installed Bench. Screenshots are written to artifacts\screens.
#>
param([int]$MeasureSeconds = 60)

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms

$screens = Join-Path (Get-Location) 'artifacts\screens'
$folder = Join-Path $env:ProgramFiles 'Bench'
$log = Join-Path $env:LOCALAPPDATA 'Bench\bench.log'
$setup = (Get-ChildItem artifacts\BenchSetup-*.exe | Select-Object -First 1).FullName
New-Item $screens -ItemType Directory -Force | Out-Null

# Notices appear on the summary page of the run.
function Write-Result([string]$Title, [string]$Text) {
    Write-Host "::notice title=$Title::$($Text.Trim().Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A'))"
}

function Invoke-Setup([string]$Switch) {
    $exit = (Start-Process $setup $Switch, '/quiet', '/norestart' -Wait -PassThru).ExitCode
    if ($exit -ne 0) { throw "Setup $Switch failed with exit code $exit" }
}

function Find-All($Element, $Type) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $Type)
    $Element.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Save-Screen([string]$Name) {
    $bounds = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
    $graphics = [Drawing.Graphics]::FromImage($image)
    $graphics.CopyFromScreen($bounds.Location, [Drawing.Point]::Empty, $bounds.Size)
    $image.Save((Join-Path $screens "$Name.png"))
    $graphics.Dispose()
    $image.Dispose()
}

Invoke-Setup '/install'
if (-not (Test-Path "$folder\Bench.exe")) { throw 'Bench.exe was not installed' }

$clock = [Diagnostics.Stopwatch]::StartNew()
$bench = Start-Process "$folder\Bench.exe" -PassThru
while ($bench.MainWindowHandle -eq 0) {
    if ($bench.HasExited -or $clock.Elapsed.TotalSeconds -gt 60) { throw "Bench showed no window. $(Get-Content $log -Raw -ErrorAction SilentlyContinue)" }
    Start-Sleep -Milliseconds 50
    $bench.Refresh()
}
Write-Result 'Start' "Window after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s"
Start-Sleep -Seconds 15

$window = [Windows.Automation.AutomationElement]::FromHandle($bench.MainWindowHandle)
$list = (Find-All $window ([Windows.Automation.ControlType]::List))[0]
$pages = Find-All $list ([Windows.Automation.ControlType]::ListItem)
if ($pages.Count -ne 10) { throw "Expected 10 pages, found $($pages.Count)" }
$texts = for ($i = 0; $i -lt $pages.Count; $i++) {
    $pages[$i].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Seconds 4
    Save-Screen "page-$($i + 1)"
    if ($i -eq 5) {
        # The last filter of the error history lists what changed on this PC.
        $filters = Find-All $window ([Windows.Automation.ControlType]::RadioButton)
        $filters[$filters.Count - 1].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 1
        Save-Screen 'page-6-changes'
    }

    $shown = Find-All $window ([Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Skip $pages.Count -First 40
    "$($i + 1): $($shown -join ' | ')"
}
Write-Result 'Pages' ($texts -join "`n")

$pages[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
Write-Result 'Cost with the window open' (& "$PSScriptRoot\measure.ps1" -Seconds $MeasureSeconds | Format-List | Out-String)

$bench.Refresh()
if ($bench.HasExited) { throw 'Bench closed on its own' }
$bench.CloseMainWindow() | Out-Null
if (-not $bench.WaitForExit(15000)) { throw 'Bench did not close with its window' }
if ($bench.ExitCode -ne 0) { throw "Bench ended with exit code $($bench.ExitCode)" }
if (Test-Path $log) { throw "Bench logged errors: $(Get-Content $log -Raw)" }

Invoke-Setup '/uninstall'
if (Test-Path $folder) { throw 'Files were left behind after uninstalling' }
Write-Result 'Setup' 'Installed and uninstalled cleanly'
