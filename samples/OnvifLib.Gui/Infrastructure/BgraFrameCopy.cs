using System.Runtime.InteropServices;
using Avalonia.Platform;

namespace OnvifLib.Gui.Infrastructure;

internal static class BgraFrameCopy
{
  /// <summary>Returns the packed byte count, or zero if a managed array cannot hold the frame.</summary>
  internal static int GetByteCount(int width, int height)
  {
    if (width <= 0 || height <= 0 || width > Array.MaxLength / 4 / height) return 0;
    return width * height * 4;
  }

  internal static bool TryCopy(byte[] pixels, int width, int height, ILockedFramebuffer destination)
  {
    int frameBytes = GetByteCount(width, height);
    if (frameBytes == 0 || pixels.Length != frameBytes || destination.Size.Width != width
        || destination.Size.Height != height || !destination.Format.Equals(PixelFormat.Bgra8888)) return false;

    int rowBytes = width * 4;
    int stride = destination.RowBytes;
    var address = (nuint)destination.Address;
    if (!CanAddressRows(address, height, rowBytes, stride)) return false;

    if (stride == rowBytes)
      Marshal.Copy(pixels, 0, (nint)address, frameBytes);
    else
    {
      for (int y = 0; y < height; y++)
      {
        var rowOffset = (nuint)((long)y * stride);
        Marshal.Copy(pixels, y * rowBytes, (nint)(address + rowOffset), rowBytes);
      }
    }
    return true;
  }

  internal static bool CanAddressRows(nuint address, int height, int rowBytes, int stride)
  {
    if (address == 0 || height <= 0 || rowBytes <= 0 || stride < rowBytes) return false;
    // The lock guarantees Size rows at its stride. Check that the last byte is addressable
    // before writing any row, including on platforms with 32-bit native pointers.
    ulong lastByteOffset = (ulong)(height - 1) * (uint)stride + (uint)(rowBytes - 1);
    return lastByteOffset <= nuint.MaxValue - address;
  }
}
