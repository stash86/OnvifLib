using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace OnvifLib.Gui.Infrastructure;

internal static class SnapshotBitmap
{
  private const int MaxSide = 8192;
  private const int MaxPixels = 32 * 1024 * 1024;
  private const int ThumbnailSide = 192; // Twice the sidebar tile width for high-DPI displays.

  internal static Bitmap Decode(byte[] data, bool thumbnail)
  {
    var source = ReadSourceSize(data);
    var target = thumbnail ? ThumbnailSize(source) : source;
    using var stream = new MemoryStream(data, writable: false);
    if (source == target) return new Bitmap(stream);

    // Avalonia's DecodeToWidth/Height truncates the other axis. For a very thin image
    // this can request a zero-size bitmap. Scale those rows or columns to one pixel.
    if (target.Width == 1 || target.Height == 1)
    {
      using var full = new Bitmap(stream);
      return full.CreateScaledBitmap(target);
    }
    return source.Width >= source.Height
      ? Bitmap.DecodeToWidth(stream, target.Width)
      : Bitmap.DecodeToHeight(stream, target.Height);
  }

  internal static PixelSize ReadSourceSize(byte[] data)
  {
    // DecodeBounds reads the header using the same Skia codecs as Avalonia's desktop
    // bitmap decoder. A compressed byte limit alone does not bound pixel allocation.
    var info = SKBitmap.DecodeBounds(data);
    return ValidateDimensions(info.Width, info.Height);
  }

  internal static PixelSize ValidateDimensions(int width, int height)
  {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("Could not read the snapshot's image dimensions.");
    if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
      throw new InvalidDataException($"Snapshot dimensions {width} × {height} exceed the display limit of {MaxSide} per side and {MaxPixels:N0} pixels.");
    return new PixelSize(width, height);
  }

  internal static PixelSize ThumbnailSize(PixelSize source)
  {
    int longest = Math.Max(source.Width, source.Height);
    if (longest <= ThumbnailSide) return source;
    return new PixelSize(Math.Max(1, source.Width * ThumbnailSide / longest),
      Math.Max(1, source.Height * ThumbnailSide / longest));
  }
}
