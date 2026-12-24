<#
.SYNOPSIS
  Installs the built setup, opens every page of Bench, measures it and uninstalls it again.
.DESCRIPTION
  Meant for the build machine: it needs administrator rights and an interactive desktop, and it removes an
  installed Bench. Screenshots are written to artifacts\screens.
.PARAMETER Repair
  Also damages a Windows file on purpose and lets Bench find and repair it. Takes about 20 minutes. Never use
  this on a PC that matters.
.PARAMETER Stress
  Lets the endurance test run for its shortest time, five minutes, instead of stopping it.
#>
param([int]$MeasureSeconds = 60, [switch]$Repair, [switch]$Stress)

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class TestDump
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Request { public uint Flags, Code; public UIntPtr P1, P2, P3, P4; public uint Processes, Threads; public IntPtr Handles; }

    [DllImport("ntdll.dll")] private static extern int NtSystemDebugControl(int command, ref Request request, int length, byte[] output, int size, out int written);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("psapi.dll")] private static extern bool EnumDeviceDrivers([Out] UIntPtr[] bases, int size, out int needed);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] private static extern int GetDeviceDriverFileNameW(UIntPtr address, StringBuilder name, int size);

    /// <summary>Returns the driver that the dump blames, or null without a dump when this PC has no such driver.</summary>
    /// <param name="named">Whether the file of the driver has to name its company.</param>
    public static string Write(string path, bool named)
    {
        Process.EnterDebugMode();
        var bases = new UIntPtr[4096];
        int needed, written;
        if (!EnumDeviceDrivers(bases, bases.Length * UIntPtr.Size, out needed)) throw new Win32Exception();
        string culprit = null;
        var address = UIntPtr.Zero;
        for (var i = 0; i < needed / UIntPtr.Size; i++)
        {
            var name = new StringBuilder(260);
            GetDeviceDriverFileNameW(bases[i], name, 260);
            var file = name.ToString().Replace(@"\SystemRoot", Environment.GetEnvironmentVariable("windir")).Replace(@"\??\", "");
            if (!file.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) continue;
            var company = FileVersionInfo.GetVersionInfo(file).CompanyName ?? "";
            if (company.Contains("Microsoft") || company.Trim().Length > 0 != named) continue;
            culprit = Path.GetFileName(file);
            address = bases[i];
            break;
        }

        if (culprit == null) return null;
        var handles = Marshal.AllocHGlobal(IntPtr.Size);
        Marshal.WriteIntPtr(handles, OpenThread(0x1FFFFF, false, GetCurrentThreadId()));
        var request = new Request { Code = 0xD1, P4 = new UIntPtr(address.ToUInt64() + 0x1010), Threads = 1, Handles = handles };
        var output = new byte[4 << 20];
        var status = NtSystemDebugControl(29, ref request, Marshal.SizeOf(request), output, output.Length, out written);
        if (status < 0) throw new InvalidOperationException("Windows wrote no dump: 0x" + status.ToString("X8"));
        Array.Resize(ref output, written);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, output);
        return culprit;
    }
}
'@

# The pages in the order of the navigation.
$ids = [Collections.Generic.List[string]]('overview', 'health', 'performance', 'storage', 'startup', 'processes', 'events', 'freezes', 'security', 'network', 'repair', 'updates', 'compare', 'actions', 'report', 'settings')
$screens = Join-Path (Get-Location) 'artifacts\screens'
$folder = Join-Path $env:ProgramFiles 'Bench'
$log = Join-Path $env:LOCALAPPDATA 'Bench\bench.log'
$setup = (Get-ChildItem artifacts\BenchSetup-*.exe | Select-Object -First 1).FullName
New-Item $screens -ItemType Directory -Force | Out-Null

# The log of a run cannot be read everywhere; annotations can, but only the first ten of a step are kept.
$results = [Collections.Generic.List[string]]::new()

