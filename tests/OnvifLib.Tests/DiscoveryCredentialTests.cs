using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;
using OnvifLib.Gui.ViewModels;

namespace OnvifLib.Tests;

public class DiscoveryCredentialTests
{
  private readonly List<(string Ip, string User, string Password, bool Remember)> _connections = [];
  private readonly DeviceListViewModel _devices;
  private readonly DiscoveryViewModel _discovery;

  public DiscoveryCredentialTests()
  {
    var logger = new UiLogger();
    var runner = new OperationRunner(logger);
    _devices = new DeviceListViewModel(runner, logger, device =>
    {
      _connections.Add((device.Ip, device.User, device.Password, device.RememberPassword));
      return Task.FromResult<CameraSession?>(null);
    });
    _devices.Load([], "192.0.2.1", 80, "other-user", "other-test-password", remember: true);
    _discovery = new DiscoveryViewModel(runner, logger, _devices);
  }

  [Fact]
  public void BulkDiscoveryAutoSelectsAnonymouslyAndKeepsAllNewEntriesFreeOfCredentials()
  {
    var front = new DiscoveredDevice("urn:uuid:front", "192.0.2.10", 80, ["http://192.0.2.10/onvif"], [], null, "Front");
    var back = new DiscoveredDevice("urn:uuid:back", "192.0.2.11", 80, ["http://192.0.2.11/onvif"], [], null, "Back");
    _devices.ImportDiscoveryResults([front, back]);

    Assert.Equal((front.Ip, "", "", false), Assert.Single(_connections));
    Assert.Equal(2, _devices.Devices.Count);
    Assert.All(_devices.Devices, device =>
    {
      Assert.Empty(device.User);
      Assert.Empty(device.Password);
      Assert.False(device.RememberPassword);
    });
  }

  [Fact]
  public void ChoosingAMulticastResultInTheDiscoveryTabConnectsAnonymously()
  {
    const string url = "http://192.0.2.5:8080/onvif";
    var found = new DiscoveredDevice("urn:uuid:camera", "192.0.2.5", 8080, [url], [], null, "Front door");
    _discovery.Devices.Add(found);
    _discovery.SelectedDevice = found;

    _discovery.UseSelectedDeviceCommand.Execute(null);

    Assert.Equal(("192.0.2.5", "", "", false), Assert.Single(_connections));
    Assert.Equal(url, Assert.Single(_devices.Devices).Xaddr);
  }

  [Fact]
  public void ChoosingARangeScanResultUsesOnlyTheCredentialsUsedForThatScan()
  {
    var scan = new ScannedCamera("192.0.2.6", 80, "scan-user", "http://192.0.2.6/onvif/device_service")
    {
      Password = "scan-test-password",
    };
    _discovery.Scanned.Add(scan);
    _discovery.SelectedScanned = scan;
    _devices.User = "later-user";
    _devices.Password = "later-test-password";
    _devices.RememberPassword = true;

    _discovery.UseSelectedScannedCommand.Execute(null);

    Assert.Equal(("192.0.2.6", "scan-user", "scan-test-password", false), Assert.Single(_connections));
    Assert.Equal("", Assert.Single(_devices.Snapshot()).Password);
    Assert.DoesNotContain("scan-test-password", scan.ToString());
  }

  [Theory]
  [InlineData("http://192.0.2.7/original", "http://192.0.2.7/custom")]
  [InlineData("http://192.0.2.7:8080/onvif", "http://192.0.2.7:8080/onvif")]
  [InlineData("https://gateway.example.test/onvif", "https://gateway.example.test/onvif")]
  public void RediscoveryUpdatesThePathOnlyWithinTheConfiguredAuthority(string configured, string expected)
  {
    const string advertised = "http://192.0.2.7/custom";
    _devices.Load([new SavedDevice
    {
      Ip = "192.0.2.7", Xaddr = configured, User = "own-user", Password = "own-test-password", RememberPassword = true,
    }], "", 80, "", "", false);
    _devices.Selected = null;
    var found = new DiscoveredDevice("urn:uuid:known", "192.0.2.7", 80, [advertised], [], null, null);
    _discovery.Devices.Add(found);
    _discovery.SelectedDevice = found;

    _discovery.UseSelectedDeviceCommand.Execute(null);

    Assert.Equal(expected, Assert.Single(_devices.Devices).Xaddr);
    Assert.Equal(("192.0.2.7", "own-user", "own-test-password", true), Assert.Single(_connections));
  }

