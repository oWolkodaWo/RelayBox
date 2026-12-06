# build-release.ps1 — clean RelayBox release archive.
# The archive contains NO ProxiFyre / Zapret / driver binaries:
# the user downloads the latest engines via buttons inside the app.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root

# Fallback for environments without Program Files env vars (MSYS etc.).
if (-not $env:ProgramData)  { $env:ProgramData = 'C:\ProgramData' }
if (-not $env:ProgramFiles) { $env:ProgramFiles = 'C:\Program Files' }
if (-not ${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} = 'C:\Program Files (x86)' }
if (-not $env:ProgramW6432) { $env:ProgramW6432 = 'C:\Program Files' }

$dotnet = 'dotnet'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $dotnet = 'C:\Program Files\dotnet\dotnet.exe'
}

$version = '1.0.3'
$out = Join-Path $root 'release\RelayBox'
$zip = Join-Path $root "release\RelayBox-v$version-win-x64.zip"

Write-Host '==> Publishing self-contained single file (win-x64, compressed)...'
& $dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $out
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Write-Host '==> Cleaning and preparing folder structure...'
Remove-Item (Join-Path $out '*.pdb') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $out 'proxigui-settings.json') -ErrorAction SilentlyContinue
Remove-Item (Join-Path $out 'cache') -Recurse -ErrorAction SilentlyContinue
# Empty engine folders: filled via in-app download buttons.
New-Item -ItemType Directory -Force (Join-Path $out 'core')   | Out-Null
New-Item -ItemType Directory -Force (Join-Path $out 'zapret') | Out-Null

Write-Host '==> Packing archive...'
Remove-Item $zip -ErrorAction SilentlyContinue

# Compress-Archive пропускает пустые папки — собираем ZIP вручную,
# чтобы core\ и zapret\ гарантированно попали в архив.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$fs = [System.IO.File]::Open($zip, 'Create')
try {
    $archive = New-Object System.IO.Compression.ZipArchive($fs, 'Create')
    try {
        Get-ChildItem $out -Recurse -Force | ForEach-Object {
            $rel = $_.FullName.Substring($out.Length + 1).Replace('\', '/')
            if ($_.PSIsContainer) {
                if (-not (Get-ChildItem $_.FullName -Force)) {
                    $archive.CreateEntry("$rel/") | Out-Null
                }
            } else {
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $_.FullName, $rel) | Out-Null
            }
        }
    } finally {
        $archive.Dispose()
    }
} finally {
    $fs.Dispose()
}

$sizeMB = [math]::Round((Get-Item $zip).Length / 1MB, 1)
$exe = Join-Path $out 'RelayBox.exe'
$exeMB = if (Test-Path $exe) { [math]::Round((Get-Item $exe).Length / 1MB, 1) } else { 0 }
Write-Host ''
Write-Host "Done: $zip ($sizeMB MB)"
Write-Host "RelayBox.exe: $exeMB MB"
