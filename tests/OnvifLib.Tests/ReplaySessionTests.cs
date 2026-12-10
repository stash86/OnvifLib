using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class ReplaySessionTests
{
  private const string Relay = "rtsp://archive.example.test";
  private readonly CameraSession _a = SessionFor("a");
  private readonly CameraSession _b = SessionFor("b");
  private readonly RecordingViewModel _recording;
  private readonly List<string> _played = [];

  public ReplaySessionTests()
  {
    var logger = new UiLogger();
    _recording = new RecordingViewModel(new OperationRunner(logger), logger, null!);
    _recording.SetSession(_a);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task SwitchingCamerasDiscardsTheOldResponseEvenAfterReturningToTheSameSession(bool returnToA)
  {
    var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var late = Play(_a, response.Task);
    _recording.SetSession(_b);
    var current = returnToA ? _a : _b;
    _recording.SetSession(current);
    await Play(current, Task.FromResult(Relay + "/new"));
    var displayed = _recording.ReplayUri;

    response.SetResult(Relay + "/old");
    await late;

    Assert.Equal($"rtsp://{current.Camera.User}:{current.Camera.Password}@archive.example.test/new", Assert.Single(_played));
    Assert.Equal(displayed, _recording.ReplayUri);
    Assert.DoesNotContain(current.Camera.Password, displayed);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task DisconnectionOrShutdownDiscardsAPendingResponse(bool shutdown)
  {
    var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var pending = Play(_a, response.Task);
    if (shutdown) await _recording.ShutdownAsync();
    else _recording.SetSession(null);
    response.SetResult(Relay + "/old");
    await pending;

    Assert.Empty(_played);
    Assert.Empty(_recording.ReplayUri);
  }

  [Fact]
  public async Task UninterruptedPlaybackUsesTheOriginatingLoginAndFetchesEachUriFresh()
  {
    await Play(_a, Task.FromResult(Relay + "/first"));
    await Play(_a, Task.FromResult(Relay + "/second"));
    Assert.Equal(new[] { "rtsp://a:dummy-a@archive.example.test/first", "rtsp://a:dummy-a@archive.example.test/second" }, _played);
    Assert.DoesNotContain("dummy-a", _recording.ReplayUri);
  }

  [Fact]
  public async Task LosingTheSelectedConnectionInvalidatesReplayBeforeReconnecting()
  {
    var logger = new UiLogger();
    var devices = new DeviceListViewModel(new OperationRunner(logger), logger, _ => throw new InvalidOperationException("Unexpected connection"));
    var selected = new DeviceEntry { Session = _a };
    devices.Selected = selected;
    devices.SelectionCommitted += row => _recording.SetSession(row?.Session);

    var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var pending = Play(_a, response.Task);
    await devices.DisconnectAsync(new DeviceEntry { Session = _b });
    Assert.Same(_a, _recording.Session);
    await devices.DisconnectAsync(selected);
    Assert.Null(_recording.Session);
    response.SetResult(Relay + "/old");
    await pending;
    Assert.Empty(_played);
  }

  private Task Play(CameraSession session, Task<string> response) =>
    _recording.ResolveAndPlayReplayAsync(session, "archive", () => response, uri =>
    {
      _played.Add(uri);
      return Task.CompletedTask;
    });

  private static CameraSession SessionFor(string user)
  {
    var host = user + ".example.test";
    var url = Camera.CreateUrl(host, 80);
    var policy = new MediaCredentialPolicy(url);
    policy.ApproveOrigin(new Uri(Relay));
    return new CameraSession
    {
      Camera = new Camera(host, 80, user, "dummy-" + user, 15, null, url, policy),
      Capabilities = new(false, false, false, false, true, false),
      Services = new Dictionary<string, string>(),
    };
  }
}
