using Avalonia.Threading;

namespace OnvifLib.Gui.Infrastructure;

/// <summary>
/// Polls snapshots on a timer without ever overlapping two requests.
/// </summary>
/// <remarks>
/// The body is sequential — the next tick is not awaited until the previous fetch has finished —
/// and PeriodicTimer drops ticks that elapse while the body runs rather than queuing them. A slow
/// camera therefore degrades to "as fast as it can answer" instead of piling up requests.
/// </remarks>
public sealed class SnapshotLoop : IAsyncDisposable
{
  private CancellationTokenSource? _cancellation;
  private Task? _loop;

  public bool IsRunning => _loop is { IsCompleted: false };

  public void Start(int intervalMs, Func<Task<ImageResult?>> fetch, Action<ImageResult?> onFrame, Action<Exception> onError)
    => Start(intervalMs, fetch, (frame, _) =>
    {
      onFrame(frame);
      return Task.CompletedTask;
    }, onError);

  internal void Start(int intervalMs, Func<Task<ImageResult?>> fetch,
    Func<ImageResult?, CancellationToken, Task> onFrame, Action<Exception> onError)
  {
    Stop();
    var previous = _cancellation;
    var previousLoop = _loop;

    var cancellation = new CancellationTokenSource();
    _cancellation = cancellation;
    var token = cancellation.Token;

    // On the pool for the same reason every other library call is: OnvifLib never calls
    // ConfigureAwait(false), so a loop started on the dispatcher would marshal each of its
    // internal continuations back through the UI thread.
    _loop = Task.Run(async () =>
    {
      try
      {
        // Stop cannot interrupt a caller's in-flight fetch. A restarted poll waits
        // for it to release its frame before issuing the next request.
        using (previous)
        {
          if (previousLoop != null)
          {
            try { await previousLoop.ConfigureAwait(false); }
            catch (Exception ex) { await Dispatcher.UIThread.InvokeAsync(() => onError(ex)); }
          }
        }
        token.ThrowIfCancellationRequested();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
          try
          {
            var frame = await fetch().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Await the decoder and display callback. Posting here lets a fast camera
            // queue a full image for every tick while the UI is busy.
            await Dispatcher.UIThread.InvokeAsync<Task>(() => onFrame(frame, token),
              DispatcherPriority.Default, token).GetTask().Unwrap().ConfigureAwait(false);
          }
          catch (OperationCanceledException) { break; }
          catch (Exception ex)
          {
            await Dispatcher.UIThread.InvokeAsync(() => onError(ex), DispatcherPriority.Default, token);
          }
        }
      }
      catch (OperationCanceledException) { /* the expected way out */ }
    }, CancellationToken.None);
  }

  public void Stop() => _cancellation?.Cancel();

  /// <summary>
  /// Cancels and waits, so no frame can land after the caller has torn down what it would land in.
  /// </summary>
  public async ValueTask DisposeAsync()
  {
    var cancellation = _cancellation;
    var loop = _loop;
    _cancellation = null;
    _loop = null;
    cancellation?.Cancel();
    try
    {
      if (loop != null) await loop.ConfigureAwait(false);
    }
    catch (OperationCanceledException) { }
    finally { cancellation?.Dispose(); }
  }
}
