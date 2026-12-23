<#
.SYNOPSIS
  Builds, tests and packages Bench. Needs Windows and the .NET 10 SDK.
.EXAMPLE
  .\build.ps1
.EXAMPLE
  .\build.ps1 -CertificateThumbprint 0123ABCD...
#>
param(
    # Thumbprint of a code signing certificate in the current user's store. Without it the output is unsigned.
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
# The packaging tool targets an older .NET; let it run on the installed one.
$env:DOTNET_ROLL_FORWARD = 'Major'

function Invoke-Tool {
    $command, $arguments = $args
    $arguments = @($arguments | ForEach-Object { $_ })
    & $command @arguments
    if ($LASTEXITCODE -ne 0) { throw "$command failed with exit code $LASTEXITCODE" }
}

function Get-SignTool {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $tool = Get-ChildItem $kits -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq 'x64' } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $tool) { throw 'signtool.exe was not found. Install the Windows SDK.' }
    $tool.FullName
}

function Add-Signature([string[]]$Files) {
    if (-not $CertificateThumbprint) { return }
    Invoke-Tool (Get-SignTool) sign /sha1 $CertificateThumbprint /fd SHA256 /td SHA256 /tr $TimestampUrl $Files
}

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$output = Join-Path $PSScriptRoot 'artifacts'
$app = Join-Path $output 'app'
$icon = Join-Path $PSScriptRoot 'src\Bench.App\Assets\Bench.ico'
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item $output -ItemType Directory | Out-Null

Invoke-Tool dotnet build Bench.slnx -c Release
if (-not $SkipTests) { Invoke-Tool dotnet test Bench.slnx -c Release --no-build --logger trx --results-directory (Join-Path $output 'tests') }

Invoke-Tool dotnet publish src\Bench.App\Bench.App.csproj -c Release -r win-x64 --self-contained true '-p:PublishReadyToRun=true' '-p:DebugType=none' -o $app
Add-Signature (Get-ChildItem $app -Filter 'Bench*' | Where-Object { $_.Extension -in '.exe', '.dll' } | ForEach-Object FullName)
Compress-Archive (Join-Path $app '*') (Join-Path $output "Bench-$version-x64.zip")

if (-not $SkipInstaller) {
    $extension = 'WixToolset.BootstrapperApplications.wixext'
    $msi = Join-Path $output "Bench-$version-x64.msi"
    $setup = Join-Path $output "BenchSetup-$version-x64.exe"

    Invoke-Tool dotnet tool restore
    Invoke-Tool dotnet wix extension add "$extension/5.0.2"
    Invoke-Tool dotnet wix build installer\Bench.wxs -arch x64 -pdbtype none -d "Version=$version" -d "PublishDir=$app" -d "IconFile=$icon" -o $msi
    Add-Signature $msi
    Invoke-Tool dotnet wix build installer\Setup.wxs -arch x64 -pdbtype none -ext $extension -d "Version=$version" -d "SetupDir=$PSScriptRoot\installer" -d "MsiFile=$msi" -d "IconFile=$icon" -o $setup

    if ($CertificateThumbprint) {
        # The setup engine is extracted and run on its own, so it carries its own signature.
        $engine = Join-Path $output 'engine.exe'
        Invoke-Tool dotnet wix burn detach $setup -engine $engine
        Add-Signature $engine
        Invoke-Tool dotnet wix burn reattach $setup -engine $engine -o $setup
        Add-Signature $setup
        Remove-Item $engine
    }
}

Get-ChildItem $output -File | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
} | Set-Content (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
Get-ChildItem $output -File | Format-Table Name, Length
