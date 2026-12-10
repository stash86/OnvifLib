using System.Text.Json;
using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class DeviceRemovalTests
{
  private const string RemovedIp = "192.0.2.14";
  private const string RemovedUser = "fixture-operator";
  private const string RemovedPassword = "fixture-removed-password";
  private readonly List<(string Ip, string User, string Password)> _connections = [];
  private readonly DeviceListViewModel _devices;
  private readonly OperationRunner _runner;

  public DeviceRemovalTests()
  {
    var logger = new UiLogger();
    _runner = new OperationRunner(logger);
    _devices = new DeviceListViewModel(_runner, logger, device =>
    {
      _connections.Add((device.Ip, device.User, device.Password));
      return Task.FromResult<CameraSession?>(null);
    });
    _devices.Load([new SavedDevice
    {
      Ip = RemovedIp, Port = 8443, Xaddr = $"https://{RemovedIp}:8443/onvif",
      User = RemovedUser, Password = RemovedPassword, RememberPassword = true, DisplayName = "Removed camera",
    }], RemovedIp, 8443, RemovedUser, RemovedPassword, remember: true);
  }

  [Fact]
  public async Task RemovingLastCameraReplacesSavedCredentialsBeforeShutdownAndRestart()
  {
    _devices.RevealPassword = true;
    _devices.SelectionCommitted += device =>
    {
      if (device is null)
      {
        Assert.Empty(_devices.Password);
        Assert.False(_devices.RememberPassword);
      }
    };
    var path = Path.GetTempFileName();
    try
    {
      // An opaque stand-in for previously encrypted data avoids using a real desktop keyring.
      File.WriteAllText(path, """{"RememberPassword":true,"ProtectedPassword":"old-ciphertext","Devices":[{"Ip":"192.0.2.14","ProtectedPassword":"old-ciphertext"}]}""");
      _devices.SaveDeviceSettings = () =>
      {
        Assert.Empty(_devices.Password);
        Assert.False(_devices.RememberPassword);
        var settings = new AppSettings();
        _devices.CopyConnectionSettingsTo(settings);
        return settings.Save(path);
      };

      await _devices.RemoveCommand.ExecuteAsync(null);

      Assert.Null(_devices.Selected);
      Assert.Empty(_devices.DisplayName);
      Assert.Empty(_devices.Ip);
      Assert.Equal(80, _devices.Port);
      Assert.Null(_devices.Xaddr);
      Assert.Empty(_devices.User);
      Assert.Empty(_devices.Password);
      Assert.False(_devices.RememberPassword);
      Assert.False(_devices.RevealPassword);
      var json = File.ReadAllText(path);
      Assert.DoesNotContain("old-ciphertext", json);
      Assert.DoesNotContain(nameof(AppSettings.ProtectedPassword), json);
      Assert.DoesNotContain(RemovedPassword, json);
      var restored = JsonSerializer.Deserialize<AppSettings>(json)!;
      Assert.Empty(restored.Devices);
      Assert.Empty(restored.Ip);
      Assert.Empty(restored.User);
      Assert.False(restored.RememberPassword);
      var restarted = new DeviceListViewModel(_runner, new UiLogger(), _ => Task.FromResult<CameraSession?>(null));
      restarted.Load(restored.Devices, restored.Ip, restored.Port, restored.User, restored.Password, restored.RememberPassword);
      Assert.Empty(restarted.Password);
      Assert.False(restarted.RememberPassword);
      Assert.Empty(_connections);
    }
    finally { File.Delete(path); }
  }

  [Fact]
  public async Task RemovingOneCameraSelectsAndPersistsItsNeighborsOwnLogin()
  {
    const string otherIp = "192.0.2.27";
    const string otherUser = "fixture-neighbor";
    const string otherPassword = "fixture-neighbor-password";
    var other = _devices.AddOrUpdate(otherIp, 80, null, user: otherUser, password: otherPassword, select: false);
    AppSettings? saved = null;
    _devices.SaveDeviceSettings = () =>
    {
      Assert.Same(other, _devices.Selected);
      Assert.Equal(otherPassword, _devices.Password);
      Assert.True(_devices.RememberPassword);
      saved = new AppSettings();
      _devices.CopyConnectionSettingsTo(saved);
      return null;
    };

    await _devices.RemoveCommand.ExecuteAsync(null);

    Assert.NotNull(saved);
    Assert.Equal((otherIp, otherUser, otherPassword, true), (saved.Ip, saved.User, saved.Password, saved.RememberPassword));
    var remaining = Assert.Single(saved.Devices);
    Assert.Equal((otherIp, otherUser, otherPassword, true),
      (remaining.Ip, remaining.User, remaining.Password, remaining.RememberPassword));
    Assert.Equal((otherIp, otherUser, otherPassword), Assert.Single(_connections));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task EmptyEditorAcceptsANewManualLoginAfterRemoval(bool useConnect)
  {
    await _devices.RemoveCommand.ExecuteAsync(null);
    await _devices.ConnectCommand.ExecuteAsync(null);
    Assert.True(_runner.StatusIsError);
    Assert.Empty(_connections);

    _devices.Ip = "192.0.2.37";
    _devices.User = "new-operator";
    _devices.Password = "fixture-new-password";
    if (useConnect) await _devices.ConnectCommand.ExecuteAsync(null);
    else _devices.AddCommand.Execute(null);

    Assert.Equal(("192.0.2.37", "new-operator", "fixture-new-password"), Assert.Single(_connections));
    Assert.False(Assert.Single(_devices.Snapshot()).RememberPassword);
  }

  [Fact]
  public async Task FailedSaveReportsThatTheCameraWasOnlyRemovedFromTheCurrentSession()
  {
    _devices.SaveDeviceSettings = () => "fixture write failure";
    await _devices.RemoveCommand.ExecuteAsync(null);
    Assert.Empty(_devices.Devices);
    Assert.Empty(_devices.Password);
    Assert.Contains("could not save", _devices.ListStatus, StringComparison.OrdinalIgnoreCase);
  }
}
