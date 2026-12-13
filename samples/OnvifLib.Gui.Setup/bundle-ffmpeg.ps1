# Downloads the pinned LGPL ffmpeg.exe next to a win-x64 publish folder.
# Used by the WiX project (and the GUI AfterPublish on Windows) so an install
# never starts with "ffmpeg not found".
param(
  [Parameter(Mandatory = $true)][string]$DestinationDir,
  [Parameter(Mandatory = $true)][string]$Url,
  [Parameter(Mandatory = $true)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$Sha256,
  [string]$CacheDir = '',
  [ValidatePattern('^([0-9a-fA-F]{64})?$')][string]$ExeSha256
)

$ErrorActionPreference = 'Stop'

function Save-FfmpegDownload([string]$Path, [string]$ExpectedHash, [string]$SourceUrl) {
  # A previous build may have stopped between completing the download and publishing the ZIP.
  if ([IO.File]::Exists($Path) -and (Get-FileHash -LiteralPath $Path).Hash -eq $ExpectedHash) {
    return
  }

  $curl = Get-Command curl.exe -ErrorAction Stop
  $restarted = $false
  $retries = 8
  while ($true) {
    $resuming = [IO.File]::Exists($Path) -and (Get-Item -LiteralPath $Path).Length -gt 0
    if ($resuming) {
      Write-Host 'Resuming ffmpeg download...'
    } else {
      Write-Host 'Downloading ffmpeg (LGPL)...'
    }

    # curl's built-in retry can roll back bytes from a failed attempt. Start each
    # attempt at the current file length, including retries within the same build.
    $status = & $curl.Source --fail --location --connect-timeout 30 --max-time 1800 `
      --continue-at - --output $Path --write-out '%{http_code}' -- $SourceUrl
    $code = $LASTEXITCODE
    if ($code -eq 0) {
      $actual = (Get-FileHash -LiteralPath $Path).Hash
      if ($actual -eq $ExpectedHash) { return }
      $failure = "ffmpeg archive checksum mismatch (expected $ExpectedHash, got $actual)."
    } elseif ($code -in 33, 36 -or $status -eq '416') {
      $failure = "Unable to resume ffmpeg download (curl exit $code, response $status)."
    } else {
      # Retry connection and transfer failures, including a truncated response (curl 18).
      $transferFailed = $code -in 5, 6, 7, 16, 18, 28, 52, 55, 56, 92
      $serverBusy = $status -in 408, 429, 500, 502, 503, 504, 522, 524
      if ($retries -eq 0 -or -not ($transferFailed -or $serverBusy)) {
        throw "curl failed to download ffmpeg (exit $code, response $status). Rebuild to retry."
      }
      Write-Host "ffmpeg download interrupted (curl exit $code, response $status). Retrying in 3 seconds."
      $retries--
      Start-Sleep -Seconds 3
      continue
    }

    # A bad prefix or a server without range support gets one clean attempt.
    [IO.File]::Delete($Path)
    if (-not $resuming -or $restarted) { throw $failure }
    Write-Host "$failure Restarting from the beginning."
    $restarted = $true
  }
}

function Publish-VerifiedFile([string]$Staged, [string]$Destination) {
  if ([IO.File]::Exists($Destination)) {
    [IO.File]::Replace($Staged, $Destination, [NullString]::Value)
  } else {
    [IO.File]::Move($Staged, $Destination)
  }
}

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
$partial = "$archive.$expected.part"

if ([IO.File]::Exists($archive) -and (Get-FileHash -LiteralPath $archive).Hash -eq $expected) {
  Write-Host "Using cached ffmpeg archive: $archive"
} else {
  # GUI and MSI builds can share a cache. Only one writer may append or replace a file at a time.
  $lock = [IO.FileStream]::new("$archive.lock", [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite,
    [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
  try {
    # Older builds wrote partial data directly to the ZIP. Keep it intact until
    # the resumed file passes the new pin, as it could also be a different build.
    if ([IO.File]::Exists($archive) -and -not [IO.File]::Exists($partial)) {
      [IO.File]::Copy($archive, $partial)
    }
    Save-FfmpegDownload $partial $expected $Url
    Publish-VerifiedFile $partial $archive
  } finally {
    $lock.Dispose()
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
    if ($actual -ne $expected) {
      throw "ffmpeg archive checksum mismatch (expected $expected, got $actual)."
    }
    $stream.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
      $exe = $zip.Entries | Where-Object { $_.Name -eq 'ffmpeg.exe' } | Select-Object -First 1
      if (-not $exe) { throw 'The archive downloaded, but it did not contain ffmpeg.exe.' }
      [IO.Compression.ZipFileExtensions]::ExtractToFile($exe, $pending)
    } finally {
      $zip.Dispose()
    }
  } finally {
    $stream.Dispose()
  }
  if ($ExeSha256 -and (Get-FileHash -Algorithm SHA256 -LiteralPath $pending).Hash -ne $ExeSha256) {
    throw 'ffmpeg executable checksum mismatch. Check that the archive and executable pins refer to the same build.'
  }
  # Stage on the destination volume so a failed extraction or replacement preserves the old file.
  Publish-VerifiedFile $pending $destBin
} finally {
  [IO.File]::Delete($pending)
}
@(
  'Bundled ffmpeg is an LGPL build from BtbN/FFmpeg-Builds (n8.1.x).'
  'Source and licenses: https://github.com/BtbN/FFmpeg-Builds'
  'The OnvifLib.Gui app itself is MIT; this binary is LGPL.'
) | Set-Content -LiteralPath (Join-Path $outDir 'README.txt') -Encoding utf8

Write-Host "ffmpeg ready: $destBin"
