using OnvifLib.Gui.Infrastructure;

namespace OnvifLib.Tests;

public class VideoPlaybackTests
{
  [Theory]
  [InlineData(16, 16)]
  [InlineData(32, 16)]
  public void RestartDropsOldFramesAndFailuresEvenAtTheSameSize(int newWidth, int newHeight)
  {
    var posts = new Queue<Action>();
    var deliveryLock = new object();
    var shown = new List<(byte[] Pixels, int Width, int Height)>();
    var failures = new List<string>();
    VideoPlayback Start(int width, int height) => new(width, height, posts.Enqueue,
      (pixels, w, h) => shown.Add((pixels, w, h)), failures.Add, deliveryLock);

    var old = Start(32, 16);
    old.PublishFrame(new byte[old.FrameBytes], TimeSpan.FromMilliseconds(10));
    old.RecordErrorLine("first decoder");
    old.ReportFailure("old decoder stopped");
    old.Retire();

    var current = Start(newWidth, newHeight);
    current.RecordErrorLine("second decoder");
    var first = new byte[current.FrameBytes];
    var last = new byte[current.FrameBytes];
    current.PublishFrame(first, TimeSpan.FromMilliseconds(20));
    current.PublishFrame(last, TimeSpan.FromMilliseconds(25));
    old.PublishFrame(new byte[old.FrameBytes], TimeSpan.FromSeconds(2));
    old.ReportFailure("late failure");

    // One delivery from the new decoder, even with an old delivery and failure already queued.
    Assert.Equal(3, posts.Count);
    while (posts.TryDequeue(out var callback)) callback();
    var frame = Assert.Single(shown);
    Assert.Same(last, frame.Pixels);
    Assert.Equal((newWidth, newHeight), (frame.Width, frame.Height));
    Assert.Empty(failures);
    Assert.Equal("second decoder", current.ErrorTail());
    Assert.Equal(TimeSpan.FromMilliseconds(20), current.TimeToFirstFrame);

    current.ReportFailure("current decoder stopped");
    posts.Dequeue()();
    Assert.Equal("current decoder stopped", Assert.Single(failures));
  }

  [Fact]
  public void RetirementDropsPendingCallbacksAndLaterSubmissions()
  {
    var posts = new Queue<Action>();
    var run = new VideoPlayback(16, 16, posts.Enqueue,
      (_, _, _) => throw new InvalidOperationException("Unexpected frame"),
      _ => throw new InvalidOperationException("Unexpected failure"), new object());
    run.PublishFrame(new byte[run.FrameBytes], TimeSpan.FromMilliseconds(1));
    run.ReportFailure("pending");
    run.Retire();
    run.Retire();
    while (posts.TryDequeue(out var callback)) callback();
    run.PublishFrame(new byte[run.FrameBytes], TimeSpan.FromMilliseconds(2));
    run.ReportFailure("late");
    Assert.Empty(posts);
  }

  [Fact]
  public void OversizedGeometryIsRejectedBeforeOpeningADecoder()
  {
    Assert.Throws<ArgumentOutOfRangeException>(() =>
      new VideoPlayback(int.MaxValue, 1080, _ => { }, (_, _, _) => { }, _ => { }, new object()));
  }
}
