using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class LiveStreamLookupTests
{
  private static readonly OnvifProfileInfo Main = new("main", "Main", 1920, 1080, "H264");
  private static readonly OnvifProfileInfo Sub = new("sub", "Sub", 640, 360, "H264");
  private const string OldUri = "rtsp://camera.example.test/old";
  private const string NewUri = "rtsp://camera.example.test/new";
  private readonly List<string> _started = [];

  private VideoPlayerViewModel Player(Func<string, Task<string?>> resolve) =>
    new(new OperationRunner(new UiLogger()), (_, uri, _, _, _) =>
    {
      _started.Add(uri);
      return Task.CompletedTask;
    })
    {
      // Supply an existing file for the path check on machines without FFmpeg.
      // The injected decoder records requests without launching a process.
      CustomFfmpegPath = typeof(LiveStreamLookupTests).Assembly.Location,
      SelectedProfile = Main,
      ResolveUri = resolve,
    };

  private static TaskCompletionSource<string?> Pending() =>
    new(TaskCreationOptions.RunContinuationsAsynchronously);

  [Fact]
  public async Task StopDuringInitialLookupAllowsImmediateRestartAndIgnoresTheOldResult()
  {
    var old = Pending();
    var current = Pending();
    var calls = 0;
    await using var player = Player(_ => ++calls == 1 ? old.Task : current.Task);
    var firstPlay = player.PlayCommand.ExecuteAsync(null);
    Assert.False(player.IsPlaying);
    Assert.True(player.StopCommand.CanExecute(null));
    Assert.False(player.PlayCommand.CanExecute(null));

    await player.StopCommand.ExecuteAsync(null);
    player.SelectedProfile = Sub;
    Assert.Equal(1, calls);
    Assert.False(player.StopCommand.CanExecute(null));
    Assert.True(player.PlayCommand.CanExecute(null));
    var secondPlay = player.PlayCommand.ExecuteAsync(null);
    old.SetResult(OldUri);
    await firstPlay;

    Assert.Empty(_started);
    Assert.True(player.StopCommand.CanExecute(null));
    Assert.False(player.PlayCommand.CanExecute(null));
    current.SetResult(NewUri);
    await secondPlay;
    Assert.Equal(NewUri, Assert.Single(_started));
    Assert.True(player.IsPlaying);
  }

  [Theory]
  [InlineData("stop")]
  [InlineData("clear")]
  [InlineData("rebind")]
  [InlineData("resolver")]
  [InlineData("dispose")]
  public async Task EndingTheLookupPreventsALateStart(string action)
  {
    var response = Pending();
    await using var player = Player(_ => response.Task);
    var pending = player.PlaySelectedAsync();
    switch (action)
    {
      case "stop": await player.StopInternalAsync(); break;
      case "clear": player.ClearProfiles(); break;
      case "rebind": player.SetProfiles([Main], Main); break;
      case "resolver": player.ResolveUri = _ => Task.FromResult<string?>(NewUri); break;
      case "dispose": await player.DisposeAsync(); break;
    }
    var status = player.Status;
    response.SetResult(OldUri);
    await pending;

    Assert.Empty(_started);
    Assert.False(player.IsPlaying);
    Assert.False(player.StopCommand.CanExecute(null));
    Assert.Equal(status, player.Status);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ChangingProfileFollowsTheLatestSelectionEvenWhenReturningToTheFirst(bool alreadyPlaying)
  {
    var old = Pending();
    var requests = new List<string>();
    await using var player = Player(token =>
    {
      requests.Add(token);
      return requests.Count == 1 ? old.Task : Task.FromResult<string?>(NewUri);
    });
    if (alreadyPlaying)
    {
      await player.PlayUriAsync("rtsp://camera.example.test/initial");
      _started.Clear();
    }

    var pending = player.PlaySelectedAsync();
    player.SelectedProfile = Sub;
    player.SelectedProfile = Main;
    old.SetResult(OldUri);
    await pending;

    Assert.Equal(new[] { Main.Token, Sub.Token, Main.Token }, requests);
    Assert.Equal(new[] { NewUri, NewUri }, _started);
    Assert.True(player.IsPlaying);
  }

  [Theory]
  [InlineData("url")]
  [InlineData("empty")]
  [InlineData("error")]
  public async Task LateLookupCannotReplaceDirectPlaybackOrItsStatus(string result)
  {
    var response = Pending();
    await using var player = Player(_ => response.Task);
    var pending = player.PlaySelectedAsync();
    await player.PlayUriAsync(NewUri);
    var status = player.Status;
    if (result == "error") response.SetException(new InvalidOperationException("old request"));
    else response.SetResult(result == "empty" ? null : OldUri);
    await pending;

    Assert.Equal(NewUri, Assert.Single(_started));
    Assert.Equal(status, player.Status);
    Assert.False(player.StatusIsError);
    Assert.True(player.IsPlaying);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task CurrentLookupFailuresAreReportedAndAllowRetry(bool throws)
  {
    const string failure = "lookup failed for rtsp://user:dummy%40password@camera.example.test/live?sig=dummy-signature";
    await using var player = Player(_ => throws
      ? Task.FromException<string?>(new InvalidOperationException(failure))
      : Task.FromResult<string?>(null));
    await player.PlaySelectedAsync();

    Assert.Empty(_started);
    Assert.True(player.StatusIsError);
    Assert.Contains(throws ? "lookup failed" : "no stream URI", player.Status);
    Assert.DoesNotContain("dummy@password", player.Status);
    Assert.DoesNotContain("dummy%40password", player.Status);
    Assert.DoesNotContain("dummy-signature", player.Status);
    Assert.True(player.PlayCommand.CanExecute(null));
    Assert.False(player.StopCommand.CanExecute(null));
  }
}
