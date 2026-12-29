# Builds OneDeck.exe with the C# compiler that ships with Windows. Nothing to install.
# -Client <google-client.json> builds the Gmail setup into the app, so other PCs need no file.
param([string]$Out = "$PSScriptRoot\OneDeck.exe", [string]$Client)
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$src = Join-Path $PSScriptRoot 'src'
$refs = 'System.dll','System.Core.dll','System.Management.dll','System.Net.Http.dll','System.Security.dll','System.Web.dll','System.Web.Extensions.dll','System.Xaml.dll','Microsoft.VisualBasic.dll' | ForEach-Object { "/r:$fw\$_" }
$refs += 'PresentationCore.dll','PresentationFramework.dll','WindowsBase.dll','UIAutomationTypes.dll','UIAutomationProvider.dll' | ForEach-Object { "/r:$fw\WPF\$_" }
if ($Client) { $refs += "/resource:$Client,client.json" }
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /warn:4 `
    "/out:$Out" "/win32icon:$src\app.ico" "/resource:$src\app.ico,app.ico" "/resource:$src\logo.png,logo.png" "/win32manifest:$src\app.manifest" "/resource:$src\Main.xaml,Main.xaml" $refs "$src\*.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Output 'Built OneDeck.exe'
