# Builds the exe and creates dist/PadBridge-Setup.exe (requires Inno Setup 6: winget install JRSoftware.InnoSetup)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
& .\build.ps1
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found. Install with: winget install JRSoftware.InnoSetup' }
& $iscc installer\PadBridge.iss
Write-Host "`nDone: $PSScriptRoot\dist\PadBridge-Setup.exe"
