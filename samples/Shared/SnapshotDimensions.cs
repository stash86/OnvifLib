namespace OnvifLib.Samples;

internal static class SnapshotDimensions
{
  private const int MaxSide = 8192;
  private const int MaxPixels = 32 * 1024 * 1024;

  // Check the source dimensions before either sample asks a codec to allocate pixels.
  internal static void Validate(int width, int height)
  {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("Could not read the snapshot's image dimensions.");
    if (width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
      throw new InvalidDataException($"Snapshot dimensions {width} × {height} exceed the limit of {MaxSide} per side and {MaxPixels:N0} pixels.");
  }
}
