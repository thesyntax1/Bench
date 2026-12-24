<#
.SYNOPSIS
  Gives a build machine a device that does not exist, with two versions of a driver that does nothing.
.DESCRIPTION
  Used by smoke.ps1 to try changing the version of a driver. The packages contain only a setup file, signed with a
  certificate made on the spot. That certificate becomes trusted, so never run this on a PC that matters.
#>
param([switch]$Install, [switch]$Version, [switch]$Remove)

$ErrorActionPreference = 'Stop'
$hardware = 'Root\BenchTestDevice'
$subject = 'CN=Bench Test Driver'

function Get-Device {
    Get-PnpDevice -PresentOnly | Where-Object { $_.HardwareID -contains $hardware } | Select-Object -First 1
}

function Invoke-PnpUtil {
    $said = & pnputil.exe @args | Out-String
    # 3010 asks for a restart, 259 says that there was nothing better to install.
    if ($LASTEXITCODE -notin 0, 259, 3010) { throw "pnputil $args ended with $LASTEXITCODE. $said" }
    $said
}

if ($Version) {
    $device = Get-Device
    if ($device) { (Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_DriverVersion').Data }
    return
}

if ($Remove) {
    $device = Get-Device
    if ($device) { Invoke-PnpUtil /remove-device $device.InstanceId | Out-Null }
    Get-WindowsDriver -Online | Where-Object ProviderName -eq 'Bench Test' | ForEach-Object { Invoke-PnpUtil /delete-driver $_.Driver | Out-Null }
    Get-ChildItem Cert:\LocalMachine\Root, Cert:\LocalMachine\TrustedPublisher, Cert:\LocalMachine\My | Where-Object Subject -eq $subject | Remove-Item
    return
}

if (-not $Install) { throw 'Choose -Install, -Version or -Remove' }

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class TestDevice
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo { public int Size; public Guid Class; public uint Instance; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid type, IntPtr window);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid type, string description, IntPtr window, uint flags, ref DeviceInfo device);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DeviceInfo device, uint property, byte[] value, int size);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref DeviceInfo device);
    [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr window, string hardware, string inf, uint flags, out bool restart);

    public static void Create(string hardware, string inf)
    {
        var type = new Guid("4d36e97d-e325-11ce-bfc1-08002be10318");
        var set = SetupDiCreateDeviceInfoList(ref type, IntPtr.Zero);
        var device = new DeviceInfo();
        device.Size = Marshal.SizeOf(device);
        var ids = Encoding.Unicode.GetBytes(hardware + "\0\0");
        bool restart;
        if (!SetupDiCreateDeviceInfoW(set, "System", ref type, null, IntPtr.Zero, 1, ref device)) throw new Win32Exception();
        if (!SetupDiSetDeviceRegistryPropertyW(set, ref device, 1, ids, ids.Length)) throw new Win32Exception();
        if (!SetupDiCallClassInstaller(0x19, set, ref device)) throw new Win32Exception();
        if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardware, inf, 1, out restart)) throw new Win32Exception();
    }
}
'@

$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\LocalMachine\My
foreach ($name in 'Root', 'TrustedPublisher') {
    $store = [Security.Cryptography.X509Certificates.X509Store]::new($name, 'LocalMachine')
    $store.Open('ReadWrite')
    $store.Add($certificate)
    $store.Close()
}

$packages = foreach ($number in 1, 2) {
    $folder = Join-Path $env:TEMP "bench-driver-$number"
    Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
    New-Item $folder -ItemType Directory | Out-Null
    $inf = Join-Path $folder 'benchtest.inf'
    @"
[Version]
Signature = "`$WINDOWS NT`$"
Class = System
ClassGuid = {4d36e97d-e325-11ce-bfc1-08002be10318}
Provider = %Maker%
CatalogFile = benchtest.cat
DriverVer = 01/0$number/2026,$number.0.0.0
PnpLockdown = 1

[Manufacturer]
%Maker% = Models,NTamd64

[Models.NTamd64]
%Device% = Setup,$hardware

[Setup.NT]

[Setup.NT.Services]
AddService = ,0x00000002

[Strings]
Maker = "Bench Test"
Device = "Bench Test Device"
"@ | Set-Content $inf -Encoding Ascii

    # The tool of the driver kit when it is there; the catalogue of PowerShell names no version of Windows.
    $catalogue = Join-Path $folder 'benchtest.cat'
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x86\inf2cat.exe" -ErrorAction SilentlyContinue | Select-Object -Last 1
    if ($tool) {
        $said = & $tool.FullName "/driver:$folder" /os:10_X64 /uselocaltime | Out-String
        if ($LASTEXITCODE -ne 0) { throw "inf2cat ended with $LASTEXITCODE. $said" }
    }
    else { New-FileCatalog -Path $inf -CatalogFilePath $catalogue -CatalogVersion 2.0 | Out-Null }

    $signature = Set-AuthenticodeSignature $catalogue $certificate -HashAlgorithm SHA256
    if ($signature.Status -ne 'Valid') { throw "The catalogue was not signed: $($signature.StatusMessage)" }
    $inf
}

Invoke-PnpUtil /add-driver $packages[0] | Out-Null
[TestDevice]::Create($hardware, $packages[1])
$installed = & $PSCommandPath -Version
if ($installed -ne '2.0.0.0') { throw "The test device uses version '$installed'" }
