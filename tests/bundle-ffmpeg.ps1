# Windows packaging regression. Run with the repository's .NET and WiX SDKs installed.
$ErrorActionPreference = 'Stop'
$samples = Join-Path $PSScriptRoot '..\samples'
$bundler = Join-Path $samples 'OnvifLib.Gui.Setup\bundle-ffmpeg.ps1'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $tempRoot ('onviflib-ffmpeg-' + [guid]::NewGuid())
$publish = Join-Path $scratch 'publish output'
$sidecar = Join-Path $publish 'ffmpeg\ffmpeg.exe'
$cache = Join-Path $scratch 'ffmpeg-cache\ffmpeg-win64-lgpl.zip'

try {
  $source = New-Item -ItemType Directory -Path "$scratch\fixture\bin"
  $null = New-Item -ItemType Directory -Path (Split-Path $sidecar)
  $null = New-Item -ItemType File -Path "$publish\OnvifLib.Gui.exe"
  $fixture = Join-Path $source.FullName 'ffmpeg.exe'
  Set-Content -LiteralPath $fixture -Value 'inert pinned fixture'
  $exeSha = (Get-FileHash -LiteralPath $fixture).Hash
  $zip = Join-Path $scratch 'upstream.zip'
  Compress-Archive -Path $source.FullName -DestinationPath $zip
  $url = ([uri]$zip).AbsoluteUri
  $archiveSha = (Get-FileHash -LiteralPath $zip).Hash
  $archivePins = @("-p:FfmpegWinX64Url=$url", "-p:FfmpegWinX64Sha256=$archiveSha")
  $pins = $archivePins + "-p:FfmpegWinX64ExeSha256=$exeSha"
  $out = $publish.Replace('\', '/') + '/'

  # A fresh download of this fixture fails the pin. Only resuming at the saved offset
  # produces the original ZIP, so this checks real curl continuation without a network.
  $bytes = [IO.File]::ReadAllBytes($zip)
  $prefix = [byte[]]$bytes[0..31]
  $resumeSource = Join-Path $scratch 'tail.zip'
  $bytes[0] = 0
  [IO.File]::WriteAllBytes($resumeSource, $bytes)
  $resumeUrl = ([uri]$resumeSource).AbsoluteUri
  $null = New-Item -ItemType Directory -Path (Split-Path $cache)
  $partial = "$cache.$($archiveSha.ToLowerInvariant()).part"
  $missingUrl = ([uri](Join-Path $scratch 'missing.zip')).AbsoluteUri

  # Older builds saved the interrupted transfer under the final cache name.
  [IO.File]::WriteAllBytes($cache, $prefix)
  $prefixHash = (Get-FileHash -LiteralPath $cache).Hash
  Set-Content -LiteralPath $sidecar -Value 'previous output'
  $previousSha = (Get-FileHash -LiteralPath $sidecar).Hash
  try {
    & $bundler -DestinationDir $publish -Url $missingUrl -Sha256 $archiveSha -ExeSha256 $exeSha
    throw 'An interrupted download must fail the build.'
  } catch {
    if ($_.Exception.Message -notlike '*curl failed to download ffmpeg*') { throw }
  }
  if ((Get-FileHash -LiteralPath $partial).Hash -ne $prefixHash -or
      (Get-FileHash -LiteralPath $sidecar).Hash -ne $previousSha) {
    throw 'A failed transfer must preserve the partial download and installed executable.'
  }

  # The saved partial must take precedence over an older cached ZIP.
  Set-Content -LiteralPath $cache -Value 'unrelated cached data'
  & $bundler -DestinationDir $publish -Url $resumeUrl -Sha256 $archiveSha -ExeSha256 $exeSha
  if ((Get-FileHash -LiteralPath $cache).Hash -ne $archiveSha -or
      (Get-FileHash -LiteralPath $sidecar).Hash -ne $exeSha -or (Test-Path -LiteralPath $partial)) {
    throw 'A resumed download must publish the verified ZIP and executable.'
  }

  # Interrupted after verification but before the atomic rename.
  Move-Item -LiteralPath $cache -Destination $partial
  & $bundler -DestinationDir $publish -Url $missingUrl -Sha256 $archiveSha
  if ((Get-FileHash -LiteralPath $cache).Hash -ne $archiveSha) { throw 'A completed transfer must work offline.' }

  # A bad prefix yields a checksum mismatch. An oversized one cannot be resumed by curl.
  foreach ($size in @(32, ($bytes.Length + 1))) {
    Remove-Item -LiteralPath $cache
    [IO.File]::WriteAllBytes($partial, [byte[]]::new($size))
    & $bundler -DestinationDir $publish -Url $url -Sha256 $archiveSha
    if ((Get-FileHash -LiteralPath $cache).Hash -ne $archiveSha) {
      throw 'A corrupt or oversized partial must be replaced by a clean download.'
    }
  }

  Remove-Item -LiteralPath $cache
  # Exercise both real entry points, including their target conditions and argument quoting.
  Set-Content -LiteralPath $sidecar -Value 'old publish'
  dotnet msbuild "$samples\OnvifLib.Gui\OnvifLib.Gui.csproj" -nologo -t:BundleFfmpegAfterPublish `
    '-p:RuntimeIdentifier=win-x64' "-p:PublishDir=$out" @pins
  if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $sidecar).Hash -ne $exeSha) {
    throw 'Publishing over a stale FFmpeg must install the verified executable.'
  }

  Set-Content -LiteralPath $sidecar -Value 'old MSI payload'
  dotnet msbuild "$samples\OnvifLib.Gui.Setup\OnvifLib.Gui.Setup.wixproj" -nologo -t:BundleFfmpeg `
    "-p:GuiPublishDir=$out" @pins
  if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $sidecar).Hash -ne $exeSha) {
    throw 'Building the MSI over a stale FFmpeg must install the verified executable.'
  }

  Set-Content -LiteralPath $sidecar -Value 'old custom publish'
  dotnet msbuild "$samples\OnvifLib.Gui\OnvifLib.Gui.csproj" -nologo -t:BundleFfmpegAfterPublish `
    '-p:RuntimeIdentifier=win-x64' "-p:PublishDir=$out" @archivePins
  if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $sidecar).Hash -ne $exeSha) {
    throw 'A custom archive pin must work without an executable digest.'
  }

  # A fresh publish can still install using the original archive-only script interface.
  Remove-Item -LiteralPath $sidecar
  & $bundler -DestinationDir $publish -Url $url -Sha256 $archiveSha
  if ((Get-FileHash -LiteralPath $sidecar).Hash -ne $exeSha) { throw 'A fresh publish must install FFmpeg.' }

  Remove-Item -LiteralPath $cache
  & $bundler -DestinationDir $publish -Url $url -Sha256 $archiveSha -ExeSha256 $exeSha
  if (Test-Path -LiteralPath $cache) { throw 'A matching published executable should work without an archive.' }

  $wrongSha = '0' * 64
  [IO.File]::WriteAllBytes($partial, $prefix)
  Copy-Item -LiteralPath $zip -Destination $cache
  foreach ($invalid in @(
    @{ archive = $wrongSha; exe = ''; error = 'archive checksum mismatch' }
    @{ archive = $archiveSha; exe = $wrongSha; error = 'executable checksum mismatch' }
  )) {
    Set-Content -LiteralPath $sidecar -Value 'previous output'
    $previousSha = (Get-FileHash -LiteralPath $sidecar).Hash
    try {
      & $bundler -DestinationDir $publish -Url $url -Sha256 $invalid.archive -ExeSha256 $invalid.exe
      throw 'The bundler accepted an incorrect checksum.'
    } catch {
      if ($_.Exception.Message -notlike "*$($invalid.error)*") { throw }
    }
    if ((Get-FileHash -LiteralPath $sidecar).Hash -ne $previousSha -or
        (Get-FileHash -LiteralPath $cache).Hash -ne $archiveSha -or
        (Get-FileHash -LiteralPath $partial).Hash -ne $prefixHash -or
        (Test-Path -LiteralPath "$cache.$wrongSha.part")) {
      throw 'A checksum failure must preserve the previous executable, verified ZIP and other downloads.'
    }
  }
} finally {
  $resolved = [IO.Path]::GetFullPath($scratch)
  if ((Split-Path $resolved -Parent) -ne $tempRoot.TrimEnd('\', '/') -or
      (Split-Path $resolved -Leaf) -notlike 'onviflib-ffmpeg-*') { throw "Unexpected test directory $resolved" }
  if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