  [Fact]
  public void ChoosingAKnownRangeScanResultPreservesItsSavedAccount()
  {
    _devices.Load([new SavedDevice
    {
      Ip = "192.0.2.8", User = "own-user", Password = "own-test-password", RememberPassword = true,
    }], "", 80, "", "", false);
    _devices.Selected = null;
    var scan = new ScannedCamera("192.0.2.8", 80, "scan-user", "http://192.0.2.8/onvif/device_service")
    {
      Password = "scan-test-password",
    };
    _discovery.Scanned.Add(scan);
    _discovery.SelectedScanned = scan;

    _discovery.UseSelectedScannedCommand.Execute(null);

    Assert.Equal(("192.0.2.8", "own-user", "own-test-password", true), Assert.Single(_connections));
  }

  [Theory]
  [InlineData("http://192.0.2.9/onvif", "scan-user", "scan-test-password")]
  [InlineData("https://gateway.example.test/onvif", "old-user", "")]
  public void SelectingAScanResultFillsAMissingLoginOnlyForTheScannedOrigin(string configured, string expectedUser, string expectedPassword)
  {
    _devices.Load([new SavedDevice { Ip = "192.0.2.9", Xaddr = configured, User = "old-user" }], "", 80, "", "", false);
    _discovery.SelectedScanned = new ScannedCamera("192.0.2.9", 80, "scan-user", "http://192.0.2.9/onvif/device_service")
    {
      Password = "scan-test-password",
    };

    _discovery.UseSelectedScannedCommand.Execute(null);

    Assert.Equal(("192.0.2.9", expectedUser, expectedPassword, false), Assert.Single(_connections));
    Assert.Equal(expectedUser, _devices.User);
    Assert.Equal(expectedPassword, _devices.Password);
  }

  [Fact]
  public void SelectingANewDiscoveryConnectsAnonymouslyAndKeepsPasswordsOutOfItsSavedEntry()
  {
    var found = _devices.AddOrUpdate("192.0.2.2", 8080, "http://192.0.2.2:8080/custom", select: false);
    Assert.Empty(_connections);
    _devices.Selected = found;

    Assert.Equal(("192.0.2.2", "", "", false), Assert.Single(_connections));
    var saved = Assert.Single(_devices.Snapshot());
    Assert.Equal("http://192.0.2.2:8080/custom", saved.Xaddr);
    Assert.Equal("", saved.User);
    Assert.Equal("", saved.Password);
    Assert.False(saved.RememberPassword);
  }

  [Theory]
  [InlineData("", false)]
  [InlineData("own-test-password", true)]
  public void RediscoveryKeepsTheKnownCamerasOwnCredentials(string password, bool remember)
  {
    _devices.Load([new SavedDevice
    {
      Ip = "192.0.2.3", User = "own-user", Password = password, RememberPassword = remember,
    }], "", 80, "", "", false);
    _devices.Selected = null;
    _devices.User = "other-user";
    _devices.Password = "other-test-password";
    _devices.RememberPassword = !remember;

    _devices.AddOrUpdate("192.0.2.3", 80, "http://192.0.2.3/custom", name: "Door");

    Assert.Equal(("192.0.2.3", "own-user", password, remember), Assert.Single(_connections));
    Assert.Equal("Door", Assert.Single(_devices.Snapshot()).DisplayName);
  }

  [Fact]
  public void ManualAddConnectsWithTheExplicitlyEnteredCredentials()
  {
    _devices.Ip = "192.0.2.4";
    _devices.User = "entered-user";
    _devices.Password = "entered-test-password";
    _devices.RememberPassword = true;

    _devices.AddCommand.Execute(null);

    Assert.Equal(("192.0.2.4", "entered-user", "entered-test-password", true), Assert.Single(_connections));
    Assert.Equal("entered-test-password", Assert.Single(_devices.Snapshot()).Password);
  }
}
