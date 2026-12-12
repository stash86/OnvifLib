using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class RecordingEditorSessionTests
{
  private const string Url = "https://camera.example.test/onvif/";
  private sealed class OfflineRecording() : RecordingService(Url, new CustomBindingProvider(15, Url).Current, "", "", WSDL_V10) { }
  private sealed class OfflineSearch() : SearchService(Url, new CustomBindingProvider(15, Url).Current, "", "", WSDL_V10) { }

  private sealed class DelayedDialog : IDialogService
  {
    public TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<bool> ConfirmAsync(string title, string message) => Answer.Task;
  }

  private static CameraSession SessionFor(string host)
  {
    var url = Camera.CreateUrl(host, 80);
    return new CameraSession
    {
      Camera = new Camera(host, 80, "", "", 15, null, url, new MediaCredentialPolicy(url)),
      Capabilities = new(false, false, false, false, true, false),
      Services = new Dictionary<string, string>(),
      Recording = new OfflineRecording(),
      Search = new OfflineSearch(),
    };
  }

  [Theory]
  [InlineData("current", true)]
  [InlineData("switch", false)]
  [InlineData("reselect", false)]
  [InlineData("disconnect", false)]
  [InlineData("shutdown", false)]
  public async Task ConfirmationOnlyStartsTheWriteForTheOriginalSelection(string transition, bool expectWrite)
  {
    using var original = SessionFor("a.example.test");
    using var replacement = SessionFor("b.example.test");
    var logger = new UiLogger();
    var runner = new OperationRunner(logger);
    var dialog = new DelayedDialog();
    var view = new RecordingViewModel(runner, logger, dialog);
    view.EditRecordingToken = "recording-a";
    view.SetSession(original);

    // No SOAP client is installed. Reaching the operation is observable without writing to a device.
    var pending = view.CreateTrackCommand.ExecuteAsync(null);
    Assert.False(pending.IsCompleted);
    if (transition == "shutdown") await view.ShutdownAsync();
    if (transition == "disconnect") view.SetSession(null);
    if (transition is "switch" or "reselect") view.SetSession(replacement);
    if (transition == "reselect") view.SetSession(original);
    dialog.Answer.SetResult(true);
    await pending;

    if (expectWrite) Assert.Contains("Recording client not initialized", runner.Status);
    else Assert.Equal("Ready", runner.Status);
  }

  [Theory]
  [InlineData(true, false)]
  [InlineData(true, true)]
  [InlineData(false, false)]
  [InlineData(false, true)]
  public async Task EventAndRecordingOptionsResultsBelongToTheOriginatingCamera(bool searchEvents, bool switchCameras)
  {
    using var original = SessionFor("a.example.test");
    using var replacement = SessionFor("b.example.test");
    var logger = new UiLogger();
    var runner = new OperationRunner(logger);
    var view = new RecordingViewModel(runner, logger, new DelayedDialog());
    view.EditRecordingToken = "recording-a";
    view.SetSession(original);
    var operation = searchEvents ? "FindEvents" : "GetRecordingOptions";
    if (switchCameras)
    {
      runner.PropertyChanged += (_, change) =>
      {
        if (change.PropertyName == nameof(runner.Status) && ReferenceEquals(view.Session, original) &&
            runner.Status.StartsWith(operation, StringComparison.Ordinal))
          view.SetSession(replacement);
      };
    }

    if (searchEvents) await view.SearchEventsCommand.ExecuteAsync(null);
    else await view.LoadRecordingOptionsCommand.ExecuteAsync(null);

    Assert.Same(switchCameras ? replacement : original, view.Session);
    var expected = searchEvents ? "no events stored in this window" : "the camera reported no options for this recording";
    Assert.Equal(switchCameras ? "" : expected, searchEvents ? view.EventsSummary : view.RecordingOptionsText);
    Assert.False(view.IsSearching);
  }
}
