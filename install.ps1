# Installs OneDeck for the current user: copies the app and adds Desktop and Start menu shortcuts.
# Run it again to update. Profiles in %USERPROFILE%\OneDeck are never touched.
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:USERPROFILE 'OneDeck\App'
$exe = Join-Path $app 'OneDeck.exe'
New-Item -ItemType Directory -Force $app | Out-Null
Get-ChildItem $app -Filter 'OneDeck-old-*.exe' | ForEach-Object { try { Remove-Item $_.FullName -ErrorAction Stop } catch { } }
# A running copy can be renamed but not overwritten; it keeps working until it is closed.
if (Test-Path $exe) { Move-Item $exe (Join-Path $app ("OneDeck-old-{0:yyyyMMddHHmmss}.exe" -f (Get-Date))) }
Copy-Item (Join-Path $PSScriptRoot 'OneDeck.exe') $exe
$shell = New-Object -ComObject WScript.Shell
foreach ($folder in [Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs')) {
    $link = $shell.CreateShortcut((Join-Path $folder 'OneDeck.lnk'))
    $link.TargetPath = $exe; $link.WorkingDirectory = $app; $link.Description = 'OneDeck'; $link.Save()
    Write-Output "Shortcut: $folder\OneDeck.lnk"
}
Write-Output "OneDeck installed: $exe"
