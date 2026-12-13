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
    if ((Get-FileHash -LiteralPath $sidecar).Hash -ne $previousSha) {
      throw 'A checksum failure must preserve the previous executable.'
    }
  }
} finally {
  $resolved = [IO.Path]::GetFullPath($scratch)
  if ((Split-Path $resolved -Parent) -ne $tempRoot.TrimEnd('\', '/') -or
      (Split-Path $resolved -Leaf) -notlike 'onviflib-ffmpeg-*') { throw "Unexpected test directory $resolved" }
  if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
