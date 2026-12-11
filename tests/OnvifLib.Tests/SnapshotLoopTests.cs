using OnvifLib.Gui.Infrastructure;

namespace OnvifLib.Tests;

public class SnapshotLoopTests
{
  [Fact]
  public async Task RestartWaitsForThePreviousFetchAndDisposalDrainsTheQueuedRun()
  {
    var loop = new SnapshotLoop();
    var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var firstResponse = new TaskCompletionSource<ImageResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var secondResponse = new TaskCompletionSource<ImageResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var secondFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var frame = new ImageResult { Data = [1] };
    var deadline = TimeSpan.FromSeconds(10);
    int displayed = 0;
    int replacementFetches = 0;
    void Display(ImageResult? _) => Interlocked.Increment(ref displayed);
    void Fail(Exception ex) => throw new InvalidOperationException("Unexpected snapshot polling error.", ex);

    try
    {
      loop.Start(1, () =>
      {
        firstStarted.SetResult();
        return firstResponse.Task;
      }, Display, Fail);
      await firstStarted.Task.WaitAsync(deadline);

      loop.Stop();
      loop.Start(1, async () =>
      {
        secondStarted.SetResult(firstResponse.Task.IsCompleted);
        var image = await secondResponse.Task;
        secondFinished.SetResult();
        return image;
      }, Display, Fail);
      Assert.False(secondStarted.Task.IsCompleted);
      firstResponse.SetResult(frame);
      Assert.True(await secondStarted.Task.WaitAsync(deadline));

      // Dispose a queued replacement while its predecessor still owns a camera request.
      loop.Start(1, () =>
      {
        Interlocked.Increment(ref replacementFetches);
        return Task.FromCanceled<ImageResult?>(new CancellationToken(canceled: true));
      }, Display, Fail);
      var shutdown = loop.DisposeAsync().AsTask();
      Assert.False(shutdown.IsCompleted);
      secondResponse.SetResult(frame);
      await shutdown.WaitAsync(deadline);
      Assert.True(secondFinished.Task.IsCompletedSuccessfully);
      Assert.Equal(0, replacementFetches);
      Assert.Equal(0, displayed);
    }
    finally
    {
      loop.Stop();
      firstResponse.TrySetResult(frame);
      secondResponse.TrySetResult(frame);
      await loop.DisposeAsync().AsTask().WaitAsync(deadline);
    }
  }
}
