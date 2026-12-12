using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class RecordingSessionTests : IDisposable
{
  private static readonly DateTime RecordedAt = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
  private readonly CameraSession _first = SessionFor("first");
  private readonly CameraSession _second = SessionFor("second");
  private readonly RecordingViewModel _view;

  public RecordingSessionTests()
  {
    var logger = new UiLogger();
    _view = new RecordingViewModel(new OperationRunner(logger), logger, null!);
    _view.SetSession(_first);
  }

  public void Dispose()
  {
    _first.Dispose();
    _second.Dispose();
  }

  [Fact]
  public void SwitchingSessionsClearsRecordingJobAndSearchSelections()
  {
    var recording = Configuration("recording");
    var job = Job("recording");
    var found = Result("recording");
    _view.Recordings.Add(recording);
    _view.Jobs.Add(job);
    _view.Found.Add(found);
    _view.SelectedRecording = recording;
    _view.SelectedJob = job;
    _view.SelectedFound = found;

    _view.SetSession(_second);

    Assert.Null(_view.SelectedRecording);
    Assert.Null(_view.SelectedJob);
    Assert.Null(_view.SelectedFound);
    Assert.Empty(_view.EditRecordingToken);
    Assert.Empty(_view.Tracks);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(2)]
  public async Task ReturningToTheSameCameraDiscardsEachPendingStageOfAnOldListLoad(int pendingStage)
  {
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var calls = new List<int>();
    async Task<T> Read<T>(int stage, T result)
    {
      calls.Add(stage);
      if (stage == pendingStage)
      {
        entered.SetResult();
        await resume.Task;
      }
      return result;
    }

    var old = _view.ReadRecordingsAsync(
      () => Read(0, (false, false, 1)),
      () => Read(1, new List<OnvifEdgeRecordingConfiguration> { Configuration("old") }),
      () => Read(2, new List<OnvifEdgeRecordingJob> { Job("old") }));
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    _view.SetSession(_second);
    _view.SetSession(_first);

    var recording = Configuration("current");
    var job = Job("current");
    _view.SelectedRecording = recording with { SourceName = "before reload" };
    _view.SelectedJob = job with { Mode = "Active" };
    await _view.ReadRecordingsAsync(() => Task.FromResult((true, true, 8)),
      () => Task.FromResult<List<OnvifEdgeRecordingConfiguration>>([recording]),
      () => Task.FromResult<List<OnvifEdgeRecordingJob>>([job]));
    resume.SetResult();
    await old;

    Assert.Equal(Enumerable.Range(0, pendingStage + 1), calls);
    Assert.True(_view.DynamicRecordings);
    Assert.True(_view.DynamicTracks);
    Assert.Contains("max 8", _view.CapabilitiesText);
    Assert.Same(recording, Assert.Single(_view.Recordings));
    Assert.Same(job, Assert.Single(_view.Jobs));
    Assert.Same(recording, _view.SelectedRecording);
    Assert.Same(job, _view.SelectedJob);
  }

  [Fact]
  public async Task OldSearchCannotPublishOrMarkTheNewCamerasSearchIdle()
  {
    var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
    var oldResults = new TaskCompletionSource<List<OnvifEdgeRecording>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var oldSearch = _view.FindRecordingsAsync((_, _, _, token) =>
    {
      started.SetResult(token);
      return oldResults.Task;
    });
    var oldToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    _view.SetSession(_second);
    Assert.True(oldToken.IsCancellationRequested);
    Assert.False(_view.IsSearching);

    _second.ClockOffset = TimeSpan.FromMinutes(10);
    _view.FromDate = new DateTimeOffset(RecordedAt.AddHours(-1));
    _view.ToDate = new DateTimeOffset(RecordedAt.AddHours(1));
    _view.MaxResults = 12;
    var request = new TaskCompletionSource<(DateTime From, DateTime To, int Limit)>(TaskCreationOptions.RunContinuationsAsynchronously);
    var newResults = new TaskCompletionSource<List<OnvifEdgeRecording>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var newSearch = _view.FindRecordingsAsync((from, to, limit, _) =>
    {
      request.SetResult((from, to, limit));
      return newResults.Task;
    });
    var window = await request.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(_view.FromDate.UtcDateTime + _second.ClockOffset, window.From);
    Assert.Equal(_view.ToDate.UtcDateTime + _second.ClockOffset, window.To);
    Assert.Equal(_view.MaxResults, window.Limit);
    _view.ToDate = _view.ToDate.AddDays(1);
    oldResults.SetResult([Result("old")]);
    await oldSearch;
    Assert.True(_view.IsSearching);
    Assert.Empty(_view.Found);
    Assert.Empty(_view.Intervals);

    var current = Result("current");
    newResults.SetResult([current]);
    await newSearch;
    Assert.False(_view.IsSearching);
    Assert.Same(current, Assert.Single(_view.Found));
    var interval = Assert.Single(_view.Intervals);
    Assert.Equal(current.RecordingToken, interval.RecordingToken);
    Assert.Equal(window.To, interval.Until);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task DisconnectOrShutdownDiscardsLateSearchResults(bool shutdown)
  {
    var results = new TaskCompletionSource<List<OnvifEdgeRecording>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var search = _view.FindRecordingsAsync((_, _, _, _) => results.Task);
    if (shutdown) await _view.ShutdownAsync();
    else _view.SetSession(null);
    results.SetResult([Result("old")]);
    await search;

    Assert.Empty(_view.Found);
    Assert.Empty(_view.Intervals);
    Assert.False(_view.IsSearching);
  }

  [Fact]
  public async Task CancellingSearchPreservesThePreviouslyDisplayedResults()
  {
    var previous = Result("previous");
    _view.FromDate = new DateTimeOffset(RecordedAt.AddHours(-1));
    _view.ToDate = new DateTimeOffset(RecordedAt.AddHours(1));
    await _view.FindRecordingsAsync((_, _, _, _) => Task.FromResult<List<OnvifEdgeRecording>>([previous]));
    var interval = Assert.Single(_view.Intervals);
    var response = new TaskCompletionSource<List<OnvifEdgeRecording>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var search = _view.FindRecordingsAsync((_, _, _, _) => response.Task);
    _view.CancelSearchCommand.Execute(null);
    response.SetResult([Result("cancelled")]);
    await search;

    Assert.False(_view.IsSearching);
    Assert.Same(previous, Assert.Single(_view.Found));
    Assert.Same(interval, Assert.Single(_view.Intervals));
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task LateDetailsCannotReplaceTheSelectedRecordingsTracksOrSummary(bool switchCamera)
  {
    var first = Result("first");
    _view.SelectedFound = first;
    var details = new TaskCompletionSource<OnvifEdgeRecording?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var oldRead = _view.ReadRecordingInformationAsync(first, () => details.Task);
    if (switchCamera)
    {
      _view.SetSession(_second);
      _view.SetSession(_first);
    }
    var selected = switchCamera ? first : Result("second");
    _view.SelectedFound = selected;
    var current = Result("current details") with { RecordingToken = selected.RecordingToken };
    await _view.ReadRecordingInformationAsync(selected, () => Task.FromResult<OnvifEdgeRecording?>(current));
    details.SetResult(Result("old details") with { RecordingToken = first.RecordingToken });
    await oldRead;

    Assert.Same(current.Tracks[0], Assert.Single(_view.Tracks));
    Assert.Contains(current.SourceName, _view.SummaryText);
  }

  private static OnvifEdgeRecordingConfiguration Configuration(string token) =>
    new(token, "", token, "", "", "", "", "PT0S");

  private static OnvifEdgeRecordingJob Job(string token) => new("job-" + token, token, "Idle", "source");

  private static OnvifEdgeRecording Result(string token) =>
    new(token, token, "", RecordedAt, null, "", "Recording",
      [new OnvifEdgeTrack("track-" + token, "video", "fixture", RecordedAt, null)]);

  private static CameraSession SessionFor(string name)
  {
    var host = name + ".example.test";
    var url = Camera.CreateUrl(host, 80);
    return new CameraSession
    {
      Camera = new Camera(host, 80, "", "", 15, null, url, new MediaCredentialPolicy(url)),
      Capabilities = new(false, false, false, false, true, false),
      Services = new Dictionary<string, string>(),
    };
  }
}
