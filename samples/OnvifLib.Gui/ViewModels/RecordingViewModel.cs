using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;

namespace OnvifLib.Gui.ViewModels;

/// <summary>
/// Profile G: what the camera keeps on its own storage — recordings, search, replay.
/// </summary>
/// <remarks>
/// Every timestamp here is in the camera's clock, which is frequently not ours. Both are shown
/// side by side rather than silently converted, because a wrong clock is the difference between
/// finding the footage and searching the wrong hour.
/// </remarks>
public sealed partial class RecordingViewModel(OperationRunner runner, UiLogger logger, IDialogService dialogs)
  : TabViewModelBase("Profile G", runner, logger)
{
  private CancellationTokenSource? _searchCancellation;
  private int _selectionGeneration;

  public ObservableCollection<OnvifEdgeRecordingConfiguration> Recordings { get; } = [];
  public ObservableCollection<OnvifEdgeRecordingJob> Jobs { get; } = [];
  public ObservableCollection<OnvifEdgeRecording> Found { get; } = [];
  public ObservableCollection<OnvifEdgeInterval> Intervals { get; } = [];
  public ObservableCollection<OnvifEdgeTrack> Tracks { get; } = [];

  [ObservableProperty] private OnvifEdgeRecordingConfiguration? _selectedRecording;
  [ObservableProperty] private OnvifEdgeRecordingJob? _selectedJob;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(SelectedFoundLabel))]
  private OnvifEdgeRecording? _selectedFound;

  public string SelectedFoundLabel => SelectedFound is { } found
    ? string.IsNullOrWhiteSpace(found.SourceName) ? found.RecordingToken : found.SourceName
    : "";

  [ObservableProperty] private string _clockText = "clock offset not measured — measure it on the Device tab";
  [ObservableProperty] private string _capabilitiesText = "not read";
  [ObservableProperty] private string _summaryText = "not read";
  [ObservableProperty] private string _replayCapabilitiesText = "not read";
  [ObservableProperty] private string _replayUri = "";

  [ObservableProperty] private DateTimeOffset _fromDate = DateTimeOffset.Now.AddDays(-1);
  [ObservableProperty] private DateTimeOffset _toDate = DateTimeOffset.Now;
  [ObservableProperty] private int _maxResults = 100;
  [ObservableProperty] private bool _isSearching;

  public IReadOnlyList<string> Transports { get; } = ["RTSP", "HTTP", "TCP", "UDP"];
  [ObservableProperty] private string _transport = "RTSP";

  /// <summary>The Media tab associated with this recording view.</summary>
  public MediaViewModel? Media { get; set; }

  /// <summary>Archive-only player. Live video stays on the Live/Media/PTZ tabs.</summary>
  public VideoPlayerViewModel? Video { get; set; }

  protected override string? DescribeUnavailability(CameraSession session) =>
    session.Recording is null && session.Search is null && session.Replay is null
      ? "This camera advertises none of the Profile G services (recording, search, replay), so it keeps no archive we can reach."
      : null;

  protected override void OnConnected(CameraSession session)
  {
    ClockText = Describe(session.ClockOffset);
    OnPropertyChanged(nameof(JobSources));
  }

  public override async Task ActivateAsync()
  {
    if (!IsAvailable || Session is not { } session) return;
    var generation = _selectionGeneration;
    await LoadRecordingsAsync();
    if (!IsCurrentSelection(session, generation)) return;
    await LoadSummaryAsync();
    if (IsCurrentSelection(session, generation)) await LoadReplayCapabilitiesAsync();
  }

  protected override void OnCleared()
  {
    InvalidateSelection();
    SelectedRecording = null;
    SelectedJob = null;
    SelectedFound = null;
    Recordings.Clear();
    Jobs.Clear();
    Found.Clear();
    Intervals.Clear();
    Tracks.Clear();
    ReplayUri = "";
    CapabilitiesText = SummaryText = ReplayCapabilitiesText = "not read";
    ClearJobs();
    ClearEvents();
    _ = Video?.StopInternalAsync();
  }

  public override async Task ShutdownAsync()
  {
    InvalidateSelection();
    if (Video is not null) await Video.StopInternalAsync();
  }

  // A connected camera can be selected again while a call from its previous selection drains.
  private bool IsCurrentSelection(CameraSession session, int generation) =>
    generation == _selectionGeneration && ReferenceEquals(Session, session);

  private void InvalidateSelection()
  {
    _selectionGeneration++;
    var search = _searchCancellation;
    _searchCancellation = null;
    search?.Cancel();
    IsSearching = false;
  }

  private CancellationTokenSource BeginSearch()
  {
    var source = new CancellationTokenSource();
    _searchCancellation = source;
    IsSearching = true;
    return source;
  }

  private void EndSearch(CancellationTokenSource source)
  {
    if (ReferenceEquals(_searchCancellation, source))
    {
      _searchCancellation = null;
      IsSearching = false;
    }
    source.Dispose();
  }

  private static bool IsPlaceholder(DateTime t) => t.Year < 2005 || t.Year >= 2038;

  private static string Describe(TimeSpan offset) => offset == TimeSpan.Zero
    ? "clock offset is zero (or was never measured) — searches use this machine's clock"
    : $"camera clock is {offset:g} {(offset > TimeSpan.Zero ? "ahead of" : "behind")} ours; search windows are converted into it";

  /// <summary>A moment of ours in the camera's clock, which is how the archive is indexed.</summary>
  private DateTime ToCameraClock(DateTime ours) => ours + (Session?.ClockOffset ?? TimeSpan.Zero);

  private DateTime ToOurClock(DateTime camera) => camera - (Session?.ClockOffset ?? TimeSpan.Zero);

  // ── recording service ──────────────────────────────────────────────────────────

  [RelayCommand]
  private Task LoadRecordingsAsync() =>
    Session?.Recording is { } recording
      ? ReadRecordingsAsync(recording.GetServiceCapabilitiesAsync, recording.GetRecordingsAsync, recording.GetRecordingJobsAsync)
      : Task.CompletedTask;

  internal async Task ReadRecordingsAsync(
    Func<Task<(bool DynamicRecordings, bool DynamicTracks, int MaxRecordings)>> readCapabilities,
    Func<Task<List<OnvifEdgeRecordingConfiguration>>> readRecordings,
    Func<Task<List<OnvifEdgeRecordingJob>>> readJobs)
  {
    if (Session is not { } session) return;
    var generation = _selectionGeneration;
    var (okCaps, caps) = await Runner.RunAsync("GetServiceCapabilities (recording)", readCapabilities);
    if (!IsCurrentSelection(session, generation)) return;
    if (okCaps)
    {
      CapabilitiesText = $"dynamic recordings: {(caps.DynamicRecordings ? "yes" : "no")}, " +
                         $"dynamic tracks: {(caps.DynamicTracks ? "yes" : "no")}, max {caps.MaxRecordings}";
      DynamicRecordings = caps.DynamicRecordings;
      DynamicTracks = caps.DynamicTracks;
    }

    // Selections survive a reload, so a command that refreshes the lists after a write does not
    // leave the next command (Delete job, say) with nothing selected and nothing to do.
    var (ok, list) = await Runner.RunAsync("GetRecordings", readRecordings);
    if (!IsCurrentSelection(session, generation)) return;
    if (ok && list is not null)
    {
      var keepRecording = SelectedRecording?.RecordingToken;
      Recordings.Clear();
      foreach (var item in list) Recordings.Add(item);
      SelectedRecording = Recordings.FirstOrDefault(r => r.RecordingToken == keepRecording);
    }

    var (okJobs, jobs) = await Runner.RunAsync("GetRecordingJobs", readJobs);
    if (!IsCurrentSelection(session, generation)) return;
    if (okJobs && jobs is not null)
    {
      var keepJob = SelectedJob?.JobToken;
      Jobs.Clear();
      foreach (var job in jobs) Jobs.Add(job);
      SelectedJob = Jobs.FirstOrDefault(j => j.JobToken == keepJob);
    }
  }

  [RelayCommand]
  private async Task SetJobActiveAsync() => await SetJobModeAsync("Active");

  [RelayCommand]
  private async Task SetJobIdleAsync() => await SetJobModeAsync("Idle");

  private async Task SetJobModeAsync(string mode)
  {
    if (Session is not { Recording: { } recording } session || SelectedJob is not { } job) return;
    var generation = _selectionGeneration;

    if (!await dialogs.ConfirmAsync($"Set the recording job to {mode}",
          $"This job controls whether the camera records to its own storage.\n\n" +
          $"Setting it to {mode} {(mode == "Idle" ? "stops recording — footage from now on will not exist" : "starts recording")}.") ||
        !IsCurrentSelection(session, generation))
      return;

    if (await Runner.RunAsync($"SetRecordingJobMode = {mode}",
          () => recording.SetRecordingJobModeAsync(job.JobToken, mode)) && IsCurrentSelection(session, generation))
      await LoadRecordingsAsync();
  }

  [RelayCommand]
  private async Task DeleteRecordingAsync()
  {
    if (Session is not { Recording: { } recording } session || SelectedRecording is not { } target) return;
    var generation = _selectionGeneration;

    if (!await dialogs.ConfirmAsync("Delete a recording",
          $"Delete “{(string.IsNullOrWhiteSpace(target.SourceName) ? "this recording" : target.SourceName)}” from the camera's storage?\n\n" +
          "The footage is erased on the device. There is no undo.") ||
        !IsCurrentSelection(session, generation))
      return;

    if (await Runner.RunAsync($"DeleteRecording [{(string.IsNullOrWhiteSpace(target.SourceName) ? "recording" : target.SourceName)}]",
          () => recording.DeleteRecordingAsync(target.RecordingToken)) && IsCurrentSelection(session, generation))
      await LoadRecordingsAsync();
  }

  // ── search service ─────────────────────────────────────────────────────────────

  [RelayCommand]
  private async Task LoadSummaryAsync()
  {
    if (Session is not { Search: { } search } session) return;
    var generation = _selectionGeneration;

    var (ok, summary) = await Runner.RunAsync("GetRecordingSummary", search.GetRecordingSummaryAsync);
    if (!ok || !IsCurrentSelection(session, generation)) return;
    if (summary is null) { SummaryText = "the camera returned no summary"; return; }

    SummaryText = $"{summary.NumberRecordings} recording(s); camera clock " +
                  $"{summary.DataFrom:yyyy-MM-dd HH:mm} … {summary.DataUntil:yyyy-MM-dd HH:mm}";

    // The camera's own window is a far better starting point than an arbitrary "last day",
    // converted back into our clock because that is what the pickers show.
    // Many cameras answer with placeholders — the Unix epoch and the last second of 32-bit time —
    // instead of the real span, and the same cameras refuse those as a FindEvents window. Such a
    // bound is left at its default rather than copied into the pickers.
    if (summary.DataFrom is { } from && !IsPlaceholder(from)) FromDate = new DateTimeOffset(ToOurClock(from), TimeSpan.Zero).ToLocalTime();
    if (summary.DataUntil is { } until && !IsPlaceholder(until)) ToDate = new DateTimeOffset(ToOurClock(until), TimeSpan.Zero).ToLocalTime();
  }

  [RelayCommand(AllowConcurrentExecutions = true)]
  private Task SearchAsync() =>
    Session?.Search is { } search
      ? FindRecordingsAsync((from, to, limit, token) => search.FindRecordingsAsync(from, to, null, limit, token))
      : Task.CompletedTask;

  internal async Task FindRecordingsAsync(Func<DateTime, DateTime, int, CancellationToken, Task<List<OnvifEdgeRecording>>> find)
  {
    if (Session is not { } session || IsSearching) return;
    var generation = _selectionGeneration;
    var from = ToCameraClock(FromDate.UtcDateTime);
    var to = ToCameraClock(ToDate.UtcDateTime);
    var limit = MaxResults;
    var source = BeginSearch();
    var token = source.Token;
    try
    {
      // One of the few library calls that takes a cancellation token, and it needs one: it polls
      // the device until it finishes, which on a full SD card is tens of seconds.
      var (ok, results) = await Runner.RunAsync($"FindRecordings {from:yyyy-MM-dd HH:mm} … {to:yyyy-MM-dd HH:mm} (camera clock)",
        () => find(from, to, limit, token));
      if (!ok || results is null || token.IsCancellationRequested || !IsCurrentSelection(session, generation)) return;

      SelectedFound = null;
      Found.Clear();
      foreach (var item in results) Found.Add(item);

      // A pure static, and exactly the shape a timeline wants: it also closes the open-ended
      // span a camera reports for whatever it is still writing.
      Intervals.Clear();
      foreach (var interval in SearchService.ToIntervals(results, to)) Intervals.Add(interval);
    }
    finally { EndSearch(source); }
  }

  [RelayCommand]
  private void CancelSearch() => _searchCancellation?.Cancel();

  partial void OnSelectedFoundChanged(OnvifEdgeRecording? value)
  {
    Tracks.Clear();
    if (value is null) return;
    foreach (var track in value.Tracks) Tracks.Add(track);
    _ = LoadRecordingInformationAsync();
  }

  [RelayCommand]
  private Task LoadRecordingInformationAsync() =>
    Session?.Search is { } search && SelectedFound is { } found
      ? ReadRecordingInformationAsync(found, () => search.GetRecordingInformationAsync(found.RecordingToken))
      : Task.CompletedTask;

  internal async Task ReadRecordingInformationAsync(OnvifEdgeRecording found, Func<Task<OnvifEdgeRecording?>> readInformation)
  {
    if (Session is not { } session) return;
    var generation = _selectionGeneration;
    var label = string.IsNullOrWhiteSpace(found.SourceName) ? found.RecordingToken : found.SourceName;
    var (ok, info) = await Runner.RunAsync($"GetRecordingInformation [{label}]", readInformation);
    if (!ok || !IsCurrentSelection(session, generation) || !ReferenceEquals(SelectedFound, found)) return;

    if (info is not null)
    {
      Tracks.Clear();
      foreach (var track in info.Tracks) Tracks.Add(track);
    }

    SummaryText = info is null
      ? "the camera returned no information for that recording"
      : $"{info.SourceName}: {info.EarliestRecording:yyyy-MM-dd HH:mm} … {info.LatestRecording:yyyy-MM-dd HH:mm} " +
        $"({info.RecordingStatus}, {info.Tracks.Count} track(s))";
  }

  // ── replay service ─────────────────────────────────────────────────────────────

  [RelayCommand]
  private async Task LoadReplayCapabilitiesAsync()
  {
    if (Session is not { Replay: { } replay } session) return;
    var generation = _selectionGeneration;

    var (ok, caps) = await Runner.RunAsync("GetServiceCapabilities (replay)", replay.GetServiceCapabilitiesAsync);
    if (!ok || !IsCurrentSelection(session, generation)) return;

    ReplayCapabilitiesText = caps is null
      ? "the camera returned no replay capabilities"
      : $"reverse playback: {(caps.ReversePlayback ? "yes" : "no")}, " +
        $"session timeout {caps.SessionTimeoutMinSec}–{caps.SessionTimeoutMaxSec} s, " +
        $"RTP/RTSP/TCP: {(caps.RtpRtspTcp ? "yes" : "no")}";
  }

  [RelayCommand]
  private async Task PlayReplayAsync()
  {
    if (Session is not { Replay: { } replay } session) return;
    if (RecordingTokenForReplay is not { } token)
    {
      Runner.Report("Select a recording from Search results or the list on the left first", isError: true);
      return;
    }

    if (Video is not { } video)
    {
      Runner.Report("In-window player is not available", isError: true);
      return;
    }

    var transport = Transport;
    await ResolveAndPlayReplayAsync(session, ReplayLabel, () => replay.GetReplayUriAsync(token, transport), video.PlayUriAsync);
  }

  internal async Task ResolveAndPlayReplayAsync(CameraSession session, string label, Func<Task<string>> resolveUri, Func<string, Task> play)
  {
    var generation = _selectionGeneration;
    var (ok, uri) = await Runner.RunAsync($"GetReplayUri [{label}]", async () =>
    {
      var reported = await resolveUri();
      return RtspCredentials.ForCamera(reported, session.Camera);
    });
    if (!ok || uri is null || !IsCurrentSelection(session, generation)) return;

    ReplayUri = RtspCredentials.Mask(uri);
    await play(uri);
  }

  private string? RecordingTokenForReplay =>
    SelectedFound?.RecordingToken ?? SelectedRecording?.RecordingToken;

  private string ReplayLabel =>
    SelectedFound is { } found
      ? (string.IsNullOrWhiteSpace(found.SourceName) ? "recording" : found.SourceName)
      : SelectedRecording is { } recording
        ? (string.IsNullOrWhiteSpace(recording.SourceName) ? "recording" : recording.SourceName)
        : "recording";
}
