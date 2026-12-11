using Avalonia;
using Avalonia.Skia;
using OnvifLib.Gui.Infrastructure;
using SkiaSharp;

namespace OnvifLib.Tests;

[CollectionDefinition("Snapshot bitmap decoding", DisableParallelization = true)]
public sealed class SnapshotBitmapCollection { }

[Collection("Snapshot bitmap decoding")]
public class SnapshotBitmapTests
{
  [Fact]
  public void DecodesFullPreviewsAndKeepsOnlyThumbnailSizedPixels()
  {
    // The software renderer can decode bitmaps without opening a desktop window.
    SkiaPlatform.Initialize();
    var landscape = Encode(384, 216, SKEncodedImageFormat.Jpeg);
    using var full = SnapshotBitmap.Decode(landscape, thumbnail: false);
    using var thumbnail = SnapshotBitmap.Decode(landscape, thumbnail: true);
    using var thin = SnapshotBitmap.Decode(Encode(1, 384, SKEncodedImageFormat.Png), thumbnail: true);
    Assert.Equal(new PixelSize(384, 216), full.PixelSize);
    Assert.Equal(new PixelSize(192, 108), thumbnail.PixelSize);
    Assert.Equal(new PixelSize(1, 192), thin.PixelSize);
  }

  [Theory]
  [InlineData(SKEncodedImageFormat.Jpeg)]
  [InlineData(SKEncodedImageFormat.Png)]
  public void ReadsTheDimensionsFromTheImage(SKEncodedImageFormat format) =>
    Assert.Equal(new PixelSize(3, 2), SnapshotBitmap.ReadSourceSize(Encode(3, 2, format)));

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void BothDisplayPathsRejectAnOverlongSideBeforeCreatingABitmap(bool thumbnail)
  {
    // One row occupies only 32 KiB. No display or oversized pixel allocation is needed.
    var encoded = Encode(8193, 1, SKEncodedImageFormat.Png);
    Assert.Throws<InvalidDataException>(() => SnapshotBitmap.Decode(encoded, thumbnail));
  }

  [Fact]
  public void UnrecognizedDataIsRejectedBeforeCreatingABitmap() =>
    Assert.Throws<InvalidDataException>(() => SnapshotBitmap.Decode([1, 2, 3], thumbnail: false));

  [Theory]
  [InlineData(7680, 4320)]
  [InlineData(8192, 4096)]
  public void EightKAndTheExactPixelLimitAreAccepted(int width, int height) =>
    Assert.Equal(new PixelSize(width, height), SnapshotBitmap.ValidateDimensions(width, height));

  [Theory]
  [InlineData(8192, 4097)]
  [InlineData(1, 8193)]
  [InlineData(0, 1)]
  [InlineData(1, -1)]
  [InlineData(int.MaxValue, int.MaxValue)]
  public void InvalidGeometryIsRejectedWithoutAllocatingPixels(int width, int height) =>
    Assert.Throws<InvalidDataException>(() => SnapshotBitmap.ValidateDimensions(width, height));

  [Theory]
  [InlineData(3840, 2160, 192, 108)]
  [InlineData(2160, 3840, 108, 192)]
  [InlineData(8192, 1, 192, 1)]
  [InlineData(1, 8192, 1, 192)]
  [InlineData(80, 60, 80, 60)]
  public void ThumbnailFitsBothAxesAndNeverUpscales(int width, int height, int expectedWidth, int expectedHeight) =>
    Assert.Equal(new PixelSize(expectedWidth, expectedHeight), SnapshotBitmap.ThumbnailSize(new PixelSize(width, height)));

  private static byte[] Encode(int width, int height, SKEncodedImageFormat format)
  {
    using var bitmap = new SKBitmap(width, height);
    bitmap.Erase(SKColors.Black);
    using var data = bitmap.Encode(format, 95);
    return data.ToArray();
  }
}
