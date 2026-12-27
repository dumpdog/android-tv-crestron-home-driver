# Tests, builds and packages Android TV Hub to pkg-out\<DriverVersion>\AndroidTvHub.pkg (does NOT deploy).
# Bump DriverVersion in src\Driver\AndroidTvHubDriver.json and <Version> in AndroidTvHub.Driver.csproj together before every hardware test.
# Needs the net8 ManifestUtil tool: dotnet tool install -g Crestron.DeviceDrivers.ManifestUtil.Tool --version 29.0.10
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$driver = Join-Path $root 'src\Driver'
$manifestText = [IO.File]::ReadAllText((Join-Path $driver 'AndroidTvHubDriver.json'))
$version = ($manifestText | ConvertFrom-Json).GeneralInformation.DriverVersion
$projectVersion = ([xml][IO.File]::ReadAllText((Join-Path $driver 'AndroidTvHub.Driver.csproj'))).Project.PropertyGroup.Version
if ("$projectVersion".Trim() -ne $version) { throw "AndroidTvHubDriver.json says $version but AndroidTvHub.Driver.csproj says $projectVersion" }
if (-not (Test-Path (Join-Path $root 'src\Web\index.html'))) { throw 'src\Web\index.html is missing: the driver would have no setup page' }

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'tests\Hub.Tests\Hub.Tests.csproj'); if ($LASTEXITCODE) { throw 'Hub.Tests failed' }
}
dotnet build (Join-Path $driver 'AndroidTvHub.Driver.csproj') -c Release; if ($LASTEXITCODE) { throw 'build failed' }
$bin = (Resolve-Path (Join-Path $driver 'bin\Release\net472')).Path

& manifestutil --validate --file "$bin\AndroidTvHub.dll" --lib $bin
if ($LASTEXITCODE) { throw 'ManifestUtil validate failed' }

$stage = Join-Path $env:TEMP ('atvhubstage_' + [guid]::NewGuid().ToString('N'))
$out = Join-Path $root "pkg-out\$version"
$pkg = Join-Path $out 'AndroidTvHub.pkg'
try {
    New-Item -ItemType Directory -Force (Join-Path $stage 'IncludeInPkg\Translations') | Out-Null
    Copy-Item "$bin\AndroidTvHub.dll" $stage
    Copy-Item (Join-Path $driver 'IncludeInPkg\Translations\en-US.json') (Join-Path $stage 'IncludeInPkg\Translations')
    New-Item -ItemType Directory -Force $out | Out-Null
    if (Test-Path $pkg) { Remove-Item $pkg }
    & manifestutil -v --file "$stage\AndroidTvHub.dll" --lib $bin --output $out
    if ($LASTEXITCODE) { throw 'ManifestUtil failed' }
}
finally { if (Test-Path $stage) { Remove-Item -Recurse -Force $stage } }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($pkg, [System.IO.Compression.ZipArchiveMode]::Update)
try {
    foreach ($entry in @($archive.Entries)) {
        if ($entry.FullName -match '\\') {
            $new = $archive.CreateEntry(($entry.FullName -replace '\\', '/'))
            $src = $entry.Open(); $dst = $new.Open(); $src.CopyTo($dst); $dst.Close(); $src.Close(); $entry.Delete()
        }
    }
}
finally { $archive.Dispose() }
$archive = [System.IO.Compression.ZipFile]::OpenRead($pkg)
try { $names = @($archive.Entries | ForEach-Object { $_.FullName }) } finally { $archive.Dispose() }
if ($names -match '\\') { throw 'the package still has backslash entry names' }
if (-not ($names -like '*Translations/en-US.json')) { throw 'the package has no translations' }
Write-Host "Entries: $($names -join ', ')"
Write-Host "SHA256: $((Get-FileHash $pkg -Algorithm SHA256).Hash)"
Write-Host "Wrote $pkg"