function ConvertTo-Annotation([string]$Text) { $Text.Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A') }

function Write-Results {
    $size = [math]::Max(1, [math]::Ceiling($results.Count / 9))
    for ($i = 0; $i -lt $results.Count; $i += $size) {
        $part = $results.GetRange($i, [math]::Min($size, $results.Count - $i)) -join "`n`n"
        Write-Host "::notice title=Results $($i + 1)::$(ConvertTo-Annotation $part)"
    }
}

trap {
    Write-Host "::error title=Trial failed::$(ConvertTo-Annotation "$_`n$($_.InvocationInfo.PositionMessage)")"
    Write-Results
    exit 1
}

function Write-Result([string]$Title, [string]$Text) {
    Write-Host "== $Title`n$Text"
    $results.Add("[$Title] $($Text.Trim())")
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

function Find-ById([string]$Id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Show-Page([string]$Id) {
    $pages[$ids.IndexOf($Id)].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Seconds 1
}

function Select-Part([string]$Id) {
    (Find-ById $Id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Seconds 1
}

function Select-Item([string]$Id, [int]$Index) {
    $box = Find-ById $Id
    $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 500
    (Find-All $box ([Windows.Automation.ControlType]::ListItem))[$Index].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
}

function Set-Text($Box, [string]$Text) {
    $Box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text)
}

# The folder must not be the temporary one: its short name can contain a tilde, which is Enter for SendKeys.
function Enter-FileName([string]$Path) {
    $modal = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty, '#32770')
    Wait-For 'The file dialog' 30 { $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $modal) }
    Start-Sleep -Seconds 2
    # The box with the file name has the focus and its text is selected.
    [Windows.Forms.SendKeys]::SendWait($Path)
    Start-Sleep -Seconds 1
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')
}

function Wait-For([string]$What, [int]$Seconds, [scriptblock]$Condition) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $Condition)) {
        if ($clock.Elapsed.TotalSeconds -gt $Seconds) { throw "$What did not happen within $Seconds s. $(Get-Texts)" }
        Start-Sleep -Seconds 1
    }
}

