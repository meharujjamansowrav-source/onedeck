# Builds the Microsoft Store package (OneDeck.msix) with the packaging API that ships with Windows. No SDK needed.
# -Name, -Publisher and -PublisherName must be the values Partner Center shows under "Product identity".
# The package is unsigned: the Store signs it after certification.
param(
    [string]$Name = 'OneDeck.Test',
    [string]$Publisher = 'CN=OneDeck-Test',
    [string]$PublisherName = 'OneDeck',
    [string]$Version = '1.0.0.0',
    [string]$Client   # Google client file to build in, as in build.ps1
)
$ErrorActionPreference = 'Stop'
$app = Split-Path $PSScriptRoot
$dir = Join-Path $PSScriptRoot 'package'   # the unpacked package
$msix = Join-Path $PSScriptRoot 'OneDeck.msix'
New-Item -ItemType Directory -Force "$dir\Assets" | Out-Null

& "$app\build.ps1" -Out "$dir\OneDeck.exe" -Client $Client | Out-Null

Add-Type -AssemblyName System.Drawing
# The last picture in app.ico is a 256 px PNG; the icon's directory says where it starts.
$ico = [IO.File]::ReadAllBytes("$app\src\app.ico")
$entry = 6 + 16 * ([BitConverter]::ToUInt16($ico, 4) - 1)
$big = [Drawing.Image]::FromStream((New-Object IO.MemoryStream $ico, ([BitConverter]::ToInt32($ico, $entry + 12)), ([BitConverter]::ToInt32($ico, $entry + 8))))
function Save-Logo([int]$size, [double]$fill, [string]$file) {
    $b = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($b); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $s = [int]($size * $fill); $o = [int](($size - $s) / 2)
    $g.DrawImage($big, $o, $o, $s, $s); $g.Dispose()
    $b.Save("$dir\Assets\$file", [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}
Save-Logo 300 0.6 'Square150x150Logo.png'
Save-Logo 88 1 'Square44x44Logo.png'
Save-Logo 100 1 'StoreLogo.png'
$big.Dispose()

$e = { param($s) [Security.SecurityElement]::Escape($s) }
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
         IgnorableNamespaces="uap rescap">
  <Identity Name="$(& $e $Name)" Publisher="$(& $e $Publisher)" Version="$Version" ProcessorArchitecture="x64"/>
  <Properties>
    <DisplayName>OneDeck</DisplayName>
    <PublisherDisplayName>$(& $e $PublisherName)</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.18362.0" MaxVersionTested="10.0.26100.0"/>
  </Dependencies>
  <Resources><Resource Language="bn-BD"/></Resources>
  <Applications>
    <Application Id="OneDeck" Executable="OneDeck.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="OneDeck" Description="Many browser profiles in one window" BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png"/>
    </Application>
  </Applications>
  <Capabilities><rescap:Capability Name="runFullTrust"/></Capabilities>
</Package>
"@
[IO.File]::WriteAllText("$dir\AppxManifest.xml", $manifest, (New-Object Text.UTF8Encoding $false))

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

[StructLayout(LayoutKind.Sequential)]
public struct PackageSettings { public int ForceZip32; public IntPtr HashMethod; }

[ComImport, Guid("9099e33b-246f-41e4-881a-008eb613f858"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPackageWriter
{
    void AddPayloadFile([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string type, int compression, IStream input);
    void Close(IStream manifest);
}

[ComImport, Guid("beb94909-e451-438b-b5a7-d79e767b75d8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPackageFactory { IPackageWriter CreatePackageWriter(IStream output, ref PackageSettings settings); }

public static class Msix
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IntPtr template, out IStream stream);
    [DllImport("urlmon.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void CreateUri(string uri, uint flags, IntPtr reserved, out IntPtr result);

    static IStream Read(string file) { IStream s; SHCreateStreamOnFileEx(file, 0x20, 0, false, IntPtr.Zero, out s); return s; }

    // files: package path, content type, file on disk
    public static void Write(string output, string manifest, string[][] files)
    {
        IStream o; SHCreateStreamOnFileEx(output, 0x1011, 0x80, true, IntPtr.Zero, out o);
        var settings = new PackageSettings();
        CreateUri("http://www.w3.org/2001/04/xmlenc#sha256", 0, IntPtr.Zero, out settings.HashMethod);
        var factory = (IPackageFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("5842a140-ff9f-4166-8f5c-62f5b7b0c781")));
        try
        {
            var w = factory.CreatePackageWriter(o, ref settings);
            foreach (var f in files) { var s = Read(f[2]); w.AddPayloadFile(f[0], f[1], 1, s); Marshal.ReleaseComObject(s); }
            var m = Read(manifest);
            w.Close(m); // also checks the manifest
            o.Commit(0);
            Marshal.ReleaseComObject(m); Marshal.ReleaseComObject(w);
        }
        finally { Marshal.Release(settings.HashMethod); Marshal.ReleaseComObject(o); }
    }
}
'@
$files = @(, [string[]]('OneDeck.exe', 'application/x-msdownload', "$dir\OneDeck.exe"))
foreach ($n in 'Square150x150Logo.png', 'Square44x44Logo.png', 'StoreLogo.png') { $files += , [string[]]("Assets\$n", 'image/png', "$dir\Assets\$n") }
[Msix]::Write($msix, "$dir\AppxManifest.xml", [string[][]]$files)
Write-Output "Built OneDeck.msix ($([int]((Get-Item $msix).Length / 1KB)) KB) as $Name $Version"
