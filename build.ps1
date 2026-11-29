# Builds dist/PadBridge.exe (single file, no .NET install required)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet publish src\PadBridge\PadBridge.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
Write-Host "`nDone: $PSScriptRoot\dist\PadBridge.exe"