function Invoke-Button($Button) {
    if (-not $Button) { throw 'A button is missing' }
    $Button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Get-Texts([int]$Count = 40) {
    (Find-All $window ([Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Skip $ids.Count -First $Count) -join ' | '
}

# The elevated helper is a second Bench process and ends together with its job.
function Wait-Job([string]$Title, [int]$Minutes) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Seconds 5
    Save-Screen "repair-$Title-running"
    $seen = Get-Texts 6
    while (@(Get-Process Bench).Count -gt 1) {
        if ($clock.Elapsed.TotalMinutes -gt $Minutes) { throw "$Title did not finish. $(Get-Texts)" }
        Start-Sleep -Seconds 2
    }

    Start-Sleep -Seconds 10
    Save-Screen "repair-$Title-done"
    $texts = Get-Texts
    Write-Result "Repair: $Title" "$([math]::Round($clock.Elapsed.TotalSeconds)) s`n$seen`n$texts"
    $texts
}

if ($Repair) {
    $victim = "$env:windir\System32\find.exe"
    $original = (Get-FileHash $victim).Hash
    takeown /f $victim /a | Out-Null
    icacls $victim /grant '*S-1-5-32-544:F' | Out-Null
    [IO.File]::WriteAllBytes($victim, [byte[]](1..64))
    if ((Get-FileHash $victim).Hash -eq $original) { throw 'The test file could not be damaged' }

    "create vdisk file=$env:TEMP\bench.vhd maximum=200 type=fixed", 'attach vdisk', 'create partition primary',
        'format fs=ntfs quick label=TEST', 'assign letter=X' | Set-Content "$env:TEMP\disk.txt"
    diskpart /s "$env:TEMP\disk.txt" | Out-Null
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
$place = $window.Current.BoundingRectangle
$room = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
if ($place.Left -lt $room.Left -or $place.Top -lt $room.Top -or $place.Right -gt $room.Right -or $place.Bottom -gt $room.Bottom) { throw "The window ($place) lies outside the screen ($room)" }
$list = (Find-All $window ([Windows.Automation.ControlType]::List))[0]
$pages = Find-All $list ([Windows.Automation.ControlType]::ListItem)
if ($pages.Count -ne $ids.Count) { throw "Expected $($ids.Count) pages, found $($pages.Count)" }
$texts = for ($i = 0; $i -lt $pages.Count; $i++) {
    $pages[$i].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Seconds 4
    Save-Screen "page-$($i + 1)-$($ids[$i])"
    if ($ids[$i] -eq 'events') {
        # The last filter of the error history lists what changed on this PC.
        $filters = Find-All $window ([Windows.Automation.ControlType]::RadioButton)
        $filters[$filters.Count - 1].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 1
        Save-Screen 'page-events-changes'
    }

    $shown = Find-All $window ([Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Skip $pages.Count -First 40
    "$($i + 1): $($shown -join ' | ')"
}
Write-Result 'Pages' ($texts -join "`n")

# A window that stops reacting has to be noticed and explained without any help.
$hang = 'Add-Type -AssemblyName System.Windows.Forms; $f = [Windows.Forms.Form]::new(); $f.Text = "Hang"; $f.Add_Shown({ [Threading.Thread]::Sleep(16000); $f.Close() }); $f.ShowDialog()'
Start-Process powershell.exe '-NoProfile', '-WindowStyle', 'Hidden', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($hang))) -Wait
Show-Page 'freezes'
Wait-For 'A record of the frozen window' 20 { (Get-Texts 60) -match 'powershell' }
Save-Screen 'freeze-noticed'
Write-Result 'Freeze noticed' (Get-Texts 60)
Invoke-Button (Find-ById 'ReportFreeze')
Wait-For 'A record of the reported freeze' 30 { (Get-Texts 60) -match 'Reported by you|Sen bildirdin' }
Save-Screen 'freeze-reported'
Write-Result 'Freeze reported' (Get-Texts 60)
if ((Get-Texts 60) -match 'The window of dwm|dwm\.exe penceresi') { throw 'The window manager was blamed for the frozen window' }

Show-Page 'security'
Write-Result 'Security' (Get-Texts 70)

# Windows can write the small dump of a blue screen without one. Drivers of this PC are made the culprits: one of
# another maker, which has to be named, and one of Windows that names no company, which must not be.
$culprit = [TestDump]::Write("$env:windir\Minidump\bench-test-1.dmp", $true)
$inbox = [TestDump]::Write("$env:windir\Minidump\bench-test-2.dmp", $false)
if (-not $culprit -and -not $inbox) { throw 'This PC has no driver to test with' }
Show-Page 'events'
$filters = Find-All $window ([Windows.Automation.ControlType]::RadioButton)
$filters[$filters.Count - 2].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
Start-Sleep -Seconds 1
$before = (Find-ById 'DumpSummary').Current.Name
Invoke-Button (Find-ById 'ReadDumps')
Wait-For 'The result of the dumps' 60 { (Get-Texts 60) -match 'DRIVER_IRQL' }
Save-Screen 'crash-dumps'
Write-Result 'Crash dumps' "Culprits: $culprit, $inbox`nBefore: $before`n$(Get-Texts 60)"
Remove-Item "$env:windir\Minidump\bench-test-*.dmp"
if ($culprit -and -not (Get-Texts 60).Contains($culprit)) { throw "$culprit was not named" }
if ($inbox -and (Get-Texts 60).Contains($inbox)) { throw "$inbox was named although it belongs to Windows" }

# Updates of Windows: a service that a tuning program has switched off is found, and a reset puts it back.
$marker = "$env:windir\SoftwareDistribution\bench-test.txt"
Set-Service BITS -StartupType Disabled
New-Item (Split-Path $marker) -ItemType Directory -Force | Out-Null
Set-Content $marker 'test'
Show-Page 'overview'
Invoke-Button (Find-ById 'Refresh')
Show-Page 'updates'
Select-Part 'PartWindows'
Wait-For 'The disabled service' 60 { (Get-Texts 60) -match 'BITS' }
Save-Screen 'updates-windows'
$before = Get-Texts 60
Invoke-Button (Find-ById 'ResetUpdates')
Start-Sleep -Seconds 1
Save-Screen 'updates-reset-confirm'
Invoke-Button (Find-ById 'Confirm')
$after = Wait-Job 'updates' 5
Write-Result 'Windows Update' "Before: $before`nAfter: $after"
if (Test-Path $marker) { throw 'The download folder was not cleared' }
if ((Get-Service BITS).StartType -eq 'Disabled') { throw 'The service is still disabled' }
if ($after -match 'BITS') { throw 'The disabled service is still reported after the reset' }
if (Get-ChildItem $env:windir -Filter 'SoftwareDistribution.bench-*') { Write-Result 'Reset' 'Windows still holds a part of the old folder' }

# Drivers: two versions of a driver without a file are installed for a device that does not exist.
$driver = & "$PSScriptRoot\testdriver.ps1" -Install
Select-Part 'PartDrivers'
Invoke-Button (Find-ById 'ReadDrivers')
Wait-For 'The older driver' 60 { Find-ById 'Driver 1.0.0.0' }
Save-Screen 'updates-drivers'
Write-Result 'Drivers' (Get-Texts 60)
Invoke-Button (Find-ById 'Driver 1.0.0.0')
Start-Sleep -Seconds 1
Save-Screen 'updates-driver-confirm'
Invoke-Button (Find-ById 'Confirm')
Wait-For 'The older driver version' 90 { (& "$PSScriptRoot\testdriver.ps1" -Version) -eq '1.0.0.0' }
Wait-For 'The newer driver as a choice' 60 { Find-ById 'Driver 2.0.0.0' }
Save-Screen 'updates-driver-older'
Show-Page 'actions'
Wait-For 'The undo button' 30 { Find-ById 'Undo DriverChanged' }
Invoke-Button (Find-ById 'Undo DriverChanged')
Wait-For 'The return to the newer driver' 90 { (& "$PSScriptRoot\testdriver.ps1" -Version) -eq '2.0.0.0' }
Start-Sleep -Seconds 8
Save-Screen 'updates-driver-undone'
Write-Result 'Driver change' "2.0.0.0 -> 1.0.0.0 -> 2.0.0.0`n$(Get-Texts 40)"
& "$PSScriptRoot\testdriver.ps1" -Remove

# Programs: old versions are installed and have to be found and updated one after the other.
$winget = "$env:LOCALAPPDATA\Microsoft\WindowsApps\winget.exe"
Show-Page 'updates'
Select-Part 'PartPrograms'
if (Test-Path $winget) {
    $old = @()
    foreach ($candidate in @('voidtools.Everything', '1.4.1.1024'), @('Notepad++.Notepad++', '8.9.1')) {
        $said = & $winget install --id $candidate[0] --exact --version $candidate[1] --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity | Out-String
        if ($LASTEXITCODE -eq 0) { $old += $candidate[0] }
        else { Write-Result "winget install $($candidate[0])" "$LASTEXITCODE $($said.Substring([Math]::Max(0, $said.Length - 400)))" }
    }

    Invoke-Button (Find-ById 'FindUpdates')
    # The button stays enabled for a moment after the click, so the list itself is awaited.
    Start-Sleep -Seconds 3
    Wait-For 'The search for updates' 180 { (Find-ById 'FindUpdates').Current.IsEnabled -and -not ($old | Where-Object { -not (Find-ById "Select $_") }) }
    Save-Screen 'updates-programs'
    $boxes = @(Find-All $window ([Windows.Automation.ControlType]::CheckBox) | Where-Object { $_.Current.AutomationId -like 'Select *' })
    $choices = foreach ($box in $boxes) {
        $toggle = $box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        "$($box.Current.AutomationId): $($toggle.Current.ToggleState)"
        if (($toggle.Current.ToggleState -eq 'On') -ne ($box.Current.AutomationId.Substring(7) -in $old)) { $toggle.Toggle() }
    }
    Write-Result 'Programs' "$(Get-Texts 20)`n$($choices -join "`n")"
    if ($old) {
        Start-Sleep -Seconds 1
        $chosen = @($boxes | Where-Object { $_.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On' }).Count
        if ($chosen -ne $old.Count) { throw "$chosen programs are selected instead of $($old.Count)" }
        Invoke-Button (Find-ById 'UpdateSelected')
        Start-Sleep -Seconds 1
        Save-Screen 'updates-program-confirm'
        Invoke-Button (Find-ById 'Confirm')
        Start-Sleep -Seconds 3
        Save-Screen 'updates-program-running'
        $running = Get-Texts 7
        Wait-For 'The update of the programs' 400 { -not ($old | Where-Object { Find-ById "Update $_" }) }
        Start-Sleep -Seconds 8
        Save-Screen 'updates-program-done'
        $left = @(Find-All $window ([Windows.Automation.ControlType]::CheckBox) | Where-Object { $_.Current.AutomationId -like 'Select *' }).Count
        $installed = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' |
            Where-Object DisplayName -match '^(Everything|Notepad\+\+)' | ForEach-Object { "$($_.DisplayName): $($_.DisplayVersion)" }
        Write-Result 'Programs updated' "$running`n$($installed -join "`n")"
        if ($installed -match ': (1\.4\.1\.1024|8\.9\.1)$') { throw "An old version is still installed: $installed" }
        if ($left -ne $boxes.Count - $old.Count) { throw "$($boxes.Count) updates before, $left after $($old.Count) were installed" }
    }
}
else { Write-Result 'Programs' "No winget on this PC. $(Get-Texts 30)" }

Show-Page 'performance'
Invoke-Button (Find-ById 'RunTest')
Start-Sleep -Seconds 3
Save-Screen 'performance-running'
Wait-For 'The end of the performance test' 180 { (Find-ById 'RunTest').Current.IsEnabled }
Start-Sleep -Seconds 1
Save-Screen 'performance-done'
$texts = Get-Texts 70
Write-Result 'Performance' $texts
if ($texts -notmatch 'steps/s|ad.m/sn') { throw 'The performance test gave no result' }
if (Get-ChildItem "$env:LOCALAPPDATA\Bench\bench-test-*") { throw 'The performance test left its file behind' }

Show-Page 'compare'
Invoke-Button (Find-ById 'CompareStart')
Wait-For 'The first measurement' 240 { Find-ById 'CompareFinish' }
Save-Screen 'compare-open'

# The shortest test. It runs to its end for releases; otherwise stopping it is tried.
Show-Page 'performance'
Select-Part 'TestStress'
Select-Item 'StressDuration' 0
Save-Screen 'stress-start'
Invoke-Button (Find-ById 'StressStart')
Start-Sleep -Seconds 2
Save-Screen 'stress-confirm'
Invoke-Button (Find-ById 'Confirm')
Start-Sleep -Seconds 45
Save-Screen 'stress-running'
Write-Result 'Endurance test running' (Get-Texts 30)
if (-not $Stress) { Invoke-Button (Find-ById 'StressStop') }
Wait-For 'The end of the endurance test' 330 { (Find-ById 'StressHeadline') -and (Find-ById 'StressStart') }
Start-Sleep -Seconds 2
Save-Screen 'stress-done'
$texts = Get-Texts 50
Write-Result 'Endurance test' $texts
if ($texts -match 'Signs of a fault' -or $texts -notmatch $(if ($Stress) { '\(5 min of full load' } else { 'You stopped the test' })) { throw 'The endurance test gave the wrong result' }
if (Get-ChildItem "$env:LOCALAPPDATA\Bench\bench-test-*") { throw 'The endurance test left its file behind' }

Show-Page 'settings'
(Find-ById 'Business').SetFocus()
Set-Text (Find-ById 'Business') 'Example PC Service'
Set-Text (Find-ById 'BusinessContact') "12 Station Road`n+44 20 7946 0000"
$logo = Join-Path $env:PUBLIC 'bench-logo.png'
$image = [Drawing.Bitmap]::new(1200, 300)
$graphics = [Drawing.Graphics]::FromImage($image)
$graphics.FillEllipse([Drawing.Brushes]::SeaGreen, 10, 10, 280, 280)
$graphics.DrawString('EXAMPLE', [Drawing.Font]::new('Segoe UI', 120, [Drawing.FontStyle]::Bold), [Drawing.Brushes]::Black, 300, 30)
$image.Save($logo)
$graphics.Dispose()
$image.Dispose()
Invoke-Button (Find-ById 'ChooseLogo')
Enter-FileName $logo
Wait-For 'The logo' 20 { Find-ById 'RemoveLogo' }
(Find-ById 'RemoveLogo').SetFocus()
Start-Sleep -Seconds 1
Save-Screen 'settings-business'

Show-Page 'compare'
Invoke-Button (Find-ById 'CompareFinish')
Wait-For 'The second measurement' 240 { Find-ById 'CompareSummary' }
Save-Screen 'compare-done'
Write-Result 'Comparison' (Get-Texts 90)
if ((Get-Texts 90) -match 'Bench\.exe') { throw 'Bench took its own speed test for a problem' }

# The service report, saved through the file dialog of Windows and printed by Edge.
$paper = Join-Path $env:PUBLIC 'bench-service.pdf'
New-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Edge' -Force | New-ItemProperty -Name HideFirstRunExperience -Value 1 -PropertyType DWord -Force | Out-Null
Set-Text (Find-ById 'Customer') 'Jane Example'
Set-Text (Find-ById 'Reference') '2026-017'
Invoke-Button (Find-ById 'CompareSave')
Enter-FileName $paper
Wait-For 'The service report' 90 { Test-Path $paper }
Start-Sleep -Seconds 12
Save-Screen 'service-report'
[Windows.Forms.SendKeys]::SendWait('{END}{UP 14}')
Start-Sleep -Seconds 2
Save-Screen 'service-report-end'
$sheets = [regex]::Matches([Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($paper)), '/Type\s*/Page\b').Count
Write-Result 'Service report' "$([math]::Round((Get-Item $paper).Length / 1KB)) KB PDF, pages: $sheets"
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force

if ($Repair) {
    Show-Page 'repair'
    Invoke-Button (Find-ById 'CheckWindows')
    if ((Wait-Job 'check' 20) -notmatch 'find\.exe') { throw 'The damaged file was not found' }

    Invoke-Button (Find-ById 'RepairWindows')
    Start-Sleep -Seconds 1
    Save-Screen 'repair-confirm'
    Invoke-Button (Find-ById 'Confirm')
    Wait-Job 'repair' 30 | Out-Null
    Write-Result 'Repaired file' "Before: $original`nAfter: $((Get-FileHash $victim).Hash), $((Get-Item $victim).Length) bytes, $((Get-AuthenticodeSignature $victim).Status)"
    if ((Get-FileHash $victim).Hash -ne $original) { throw 'The damaged file was not restored' }

    Invoke-Button (Find-ById 'Check X:')
    Start-Sleep -Seconds 1
    Invoke-Button (Find-ById 'Confirm')
    if ((Wait-Job 'disk' 5) -notmatch 'No file system errors') { throw 'The disk check gave no result' }
    if (-not (Find-ById 'Check C:')) { throw 'An unchanged drive disappeared for screen readers' }
}

Show-Page 'overview'
# It waits for the end of a test and is then made within a minute.
Wait-For 'The first weekly review' 100 { Find-ById 'ReviewHeadline' }
$scroll = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)
foreach ($area in $window.FindAll([Windows.Automation.TreeScope]::Descendants, $scroll)) {
    $pattern = $area.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if ($pattern.Current.VerticallyScrollable) { $pattern.SetScrollPercent(-1, 100) }
}
Start-Sleep -Seconds 1
Save-Screen 'overview-review'
Write-Result 'Weekly review' (Find-ById 'ReviewHeadline').Current.Name
Write-Result 'Cost with the window open' (& "$PSScriptRoot\measure.ps1" -Seconds $MeasureSeconds | Format-List | Out-String)

$bench.Refresh()
if ($bench.HasExited) { throw 'Bench closed on its own' }
$bench.CloseMainWindow() | Out-Null
if (-not $bench.WaitForExit(15000)) { throw 'Bench did not close with its window' }
if ($bench.ExitCode -ne 0) { throw "Bench ended with exit code $($bench.ExitCode)" }

# The command line writes the same report without a window.
foreach ($type in 'html', 'pdf', 'json') {
    $report = Join-Path $env:TEMP "bench-report.$type"
    $exit = (Start-Process "$folder\Bench.exe" '--report', "`"$report`"" -Wait -PassThru).ExitCode
    if ($exit -ne 0 -or (Get-Item $report).Length -lt 2000) { throw "The $type report failed with exit code $exit" }
    if ($type -ne 'pdf' -and (Get-Content $report -Raw).Contains($env:COMPUTERNAME)) { throw "The $type report contains the name of the PC" }
}

$exit = (Start-Process "$folder\Bench.exe" '--report', 'report.exe' -Wait -PassThru).ExitCode
if ($exit -ne 2) { throw "A wrong file type ended with exit code $exit" }
Write-Result 'Command line' "HTML, PDF and JSON report written, $([math]::Round((Get-Item $report).Length / 1KB)) KB JSON"

if (Test-Path $log) { throw "Bench logged errors: $(Get-Content $log -Raw)" }

Invoke-Setup '/uninstall'
if (Test-Path $folder) { throw 'Files were left behind after uninstalling' }
Write-Result 'Setup' 'Installed and uninstalled cleanly'
Write-Results
# Otherwise the exit code of the last tool would count.
exit 0
