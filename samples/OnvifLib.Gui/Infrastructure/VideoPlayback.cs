using System.Diagnostics;

namespace OnvifLib.Gui.Infrastructure;

/// <summary>The frame layout and pending UI callbacks owned by one ffmpeg process.</summary>
internal sealed class VideoPlayback
{
  private readonly Action<Action> _post;
  private readonly Action<byte[], int, int> _frameArrived;
  private readonly Action<string> _failed;
  private readonly object _deliveryLock;
  private readonly Queue<string> _stderr = new();
  private byte[]? _latestFrame;
  private int _uiPosted;
  private volatile bool _retired;
  private long _secondStart = Stopwatch.GetTimestamp();
  private int _framesThisSecond;
  private long _firstFrameTicks;
  private bool _firstFrame = true;
  private double _fps;

  internal VideoPlayback(int width, int height, Action<Action> post, Action<byte[], int, int> frameArrived,
    Action<string> failed, object deliveryLock)
  {
    FrameBytes = BgraFrameCopy.GetByteCount(width, height);
    if (FrameBytes == 0) throw new ArgumentOutOfRangeException(nameof(width), "The frame dimensions exceed the supported BGRA buffer size.");
    Width = width;
    Height = height;
    _post = post;
    _frameArrived = frameArrived;
    _failed = failed;
    _deliveryLock = deliveryLock;
  }

  internal int Width { get; }
  internal int Height { get; }
  internal int FrameBytes { get; }
  internal double ActualFps => Volatile.Read(ref _fps);
  internal TimeSpan TimeToFirstFrame => TimeSpan.FromTicks(Interlocked.Read(ref _firstFrameTicks));

  // Called by this process's single stdout reader. Keep decoding while the UI draws.
  internal void PublishFrame(byte[] pixels, TimeSpan elapsed)
  {
    if (_retired) return;
    if (_firstFrame)
    {
      _firstFrame = false;
      Interlocked.Exchange(ref _firstFrameTicks, elapsed.Ticks);
    }
    _framesThisSecond++;
    var now = Stopwatch.GetTimestamp();
    var period = Stopwatch.GetElapsedTime(_secondStart, now);
    if (period.TotalSeconds >= 1)
    {
      Volatile.Write(ref _fps, _framesThisSecond / period.TotalSeconds);
      _framesThisSecond = 0;
      _secondStart = now;
    }

    Interlocked.Exchange(ref _latestFrame, pixels);
    // A stop during the read can retire this slot before it is filled. Release the bytes
    // here as well, since a shutting-down dispatcher may never run another callback.
    if (_retired)
    {
      Interlocked.Exchange(ref _latestFrame, null);
      return;
    }
    if (Interlocked.Exchange(ref _uiPosted, 1) == 0) _post(DeliverFrame);
  }

  private void DeliverFrame()
  {
    lock (_deliveryLock)
    {
      Interlocked.Exchange(ref _uiPosted, 0);
      var frame = Interlocked.Exchange(ref _latestFrame, null);
      if (!_retired && frame is not null) _frameArrived(frame, Width, Height);
    }
  }

  internal void RecordErrorLine(string line)
  {
    lock (_stderr)
    {
      _stderr.Enqueue(line);
      if (_stderr.Count > 12) _stderr.Dequeue();
    }
  }

  internal string ErrorTail()
  {
    lock (_stderr) return string.Join(" | ", _stderr);
  }

  internal void ReportFailure(string message)
  {
    if (_retired) return;
    _post(() =>
    {
      lock (_deliveryLock)
      {
        if (!_retired) _failed(message);
      }
    });
  }

  internal void Retire()
  {
    lock (_deliveryLock)
    {
      _retired = true;
      Interlocked.Exchange(ref _latestFrame, null);
    }
  }
}
