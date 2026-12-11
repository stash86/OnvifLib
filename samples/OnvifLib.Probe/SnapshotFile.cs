using OnvifLib.Samples;
using SkiaSharp;

namespace OnvifLib.Probe;

internal static class SnapshotFile
{
  internal static async Task<string> SaveAsync(string directory, string filenameStem, ImageResult image,
    CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();
    var data = image.Data;
    var extension = VerifiedExtension(data);
    cancellationToken.ThrowIfCancellationRequested();

    // The stem contains the command-line camera address, which may include IPv6
    // colons. Keep it a single portable path component and leave room for a suffix.
    var stem = new string(filenameStem.Take(220)
      .Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
    var folder = Directory.CreateDirectory(directory).FullName;

    // Claim each name with CreateNew so concurrent probes cannot overwrite a capture.
    for (int number = 1; ; number++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      var name = number == 1 ? stem + extension : $"{stem}-{number}{extension}";
      var path = Path.Combine(folder, name);
      FileStream output;
      try
      {
        output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
          bufferSize: 4096, useAsync: true);
      }
      catch (IOException) when (File.Exists(path) || Directory.Exists(path))
      {
        continue;
      }
      catch (UnauthorizedAccessException) when (Directory.Exists(path))
      {
        continue;
      }

      try
      {
        await using (output)
          await output.WriteAsync(data, cancellationToken);
        return path;
      }
      catch (Exception writeError)
      {
        try
        {
          File.Delete(path);
        }
        catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
        {
          throw new AggregateException($"Writing the snapshot failed and the partial file could not be removed: {path}",
            writeError, cleanupError);
        }
        throw;
      }
    }
  }

  private static string VerifiedExtension(byte[] data)
  {
    using var input = new MemoryStream(data, writable: false);
    using var codec = SKCodec.Create(input) ?? throw new InvalidDataException("The snapshot response is not a recognized raster image.");
    var extension = codec.EncodedFormat switch
    {
      SKEncodedImageFormat.Jpeg => ".jpeg",
      SKEncodedImageFormat.Png => ".png",
      SKEncodedImageFormat.Gif => ".gif",
      SKEncodedImageFormat.Webp => ".webp",
      SKEncodedImageFormat.Bmp => ".bmp",
      SKEncodedImageFormat.Ico => ".ico",
      SKEncodedImageFormat.Wbmp => ".wbmp",
      _ => throw new InvalidDataException($"Unsupported snapshot image format ({codec.EncodedFormat})."),
    };

    var source = codec.Info;
    SnapshotDimensions.Validate(source.Width, source.Height);
    var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888,
      source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
    using var pixels = new SKBitmap(info);
    // SKBitmap.Decode also returns a bitmap on incomplete input. Require the codec
    // to decode the snapshot pixels successfully before publishing the original bytes.
    var result = codec.GetPixels(info, pixels.GetPixels());
    if (result != SKCodecResult.Success)
      throw new InvalidDataException($"Could not decode the snapshot as {codec.EncodedFormat} ({result}).");
    return extension;
  }
}
