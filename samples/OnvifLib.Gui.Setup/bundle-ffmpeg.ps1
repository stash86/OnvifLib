# Downloads the pinned LGPL ffmpeg.exe next to a win-x64 publish folder.
# Used by the WiX project (and the GUI AfterPublish on Windows) so an install
# never starts with "ffmpeg not found".
param(
  [Parameter(Mandatory = $true)][string]$DestinationDir,
  [Parameter(Mandatory = $true)][string]$Url,
  [Parameter(Mandatory = $true)][string]$Sha256,
  [string]$CacheDir = '',
  [ValidatePattern('^([0-9a-fA-F]{64})?$')][string]$ExeSha256
)

$ErrorActionPreference = 'Stop'
$DestinationDir = $DestinationDir.Trim().Trim("'", '"').TrimEnd('\', '/')
$DestinationDir = [IO.Path]::GetFullPath($DestinationDir)

$outDir = Join-Path $DestinationDir 'ffmpeg'
$destBin = Join-Path $outDir 'ffmpeg.exe'
if ($ExeSha256 -and (Test-Path -LiteralPath $destBin -PathType Leaf) -and
    (Get-FileHash -Algorithm SHA256 -LiteralPath $destBin).Hash -eq $ExeSha256) {
  Write-Host "Using verified ffmpeg: $destBin"
  return
}

if (-not $CacheDir) {
  $CacheDir = Join-Path (Split-Path $DestinationDir -Parent) 'ffmpeg-cache'
}
$CacheDir = [IO.Path]::GetFullPath($CacheDir)
New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
$archive = Join-Path $CacheDir 'ffmpeg-win64-lgpl.zip'

$expected = $Sha256.ToLowerInvariant()
$needDownload = $true
if (Test-Path -LiteralPath $archive) {
  Write-Host "Checking cached archive..."
  $cached = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash
  if ($cached -eq $expected) {
    Write-Host "Using cached ffmpeg archive: $archive"
    $needDownload = $false
  }
  else {
    Write-Host "Cached archive checksum mismatch; re-downloading."
    Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
  }
}

if ($needDownload) {
  $curl = Get-Command curl.exe -ErrorAction Stop
  Write-Host "Downloading ffmpeg (LGPL)..."
  # Resume + retries: GitHub drops mid-transfer on slow links (curl 18).
  & $curl.Source --fail --location --retry 8 --retry-all-errors --retry-delay 3 --continue-at - --output $archive $Url
  if ($LASTEXITCODE -ne 0) {
    throw "curl failed to download ffmpeg (exit $LASTEXITCODE)."
  }
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$pending = Join-Path $outDir ([IO.Path]::GetRandomFileName())
try {
  # A concurrent publish can update the cache. Hash and extract from the same read-locked file.
  $stream = [IO.File]::OpenRead($archive)
  try {
    $actual = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash
    if ($actual -eq $expected) {
      $stream.Position = 0
      $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
      try {
        $exe = $zip.Entries | Where-Object { $_.Name -eq 'ffmpeg.exe' } | Select-Object -First 1
        if (-not $exe) { throw 'The archive downloaded, but it did not contain ffmpeg.exe.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($exe, $pending)
      } finally {
        $zip.Dispose()
      }
    }
  } finally {
    $stream.Dispose()
  }
  if ($actual -ne $expected) {
    Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
    throw "ffmpeg archive checksum mismatch (expected $expected, got $actual). Deleted the cache; rebuild to download again."
  }
  if ($ExeSha256 -and (Get-FileHash -Algorithm SHA256 -LiteralPath $pending).Hash -ne $ExeSha256) {
    throw 'ffmpeg executable checksum mismatch. Check that the archive and executable pins refer to the same build.'
  }
  # Stage on the destination volume so a failed extraction or replacement preserves the old file.
  if ([IO.File]::Exists($destBin)) {
    [IO.File]::Replace($pending, $destBin, [NullString]::Value)
  } else {
    [IO.File]::Move($pending, $destBin)
  }
} finally {
  [IO.File]::Delete($pending)
}
@(
  'Bundled ffmpeg is an LGPL build from BtbN/FFmpeg-Builds (n8.1.x).'
  'Source and licenses: https://github.com/BtbN/FFmpeg-Builds'
  'The OnvifLib.Gui app itself is MIT; this binary is LGPL.'
) | Set-Content -LiteralPath (Join-Path $outDir 'README.txt') -Encoding utf8

Write-Host "ffmpeg ready: $destBin"
