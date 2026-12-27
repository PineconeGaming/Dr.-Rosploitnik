# Build the downloadable self-contained Windows package (default: win-x64).
# Usage: .\publish-windows.ps1 [-Rid win-x64|win-arm64|win-x86]
param([string]$Rid = "win-x64")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$out = "dist/$Rid"
$zip = "dist/DrRosploitnik-$Rid.zip"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
if (Test-Path $zip) { Remove-Item -Force $zip }
New-Item -ItemType Directory -Force -Path "dist" | Out-Null

dotnet publish "Dr  Rosploitnik.csproj" -c Release -r $Rid --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
Remove-Item "$out/*.pdb" -ErrorAction SilentlyContinue
Copy-Item "xeno" "$out/xeno" -Recurse -Force

$stage = "dist/stage-$Rid"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item "$out/DrRosploitnik.exe" "$stage/DrRosploitnik.exe"
Copy-Item "packaging/README-Windows.txt" "$stage/README.txt"
Copy-Item "$out/xeno" "$stage/xeno" -Recurse
Compress-Archive -Path "$stage/*" -DestinationPath $zip -CompressionLevel Optimal
Remove-Item -Recurse -Force $stage

$mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "wrote $zip ($mb MB)"
