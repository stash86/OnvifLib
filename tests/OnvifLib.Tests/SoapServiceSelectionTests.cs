using System.ServiceModel.Channels;

namespace OnvifLib.Tests;

public class SoapServiceSelectionTests
{
  private const string Device = "https://camera.example.test:8443/onvif/device_service";
  private const string Relay = "https://services.example.test";
  private readonly MediaCredentialPolicy _media = new(Device);
  private readonly SoapCredentialPolicy _soap = new(Device);

  [Theory]
  [InlineData("operator", "dummy-password")]
  [InlineData("operator", "")]
  [InlineData("", "dummy-password")]
  public async Task AdvertisedServiceCannotUseMediaApprovalToReceiveCameraCredentials(string username, string password)
  {
    _media.ApproveOrigin(new Uri(Relay));
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = Relay + "/ptz" };
    var initializations = 0;
    SecurityToken Token() { initializations++; return new SecurityToken(DateTime.UtcNow, []); }

    var service = await OnvifServiceSelector.TryCreateService<StubService>(services, new CustomBinding(),
      username, password, Token, null, _media);

    Assert.Null(service);
    Assert.Equal(0, initializations);
  }

  [Fact]
  public async Task CacheBoundToACameraDefaultsToThatSoapOrigin()
  {
    var initializations = 0;
    SecurityToken Token() { initializations++; return new SecurityToken(DateTime.UtcNow, []); }
    var cache = new OnvifServiceCache(new CustomBindingProvider(15, Device), "operator", "dummy-password", Token);
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = Relay + "/ptz" };

    Assert.Null(await cache.GetServiceAsync<StubService>(services));
    Assert.Equal(0, initializations);
    const string local = "https://camera.example.test:8443/ptz";
    services[PtzService2.WSDL_V20] = local;
    Assert.Equal(new StubService(local, "operator", "dummy-password"), await cache.GetServiceAsync<StubService>(services));
    Assert.Equal(1, initializations);
  }

  [Fact]
  public async Task CacheUsesSameCameraFallbackUntilPreferredSoapOriginIsApproved()
  {
    const string sameOrigin = "https://camera.example.test:8443/imaging";
    var services = new Dictionary<string, string>
    {
      [PtzService2.WSDL_V20] = Relay + "/ptz",
      [ImagingService2.WSDL_V20] = sameOrigin
    };
    var initializations = 0;
    SecurityToken Token() { initializations++; return new SecurityToken(DateTime.UtcNow, []); }
    var cache = new OnvifServiceCache(new CustomBindingProvider(15, Device), "operator", "dummy-password", Token)
    {
      MediaCredentials = _media,
      SoapCredentials = _soap
    };

    Assert.Equal(new StubService(sameOrigin, "operator", "dummy-password"), await cache.GetServiceAsync<StubService>(services));
    Assert.Equal(1, initializations);

    _soap.ApproveOrigin(new Uri(Relay));
    cache.Invalidate<StubService>();
    Assert.Equal(new StubService(Relay + "/ptz", "operator", "dummy-password"), await cache.GetServiceAsync<StubService>(services));
    Assert.Equal(2, initializations);
  }

  [Fact]
  public async Task MediaAndEventsUsingTheSameWsdlFallbackNeedTheirOwnApprovals()
  {
    var services = new Dictionary<string, string> { [EventService1.WSDL_MEDIA] = Relay + "/shared" };
    var binding = new CustomBinding();
    Task<StubEvents?> Events() => OnvifServiceSelector.TryCreateService<StubEvents>(
      services, binding, "operator", "dummy-password", null, null, _media, _soap);
    Task<StubMedia?> Media() => OnvifServiceSelector.TryCreateService<StubMedia>(
      services, binding, "operator", "dummy-password", null, null, _media, _soap);

    _soap.ApproveOrigin(new Uri(Relay));
    Assert.Null(await Media());
    Assert.NotNull(await Events());

    var independentSoap = new SoapCredentialPolicy(Device);
    _media.ApproveOrigin(new Uri(Relay));
    Assert.NotNull(await Media());
    Assert.Null(await OnvifServiceSelector.TryCreateService<StubEvents>(
      services, binding, "operator", "dummy-password", null, null, _media, independentSoap));
  }

  [Fact]
  public async Task AnonymousAndCallerSelectedEndpointsRemainUsable()
  {
    const string url = Relay + "/ptz";
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = url };
    var binding = new CustomBinding();
    Assert.Equal(new StubService(url, "", ""), await OnvifServiceSelector.TryCreateService<StubService>(
      services, binding, "", "", null, null, _media, _soap));
    Assert.Equal(new StubService(url, "operator", "dummy-password"), await OnvifServiceSelector.TryCreateService<StubService>(
      services, binding, "operator", "dummy-password"));
    var unbound = new OnvifServiceCache(new CustomBindingProvider(15), "operator", "dummy-password");
    Assert.Equal(new StubService(url, "operator", "dummy-password"), await unbound.GetServiceAsync<StubService>(services));
  }

  [Fact]
  public void CameraRejectsAnotherDevicesSoapPolicyBeforeDiscovery()
  {
    var other = new SoapCredentialPolicy("https://other.example.test");
    Assert.Throws<ArgumentException>(() =>
      Camera.Create("camera.example.test", 8443, "operator", "dummy-password", 15, null, Device, _media, other));
  }

  [Fact]
  public async Task BoundCacheRejectsAnApprovalListBelongingToADifferentCamera()
  {
    var cache = new OnvifServiceCache(new CustomBindingProvider(15, Device), "operator", "dummy-password")
    {
      SoapCredentials = new SoapCredentialPolicy(Relay)
    };
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = Relay + "/ptz" };
    await Assert.ThrowsAsync<ArgumentException>(() => cache.GetServiceAsync<StubService>(services));
  }

  private sealed class StubEvents : IOnvifServiceFactory<StubEvents>
  {
    public static string[] GetSupportedWsdls() => EventService1.GetSupportedWsdls();
    public static Task<StubEvents?> CreateAsync(string url, CustomBinding binding, string username, string password,
      string wsdlKey, Func<SecurityToken>? tokenFactory, IOnvifLogger? logger) => Task.FromResult<StubEvents?>(new());
  }

  private sealed class StubMedia : IOnvifServiceFactory<StubMedia>
  {
    public static string[] GetSupportedWsdls() => MediaService.GetSupportedWsdls();
    public static Task<StubMedia?> CreateAsync(string url, CustomBinding binding, string username, string password,
      string wsdlKey, Func<SecurityToken>? tokenFactory, IOnvifLogger? logger) => Task.FromResult<StubMedia?>(new());
  }

  private sealed record StubService(string Url, string Username, string Password) : IOnvifServiceFactory<StubService>
  {
    public static string[] GetSupportedWsdls() => [PtzService2.WSDL_V20, ImagingService2.WSDL_V20];

    public static Task<StubService?> CreateAsync(string url, CustomBinding binding, string username, string password,
      string wsdlKey, Func<SecurityToken>? tokenFactory, IOnvifLogger? logger)
    {
      tokenFactory?.Invoke();
      return Task.FromResult<StubService?>(new(url, username, password));
    }
  }
}
