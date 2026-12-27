# Builds the driver and produces pkg-out\CableBox_CableAndroidTV_IP_<DriverVersion>.pkg
# Usage: .\build-pkg.ps1 -ManifestUtil <ManifestUtil.exe (25.0.33 nupkg tools\net48) or ManifestUtil.dll (29.x tools\net8.0\any)>
# Classic-RAD Cable Android TV driver.
param([Parameter(Mandatory)][string]$ManifestUtil)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location (Join-Path $PSScriptRoot 'src/Driver')

dotnet build -c Release
if ($LASTEXITCODE) { throw 'build failed' }

$bin = (Resolve-Path bin\Release\net472).Path
$out = Join-Path $PSScriptRoot 'pkg-out'
New-Item -ItemType Directory -Force $out | Out-Null

# SDK 25 ships a net48 ManifestUtil.exe (no --validate); SDK 29 ships a net8 ManifestUtil.dll.
if ($ManifestUtil -like '*.dll') {
    dotnet $ManifestUtil --validate --file "$bin\CableBox_CableAndroidTV_IP.dll" --lib $bin
    if ($LASTEXITCODE) { throw 'validation failed' }
    dotnet $ManifestUtil --file "$bin\CableBox_CableAndroidTV_IP.dll" --lib $bin --output $out
} else {
    & $ManifestUtil -v --file "$bin\CableBox_CableAndroidTV_IP.dll" --lib $bin --output $out
}
if ($LASTEXITCODE) { throw 'packaging failed' }

# ManifestUtil writes backslash entry names; normalize to forward slashes.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$pkg = Join-Path $out 'CableBox_CableAndroidTV_IP.pkg'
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

# Final name carries the driver version from the manifest (src\Driver\*.json).
$manifest = Get-ChildItem (Join-Path $root 'src/Driver') -Filter *.json | Select-Object -First 1
$version = (Get-Content $manifest.FullName -Raw | ConvertFrom-Json).CrestronSerialDeviceApi.GeneralInformation.DriverVersion
$versioned = Join-Path $out ('CableBox_CableAndroidTV_IP_' + $version + '.pkg')
Move-Item -Force $pkg $versioned
Write-Host "Wrote $versioned"
