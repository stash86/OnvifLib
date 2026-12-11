using OnvifLib.Probe;
using SkiaSharp;

namespace OnvifLib.Tests;

public class SnapshotFileTests : IDisposable
{
  private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

  [Theory]
  [InlineData(SKEncodedImageFormat.Jpeg, "application/octet-stream", ".exe")]
  [InlineData(SKEncodedImageFormat.Png, "image/jpeg", "../untrusted.txt")]
  [InlineData(SKEncodedImageFormat.Jpeg, null, null)]
  public async Task SavesTheFormatInTheBytesRegardlessOfResponseMetadata(
    SKEncodedImageFormat format, string? mime, string? extension)
  {
    var directory = Path.Combine(_root.FullName, "images");
    var image = new ImageResult { Data = Encode(format), MimeType = mime, Extension = extension };

    var path = await SnapshotFile.SaveAsync(directory, "snapshot-fixture", image, CancellationToken.None);

    Assert.Equal(directory, Path.GetDirectoryName(Path.GetFullPath(path)));
    Assert.Equal(format == SKEncodedImageFormat.Png ? ".png" : ".jpeg", Path.GetExtension(path));
    Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
    Assert.Equal(image.Data, await File.ReadAllBytesAsync(path));
    using var stream = File.OpenRead(path);
    using var codec = SKCodec.Create(stream);
    Assert.NotNull(codec);
    Assert.Equal(format, codec.EncodedFormat);
    using var decoded = SKBitmap.Decode(codec);
    Assert.NotNull(decoded);
    Assert.Equal((3, 2), (decoded.Width, decoded.Height));
  }

  [Fact]
  public async Task RefusesNonImageBytesEvenWhenBothImageHintsLookValid()
  {
    var image = new ImageResult { Data = "plain text camera response"u8.ToArray(), MimeType = "image/png", Extension = ".png" };
    await Assert.ThrowsAsync<InvalidDataException>(() =>
      SnapshotFile.SaveAsync(_root.FullName, "snapshot-fixture", image, CancellationToken.None));
    Assert.Empty(_root.GetFileSystemInfos());
  }

  [Theory]
  [InlineData(SKEncodedImageFormat.Jpeg)]
  [InlineData(SKEncodedImageFormat.Png)]
  public async Task RejectsARecognizableHeaderWithoutAnyImagePixels(SKEncodedImageFormat format)
  {
    var data = Encode(format);
    // Keep the format and dimension headers, stopping at the start of the pixel data.
    int end;
    if (format == SKEncodedImageFormat.Png)
    {
      int idat = data.AsSpan().IndexOf("IDAT"u8);
      Assert.True(idat > 0);
      end = idat + 4;
    }
    else
    {
      int scan = data.AsSpan().IndexOf(new byte[] { 0xff, 0xda });
      Assert.True(scan > 0);
      end = scan + 2 + (data[scan + 2] << 8) + data[scan + 3];
    }
    var image = new ImageResult { Data = data[..end], MimeType = "image/jpeg", Extension = ".jpg" };
    await Assert.ThrowsAsync<InvalidDataException>(() =>
      SnapshotFile.SaveAsync(_root.FullName, "snapshot-fixture", image, CancellationToken.None));
    Assert.Empty(_root.GetFileSystemInfos());
  }

  [Fact]
  public async Task ConcurrentSavesPreserveTheExistingFileAndPublishDistinctSnapshots()
  {
    const string stem = "snapshot-fixture";
    var existing = Path.Combine(_root.FullName, stem + ".png");
    await File.WriteAllTextAsync(existing, "existing file");
    var image = new ImageResult { Data = Encode(SKEncodedImageFormat.Png) };

    var paths = await Task.WhenAll(
      SnapshotFile.SaveAsync(_root.FullName, stem, image, CancellationToken.None),
      SnapshotFile.SaveAsync(_root.FullName, stem, image, CancellationToken.None));

    Assert.NotEqual(paths[0], paths[1]);
    Assert.Equal("existing file", await File.ReadAllTextAsync(existing));
    Assert.Equal(3, _root.GetFileSystemInfos().Length);
    foreach (var path in paths)
    {
      Assert.Equal(".png", Path.GetExtension(path));
      using var bitmap = SKBitmap.Decode(path);
      Assert.NotNull(bitmap);
      Assert.Equal((3, 2), (bitmap.Width, bitmap.Height));
    }
  }

  [Fact]
  public async Task CanceledSaveLeavesNoOutputOrTemporaryFiles()
  {
    var image = new ImageResult { Data = Encode(SKEncodedImageFormat.Png) };
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      SnapshotFile.SaveAsync(_root.FullName, "snapshot-fixture", image, new CancellationToken(canceled: true)));
    Assert.Empty(_root.GetFileSystemInfos());
  }

  [Fact]
  public async Task RejectsOversizedImageDimensionsBeforePublishing()
  {
    // A single row crosses the side limit with only 32 KiB of source pixels.
    var image = new ImageResult { Data = Encode(SKEncodedImageFormat.Png, 8193, 1) };
    await Assert.ThrowsAsync<InvalidDataException>(() =>
      SnapshotFile.SaveAsync(_root.FullName, "snapshot-fixture", image, CancellationToken.None));
    Assert.Empty(_root.GetFileSystemInfos());
  }

  [Theory]
  [InlineData("../sibling/camera")]
  [InlineData(@"..\sibling\camera")]
  [InlineData("snapshot-[fe80::1%3]")]
  public async Task CameraNameProducesOneFileInsideTheChosenDirectory(string stem)
  {
    var directory = Path.Combine(_root.FullName, "snapshots");
    var sibling = _root.CreateSubdirectory("sibling");
    var image = new ImageResult { Data = Encode(SKEncodedImageFormat.Png) };

    var path = await SnapshotFile.SaveAsync(directory, stem, image, CancellationToken.None);

    Assert.Equal(directory, Path.GetDirectoryName(Path.GetFullPath(path)));
    Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
    Assert.DoesNotContain(':', Path.GetFileName(path));
    Assert.DoesNotContain('\\', Path.GetFileName(path));
    Assert.Equal(".png", Path.GetExtension(path));
    Assert.Empty(sibling.GetFileSystemInfos());
  }

  private static byte[] Encode(SKEncodedImageFormat format, int width = 3, int height = 2)
  {
    using var bitmap = new SKBitmap(width, height);
    bitmap.Erase(SKColors.DarkGreen);
    using var bytes = bitmap.Encode(format, 95);
    return bytes.ToArray();
  }

  public void Dispose() => _root.Delete(recursive: true);
}
