using System.Text.Json;
using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class DeviceMediaAccessTests
{
  private const string Recorder = "rtsp://recorder.example.test:8554";
  private readonly DeviceListViewModel _devices;

  public DeviceMediaAccessTests()
  {
    var logger = new UiLogger();
    _devices = new DeviceListViewModel(new OperationRunner(logger), logger, _ => Task.FromResult<CameraSession?>(null));
    _devices.Load([new SavedDevice { Ip = "192.0.2.1" }], "", 80, "", "", false);
  }

  [Fact]
  public void ApprovalPersistsOnItsDeviceOnlyAndClearingItRevokesAccess()
  {
    _devices.MediaOriginsText = Recorder;
    _devices.ApplyMediaOriginsCommand.Execute(null);
    var saved = Assert.Single(_devices.Snapshot());
    var restored = DeviceEntry.FromSaved(saved);
    var policy = CameraSession.CreateMediaCredentials(Camera.CreateUrl(restored.Ip, restored.Port), restored.ApprovedMediaOrigins);
    Assert.True(policy.AllowsStream(new Uri(Recorder + "/live")));
    Assert.False(policy.AllowsStream(new Uri("rtsp://recorder.example.test:9554/live")));

    var other = _devices.AddOrUpdate("192.0.2.2", 80, null);
    Assert.Empty(other.ApprovedMediaOrigins);
    Assert.Empty(_devices.MediaOriginsText);
    _devices.Selected = _devices.Devices[0];
    Assert.Equal(Recorder, _devices.MediaOriginsText);
    _devices.MediaOriginsText = "";
    _devices.ApplyMediaOriginsCommand.Execute(null);
    Assert.Empty(_devices.Selected.ApprovedMediaOrigins);
  }

  [Fact]
  public void SavedSettingsRestoreApprovedOriginsAndPreservePreviousFileOnFailure()
  {
    var file = Path.GetTempFileName();
    var settings = new AppSettings
    {
      Devices = [new SavedDevice { Ip = "192.0.2.1", Password = "dummy-session-secret", ApprovedMediaOrigins = [Recorder] }],
    };
    try
    {
      Assert.Null(settings.Save(file));
      var json = File.ReadAllText(file);
      Assert.DoesNotContain("dummy-session-secret", json);
      var restored = Assert.Single(JsonSerializer.Deserialize<AppSettings>(json)!.Devices);
      Assert.Equal(Recorder, Assert.Single(restored.ApprovedMediaOrigins));
      settings.TimeoutSeconds = double.NaN;
      Assert.NotNull(settings.Save(file));
      Assert.Equal(json, File.ReadAllText(file));
    }
    finally { File.Delete(file); }
  }

  [Fact]
  public void InvalidOriginNeverPartiallyAppliesOrEchoesSensitiveInput()
  {
    const string sensitive = "dummy-origin-secret";
    _devices.MediaOriginsText = Recorder;
    _devices.ApplyMediaOriginsCommand.Execute(null);
    _devices.MediaOriginsText = $"https://new.example.test\nhttps://user:{sensitive}@example.test/path";
    _devices.ApplyMediaOriginsCommand.Execute(null);

    Assert.Equal(Recorder, Assert.Single(_devices.Selected!.ApprovedMediaOrigins));
    Assert.Contains("2", _devices.MediaOriginsStatus);
    Assert.DoesNotContain(sensitive, _devices.MediaOriginsStatus);
  }

  [Fact]
  public void CredentialsCannotBeApprovedWhileAConnectionIsStarting()
  {
    _devices.Selected!.State = DeviceConnectionState.Connecting;
    _devices.MediaOriginsText = Recorder;
    _devices.ApplyMediaOriginsCommand.Execute(null);
    Assert.Empty(_devices.Selected.ApprovedMediaOrigins);
  }

  [Fact]
  public async Task AnOlderConnectionCannotRestoreRevokedMediaAccess()
  {
    var first = new TaskCompletionSource<CameraSession?>();
    var next = new TaskCompletionSource<CameraSession?>();
    var attempts = new Queue<Task<CameraSession?>>([first.Task, next.Task]);
    var logger = new UiLogger();
    var devices = new DeviceListViewModel(new OperationRunner(logger), logger, _ => attempts.Dequeue());
    devices.Load([new SavedDevice { Ip = "192.0.2.1", ApprovedMediaOrigins = [Recorder] }], "", 80, "", "", false);
    var oldConnection = devices.ConnectCommand.ExecuteAsync(null);
    await devices.DisconnectSelectedCommand.ExecuteAsync(null);
    devices.MediaOriginsText = "";
    devices.ApplyMediaOriginsCommand.Execute(null);
    devices.ConnectSelectedIfNeeded();

    first.SetResult(new CameraSession { Camera = null!, Capabilities = null!, Services = new Dictionary<string, string>() });
    await oldConnection;
    Assert.Null(devices.Selected!.Session);
    Assert.Equal(DeviceConnectionState.Connecting, devices.Selected.State);
    next.SetResult(null);
  }

  [Fact]
  public void ChangingTheCameraOriginDiscardsItsApprovals()
  {
    _devices.MediaOriginsText = Recorder;
    _devices.ApplyMediaOriginsCommand.Execute(null);
    _devices.Ip = "192.0.2.3";
    _devices.ApplyCommand.Execute(null);
    Assert.Empty(Assert.Single(_devices.Snapshot()).ApprovedMediaOrigins);
    Assert.Empty(_devices.MediaOriginsText);
  }

  [Fact]
  public void ScopedIpv6OriginCanRefreshItsPathButCannotCarryApprovalsToAnotherInterface()
  {
    const string first = "http://[fe80::1%251]/device";
    const string second = "http://[fe80::1%252]/device";
    _devices.Load([new SavedDevice { Ip = "[fe80::1%251]", Xaddr = first, ApprovedMediaOrigins = [Recorder] }], "", 80, "", "", false);
    var device = _devices.Selected!;

    _devices.AddOrUpdate(device.Ip, device.Port, second, select: false);
    Assert.Equal(first, device.Xaddr);
    Assert.Equal(Recorder, Assert.Single(device.ApprovedMediaOrigins));

    _devices.Xaddr = first + "/alternate";
    _devices.ApplyCommand.Execute(null);
    Assert.Equal(Recorder, Assert.Single(device.ApprovedMediaOrigins));
    _devices.Xaddr = second;
    _devices.ApplyCommand.Execute(null);
    Assert.Empty(device.ApprovedMediaOrigins);
  }
}
