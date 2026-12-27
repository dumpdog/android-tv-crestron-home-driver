# Builds the Utility and produces pkg-out\CompanionExtension_AndroidTV_<DriverVersion>.pkg
# Usage: .\build-pkg.ps1 -ManifestUtil <ManifestUtil.exe (25.0.33 nupkg tools\net48) or ManifestUtil.dll (29.x tools\net8.0\any)>
# Android TV Pairing Utility extension driver.
param([Parameter(Mandatory)][string]$ManifestUtil)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location (Join-Path $PSScriptRoot 'src/Utility')

dotnet build -c Release
if ($LASTEXITCODE) { throw 'build failed' }

$bin = (Resolve-Path bin\Release\net472).Path
$out = Join-Path $PSScriptRoot 'pkg-out'
New-Item -ItemType Directory -Force $out | Out-Null

# SDK 25 ships a net48 ManifestUtil.exe (no --validate); SDK 29 ships a net8 ManifestUtil.dll.
if ($ManifestUtil -like '*.dll') {
    dotnet $ManifestUtil --validate --file "$bin\CompanionExtension_AndroidTV.dll" --lib $bin
    if ($LASTEXITCODE) { throw 'validation failed' }
    dotnet $ManifestUtil --file "$bin\CompanionExtension_AndroidTV.dll" --lib $bin --output $out
} else {
    & $ManifestUtil -v --file "$bin\CompanionExtension_AndroidTV.dll" --lib $bin --output $out
}
if ($LASTEXITCODE) { throw 'packaging failed' }

# ManifestUtil writes backslash entry names; normalize to forward slashes.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$pkg = Join-Path $out 'CompanionExtension_AndroidTV.pkg'
$zip = [IO.Compression.ZipFile]::Open($pkg, 'Update')
foreach ($e in @($zip.Entries)) {
    if ($e.FullName -match '\\') {
        $n = $zip.CreateEntry(($e.FullName -replace '\\', '/'))
        $s = $e.Open(); $d = $n.Open(); $s.CopyTo($d); $d.Close(); $s.Close()
        $e.Delete()
    }
}
$zip.Dispose()

$zip = [IO.Compression.ZipFile]::OpenRead($pkg)
$zip.Entries | ForEach-Object FullName
$zip.Dispose()

# Final name carries the driver version from the manifest.
$manifest = Get-Item (Join-Path $root 'src/Utility/PairingUtility.json')
$version = (Get-Content $manifest.FullName -Raw | ConvertFrom-Json).CrestronSerialDeviceApi.GeneralInformation.DriverVersion
$versioned = Join-Path $out ('CompanionExtension_AndroidTV_' + $version + '.pkg')
Move-Item -Force $pkg $versioned
Write-Host "Wrote $versioned"
