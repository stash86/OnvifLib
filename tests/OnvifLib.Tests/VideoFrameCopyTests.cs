using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using OnvifLib.Gui.Infrastructure;

namespace OnvifLib.Tests;

public class VideoFrameCopyTests
{
  private static readonly byte[] Pixels = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

  [Theory]
  [InlineData(8)]
  [InlineData(9)]
  [InlineData(12)]
  public void CopiesEveryPixelAndLeavesPaddingAndGuardsAlone(int stride)
  {
    using var bitmap = new PinnedFramebuffer(2, 2, stride, PixelFormat.Bgra8888);
    var expected = bitmap.Bytes.ToArray();
    Pixels.AsSpan(0, 8).CopyTo(expected.AsSpan(4));
    Pixels.AsSpan(8, 8).CopyTo(expected.AsSpan(4 + stride));

    Assert.True(BgraFrameCopy.TryCopy(Pixels, 2, 2, bitmap));
    Assert.Equal(expected, bitmap.Bytes);
  }

  [Theory]
  [InlineData(15, 2, 2, 8)]
  [InlineData(17, 2, 2, 8)]
  [InlineData(16, 1, 2, 8)]
  [InlineData(16, 2, 1, 8)]
  [InlineData(16, 2, 2, 7)]
  [InlineData(16, 2, 2, 0)]
  public void IncompatibleSourceOrDestinationLeavesEveryByteUntouched(int length, int bitmapWidth, int bitmapHeight, int stride)
  {
    using var bitmap = new PinnedFramebuffer(bitmapWidth, bitmapHeight, stride, PixelFormat.Bgra8888);
    var original = bitmap.Bytes.ToArray();
    Assert.False(BgraFrameCopy.TryCopy(Enumerable.Repeat((byte)42, length).ToArray(), 2, 2, bitmap));
    Assert.Equal(original, bitmap.Bytes);
  }

  [Fact]
  public void RequiresBgra8888EvenWhenTheOtherFormatHasFourBytesPerPixel()
  {
    using var bitmap = new PinnedFramebuffer(2, 2, 8, PixelFormat.Rgba8888);
    var original = bitmap.Bytes.ToArray();
    Assert.False(BgraFrameCopy.TryCopy(Pixels, 2, 2, bitmap));
    Assert.Equal(original, bitmap.Bytes);
  }

  [Theory]
  [InlineData(2, 2, 16)]
  [InlineData(1, 1, 4)]
  [InlineData(0, 1, 0)]
  [InlineData(1, -1, 0)]
  [InlineData(65536, 65536, 0)]
  [InlineData(int.MaxValue, int.MaxValue, 0)]
  public void GeometryIsCheckedBeforeAllocation(int width, int height, int expected) =>
    Assert.Equal(expected, BgraFrameCopy.GetByteCount(width, height));

  [Fact]
  public void ByteCountAcceptsTheLastRepresentablePixel()
  {
    var maxWidth = Array.MaxLength / 4;
    Assert.Equal(maxWidth * 4, BgraFrameCopy.GetByteCount(maxWidth, 1));
    Assert.Equal(0, BgraFrameCopy.GetByteCount(maxWidth + 1, 1));
  }

  [Fact]
  public void RowAddressChecksUseNativeWidthWithoutWritingToSyntheticAddresses()
  {
    Assert.False(BgraFrameCopy.CanAddressRows(0, height: 1, rowBytes: 4, stride: 4));
    Assert.True(BgraFrameCopy.CanAddressRows(nuint.MaxValue - 12, height: 2, rowBytes: 4, stride: 9));
    Assert.False(BgraFrameCopy.CanAddressRows(nuint.MaxValue - 11, height: 2, rowBytes: 4, stride: 9));
    Assert.Equal(IntPtr.Size == 8, BgraFrameCopy.CanAddressRows(4, height: 3, rowBytes: 4, stride: int.MaxValue));
  }

  // Extra backing space keeps every test copy inside the managed allocation, even when a
  // regression ignores a length or stride check. The sentinels expose unintended writes.
  private sealed class PinnedFramebuffer(int width, int height, int stride, PixelFormat format) : ILockedFramebuffer
  {
    public byte[] Bytes { get; } = GC.AllocateArray<byte>(64, pinned: true);
    // Pinning the array for the fixture's lifetime also keeps Address valid between GC runs.
    public IntPtr Address => Marshal.UnsafeAddrOfPinnedArrayElement(Bytes, 4);
    public PixelSize Size => new(width, height);
    public int RowBytes => stride;
    public Vector Dpi => new(96, 96);
    public PixelFormat Format => format;
    public void Dispose() { }
  }
}
