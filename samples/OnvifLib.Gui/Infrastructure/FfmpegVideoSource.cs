using System.Diagnostics;
using System.Buffers;

namespace OnvifLib.Gui.Infrastructure;

/// <summary>
/// Runs ffmpeg and reads fixed-size BGRA frames from its stdout.
/// </summary>
/// <remarks>
/// The frame size is chosen by us (<c>scale=WxH</c>), so the reader is a loop of ReadExactly —
/// no container parsing. stderr is drained on a second task: redirecting it and not reading
/// deadlocks the child as soon as the pipe buffer fills.
/// </remarks>
public sealed class FfmpegVideoSource : IAsyncDisposable
{
  // Use the same gate for decoder replacement and event delivery. A callback can stop its own run.
  private readonly object _lifecycle = new();
  private Process? _process;
  private CancellationTokenSource? _cancellation;
  private Task? _stdoutTask;
  private Task? _stderrTask;
  private volatile VideoPlayback? _playback;
  private Task _readerCleanup = Task.CompletedTask;
  private bool _disposed;

  public int Width => _playback?.Width ?? 0;
  public int Height => _playback?.Height ?? 0;
  public int FrameBytes => _playback?.FrameBytes ?? 0;
  public bool IsRunning
  {
    get { lock (_lifecycle) return _process is { HasExited: false }; }
  }
  public double ActualFps => _playback?.ActualFps ?? 0;
  public TimeSpan TimeToFirstFrame => _playback?.TimeToFirstFrame ?? TimeSpan.Zero;

  /// <summary>Raised on the UI thread with the most recent frame. Older frames are dropped.</summary>
  public event Action<byte[], int, int>? FrameArrived;

  /// <summary>Raised on the UI thread when ffmpeg exits before Stop is called.</summary>
  public event Action<string>? Failed;

  public Task StartAsync(string ffmpegPath, string uri, int width, int height, int fps)
  {
    lock (_lifecycle) StartCore(ffmpegPath, uri, width, height, fps);
    return Task.CompletedTask;
  }

  private void StartCore(string ffmpegPath, string uri, int width, int height, int fps)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    if (width < 16 || height < 16) throw new ArgumentOutOfRangeException(nameof(width), "Frame size is too small.");
    if (fps is < 1 or > 60) throw new ArgumentOutOfRangeException(nameof(fps));

    var playback = new VideoPlayback(width, height, action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
      (pixels, w, h) => FrameArrived?.Invoke(pixels, w, h), message => Failed?.Invoke(message), _lifecycle);
    StopCore();
    _playback = playback;

    var start = new ProcessStartInfo(ffmpegPath)
    {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      RedirectStandardInput = false,
    };

    // ArgumentList, never Arguments: the RTSP URI carries ':', '@', '/' and percent escapes.
    foreach (var argument in BuildArguments(uri, width, height, fps))
      start.ArgumentList.Add(argument);

    Process process;
    try
    {
      process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {ffmpegPath}.");
    }
    catch (Exception ex)
    {
      playback.Retire();
      throw new InvalidOperationException($"Could not start ffmpeg at {ffmpegPath}: {ex.Message}", ex);
    }

    _process = process;
    var started = Stopwatch.StartNew();
    var cancellation = new CancellationTokenSource();
    _cancellation = cancellation;
    var token = cancellation.Token;

