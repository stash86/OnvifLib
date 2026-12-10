using System.ServiceModel.Channels;

namespace OnvifLib.Tests;

public class MediaCredentialPolicyTests
{
  private readonly MediaCredentialPolicy _policy = new("http://camera.example.test:8080/onvif/device_service");

  [Theory]
  [InlineData("http://CAMERA.example.test:8080/snapshot", true)]
  [InlineData("http://camera.example.test/snapshot", false)]
  [InlineData("https://camera.example.test:8080/snapshot", false)]
  [InlineData("http://other.example.test:8080/snapshot", false)]
  [InlineData("http://camera.example.test.other.example.test:8080/snapshot", false)]
  [InlineData("rtsp://camera.example.test:8080/snapshot", false)]
  public void SnapshotsDefaultToTheConfiguredOrigin(string url, bool allowed) =>
    Assert.Equal(allowed, _policy.AllowsSnapshot(new Uri(url)));

  [Theory]
  [InlineData("rtsp://camera.example.test/live", true)]
  [InlineData("rtsp://camera.example.test:554/live", true)]
  [InlineData("rtsps://camera.example.test:322/live", true)]
  [InlineData("rtsp://camera.example.test:8080/live", true)]
  [InlineData("rtsp://camera.example.test:8554/live", false)]
  [InlineData("rtsp://camera.example.test:0/live", false)]
  [InlineData("rtsp://camera.example.test:/live", false)]
  [InlineData("rtsp://other.example.test/live", false)]
  [InlineData("http://camera.example.test:8080/live", false)]
  public void StreamsRequireAnApprovedHostPortAndProtocol(string url, bool allowed) =>
    Assert.Equal(allowed, _policy.AllowsStream(new Uri(url)));

  [Fact]
  public void ExplicitApprovalIsScopedToOneCameraAndOneOrigin()
  {
    var relay = new Uri("https://relay.example.test:8443/");
    var otherCamera = new MediaCredentialPolicy("http://other-camera.example.test/onvif");
    _policy.ApproveOrigin(relay);
    _policy.ApproveOrigin(new Uri("rtsp://relay.example.test"));

    Assert.True(_policy.AllowsSnapshot(new Uri(relay, "/snapshot")));
    Assert.True(_policy.AllowsStream(new Uri("rtsp://relay.example.test:554/live")));
    Assert.False(otherCamera.AllowsSnapshot(relay));
    Assert.False(_policy.AllowsSnapshot(new Uri("http://relay.example.test:8443/")));
    Assert.False(_policy.AllowsSnapshot(new Uri("https://relay.example.test/")));
    Assert.False(_policy.AllowsStream(new Uri("rtsps://relay.example.test/live")));
    Assert.False(_policy.AllowsStream(new Uri("rtsp://relay.example.test:8554/live")));
  }

  [Fact]
  public void SecureCameraRequiresApprovalBeforePlainRtspAuthentication()
  {
    var policy = new MediaCredentialPolicy("https://camera.example.test/onvif");
    var plain = new Uri("rtsp://camera.example.test/live");
    Assert.False(policy.AllowsStream(plain));
    Assert.True(policy.AllowsStream(new Uri("rtsps://camera.example.test/live")));
    policy.ApproveOrigin(new Uri("rtsp://camera.example.test"));
    Assert.True(policy.AllowsStream(plain));
  }

  [Theory]
  [InlineData(MediaService.WSDL_V20)]
  [InlineData(MediaService.WSDL_V10)]
  [InlineData(ReplayService.WSDL_V10)]
  public async Task AdvertisedMediaServiceCannotDeclareItselfTrusted(string wsdl)
  {
    const string url = "http://relay.example.test/media";
    var advertised = new Dictionary<string, string> { [wsdl] = url };
    var binding = new CustomBinding();
    Task<StubMediaEndpoint?> Select() => OnvifServiceSelector.TryCreateService<StubMediaEndpoint>(
      advertised, binding, "test-user", "dummy", null, null, _policy);

    Assert.Null(await Select());
    _policy.ApproveOrigin(new Uri("http://relay.example.test"));
    Assert.Equal(url, (await Select())?.Url);
  }

  private sealed record StubMediaEndpoint(string Url) : IOnvifServiceFactory<StubMediaEndpoint>
  {
    public static string[] GetSupportedWsdls() => [MediaService.WSDL_V20, MediaService.WSDL_V10, ReplayService.WSDL_V10];
    public static Task<StubMediaEndpoint?> CreateAsync(string url, CustomBinding binding, string username, string password,
      string wsdlKey, Func<SecurityToken>? tokenFactory, IOnvifLogger? logger)
      => Task.FromResult<StubMediaEndpoint?>(new(url));
  }

  [Theory]
  [InlineData("relative")]
  [InlineData("file:///C:/media")]
  [InlineData("https://example.test/media")]
  [InlineData("https://name:dummy@example.test/")]
  [InlineData("https://@example.test/")]
  [InlineData("https://example.test:/")]
  [InlineData("rtsp://example.test:00/")]
  [InlineData("https://example.test/private/..")]
  [InlineData("https://example.test/?signature=dummy")]
  [InlineData("https://example.test/#private")]
  public void InvalidApprovalNeverAuthorizesAnOrigin(string text)
  {
    Assert.Throws<ArgumentException>(() => _policy.ApproveOrigin(new Uri(text, UriKind.RelativeOrAbsolute)));
    Assert.False(_policy.AllowsSnapshot(new Uri("https://example.test/")));
  }

  [Fact]
  public void IPv6AndInternationalizedHostnamesUseTheNetworkIdentity()
  {
    var policy = new MediaCredentialPolicy("http://[2001:db8::10]/onvif");
    Assert.True(policy.AllowsStream(new Uri("rtsp://[2001:db8:0:0:0:0:0:10]/live")));
    Assert.False(policy.AllowsStream(new Uri("rtsp://[2001:db8::11]/live")));
    policy.ApproveOrigin(new Uri("https://bücher.example.test"));
    Assert.True(policy.AllowsSnapshot(new Uri("https://xn--bcher-kva.example.test/image")));
  }

  [Fact]
  public void CameraRejectsAnApprovalListForAnotherDeviceBeforeDiscovery()
  {
    Assert.Throws<ArgumentException>(() =>
      Camera.Create("other.example.test", 8080, "user", "dummy", 15, null, null, _policy));
  }
}
