using OnvifLib.Gui.Infrastructure;

namespace OnvifLib.Tests;

public class RtspCredentialTests
{
  private readonly MediaCredentialPolicy _policy = new("http://camera.example.test:80/onvif/device_service");
  private const string User = "operator";
  private const string Password = "test:@/? password";

  [Fact]
  public void UnapprovedStreamIsPlayableWithoutTheCameraLogin()
  {
    const string url = "rtsp://media.example.test:8554/live?track=2";
    Assert.Equal(url, RtspCredentials.Inject(url, User, Password, _policy));
  }

  [Theory]
  [InlineData("rtsp://camera.example.test:554/live")]
  [InlineData("rtsps://media.example.test:8554/archive?track=2")]
  public void CameraAndExplicitlyApprovedStreamsGetEscapedCredentials(string url)
  {
    _policy.ApproveOrigin(new Uri("rtsps://media.example.test:8554"));
    var result = new Uri(RtspCredentials.Inject(url, User, Password, _policy));

    Assert.Equal(new Uri(url).Host, result.Host);
    Assert.Equal(new Uri(url).PathAndQuery, result.PathAndQuery);
    Assert.Equal($"{User}:{Uri.EscapeDataString(Password)}", result.UserInfo);
  }

  [Fact]
  public void ApprovalForOneOriginDoesNotAuthorizeAnotherPort()
  {
    _policy.ApproveOrigin(new Uri("rtsps://media.example.test:8554"));
    const string otherPort = "rtsps://media.example.test:8555/live";
    Assert.Equal(otherPort, RtspCredentials.Inject(otherPort, User, Password, _policy));
  }

  [Theory]
  [InlineData("rtsp://relay:dummy@camera.example.test/live")]
  [InlineData("rtsp://relay:dummy@media.example.test/live")]
  public void FirmwareIssuedCredentialsArePreserved(string url)
  {
    Assert.Equal(url, RtspCredentials.Inject(url, User, Password, _policy));
  }

  [Fact]
  public void PreparingTheAuthorityPreservesTheResourceOfASignedUrl()
  {
    const string resource = "/recordings/./one%2Ftwo?signature=test%2fvalue&track=1";
    var result = RtspCredentials.Inject("rtsp://camera.example.test" + resource, User, Password, _policy);
    Assert.EndsWith(resource, result);
  }

  [Theory]
  [InlineData("bücher.example.test")]
  [InlineData("[fe80::1%2512]")]
  public void PlayerReceivesTheSameInternationalOrScopedHostThatWasAuthorized(string host)
  {
    var url = new Uri($"rtsp://{host}/live");
    var policy = new MediaCredentialPolicy($"http://{host}/onvif");
    var result = new Uri(RtspCredentials.Inject(url.OriginalString, User, Password, policy));
    Assert.Equal(url.IdnHost, result.IdnHost);
    Assert.NotEmpty(result.UserInfo);
  }

  [Theory]
  [InlineData("live/substream")]
  [InlineData("file:///example")]
  [InlineData("http://camera.example.test/")]
  [InlineData("rtsp://camera.example.test:0/live")]
  [InlineData("rtsp://camera.example.test:/live")]
  [InlineData("rtsp://camera.example.test:invalid/live")]
  [InlineData("rtsp://reader@operator@camera.example.test/live")]
  [InlineData("rtsp://camera.example.test/live%xy")]
  [InlineData("rtsp://camera.example.test/live stream")]
  [InlineData("rtsp://camera.example.test\\invalid/live")]
  [InlineData("rtsp://camera.example.test/line\nbreak")]
  public void InvalidPlayerInputsFailWithoutEchoingTheUriOrCredentials(string url)
  {
    var error = Assert.Throws<UriFormatException>(() => RtspCredentials.Inject(url, User, Password, _policy));
    Assert.DoesNotContain(url, error.Message);
    Assert.DoesNotContain(Password, error.Message);
  }

  [Fact]
  public void ExplicitlyDirectedPublicHelperStillSupportsAnAlternateServer()
  {
    var uri = new Uri(RtspCredentials.Inject("rtsp://media.example.test/live", User, Password));
    Assert.Equal($"{User}:{Uri.EscapeDataString(Password)}", uri.UserInfo);
  }

  [Fact]
  public void ExplicitlyDirectedPublicHelperKeepsAnEmptyResultOrAnonymousInput()
  {
    Assert.Equal("", RtspCredentials.Inject("", User, Password));
    const string url = "rtsp://MEDIA.example.test";
    Assert.Equal(url, RtspCredentials.Inject(url, "", ""));
  }

  [Fact]
  public void AnUnboundViewStillValidatesBeforeHandingTheUrlToAPlayer()
  {
    const string url = "rtsp://media.example.test/live";
    Assert.Equal(url, RtspCredentials.ForCamera(url, null));
    Assert.Throws<UriFormatException>(() => RtspCredentials.ForCamera("file:///example", null));
  }
}