    _stderrTask = Task.Run(() => DrainStderr(playback, process, token), CancellationToken.None);
    _stdoutTask = Task.Run(() => ReadFrames(playback, process, started, token), CancellationToken.None);
  }

  public void Stop()
  {
    lock (_lifecycle) StopCore();
  }

  private void StopCore()
  {
    _playback?.Retire();
    var cancellation = _cancellation;
    var process = _process;
    var stdout = _stdoutTask;
    var stderr = _stderrTask;

    _cancellation = null;
    _process = null;
    _stdoutTask = null;
    _stderrTask = null;

    try { cancellation?.Cancel(); }
    catch (ObjectDisposedException) { }

    if (process is not null)
    {
      try
      {
        if (!process.HasExited) process.Kill(entireProcessTree: true);
      }
      catch (Exception) { /* already gone, or we lack permission — either way it is not ours anymore */ }

      try { process.Dispose(); }
      catch (Exception) { }
    }

    // Stop does not wait for the readers. Disposal also waits for readers from earlier restarts.
    if (cancellation is not null)
    {
      var cleanup = AwaitReaders(stdout, stderr, cancellation);
      _readerCleanup = _readerCleanup.IsCompleted ? cleanup : Task.WhenAll(_readerCleanup, cleanup);
    }
  }

  public ValueTask DisposeAsync()
  {
    lock (_lifecycle)
    {
      if (!_disposed)
      {
        _disposed = true;
        StopCore();
      }
      return new ValueTask(_readerCleanup);
    }
  }

  private static async Task AwaitReaders(Task? stdout, Task? stderr, CancellationTokenSource? cancellation)
  {
    try
    {
      if (stdout is not null) await stdout.ConfigureAwait(false);
    }
    catch (Exception) { }

    try
    {
      if (stderr is not null) await stderr.ConfigureAwait(false);
    }
    catch (Exception) { }

    cancellation?.Dispose();
  }

  private static IEnumerable<string> BuildArguments(string uri, int width, int height, int fps)
  {
    // Decode every frame the camera sends. An fps= filter plus nobuffer/tiny probesize is how
    // RTSP timestamps collapse onto I-frames and the UI looks like a slideshow.
    _ = fps;
    yield return "-hide_banner";
    yield return "-loglevel";
    yield return "error";
    yield return "-nostdin";
    yield return "-rtsp_transport";
    yield return "tcp";
    yield return "-fflags";
    yield return "+genpts";
    yield return "-flags";
    yield return "low_delay";
    yield return "-i";
    yield return uri;
    yield return "-an";
    yield return "-vsync";
    yield return "0";
    yield return "-vf";
    yield return $"scale={width}:{height}:flags=fast_bilinear";
    yield return "-f";
    yield return "rawvideo";
    yield return "-pix_fmt";
    yield return "bgra";
    yield return "-";
  }

  private static async Task ReadFrames(VideoPlayback playback, Process process, Stopwatch started, CancellationToken cancellation)
  {
    var frameSize = playback.FrameBytes;
    var buffer = ArrayPool<byte>.Shared.Rent(frameSize);

    try
    {
      var stream = process.StandardOutput.BaseStream;
      while (!cancellation.IsCancellationRequested)
      {
        try
        {
          await stream.ReadExactlyAsync(buffer.AsMemory(0, frameSize), cancellation).ConfigureAwait(false);
        }
        catch (EndOfStreamException) { break; }
        catch (OperationCanceledException) { break; }
        catch (IOException) { break; }

        if (cancellation.IsCancellationRequested) break;

        var copy = new byte[frameSize];
        Buffer.BlockCopy(buffer, 0, copy, 0, frameSize);
        playback.PublishFrame(copy, started.Elapsed);
      }
    }
    finally
    {
      ArrayPool<byte>.Shared.Return(buffer);
    }

    if (cancellation.IsCancellationRequested) return;

    var exit = WaitForExitCode(process);
    var stderr = playback.ErrorTail();
    var message = exit is int code
      ? $"ffmpeg exited with code {code}{(stderr.Length == 0 ? "" : $": {stderr}")}"
      : stderr.Length == 0 ? "ffmpeg ended without producing a frame" : stderr;

    playback.ReportFailure(message);
  }

  private static void DrainStderr(VideoPlayback playback, Process process, CancellationToken cancellation)
  {
    try
    {
      while (!cancellation.IsCancellationRequested)
      {
        var line = process.StandardError.ReadLine();
        if (line is null) break;
        if (line.Length == 0) continue;
        playback.RecordErrorLine(line);
      }
    }
    catch (Exception) { /* the process is going away; stderr is only diagnostic */ }
  }

  private static int? WaitForExitCode(Process process)
  {
    try
    {
      if (!process.HasExited) process.WaitForExit(500);
      return process.HasExited ? process.ExitCode : null;
    }
    catch (Exception)
    {
      return null;
    }
  }
}
