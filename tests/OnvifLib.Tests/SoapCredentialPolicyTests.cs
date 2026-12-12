namespace OnvifLib.Tests;

public class SoapCredentialPolicyTests
{
  private const string CameraUrl = "https://camera.example.test/onvif/device_service";

  [Theory]
  [InlineData("https://CAMERA.example.test:443/onvif/events", true)]
  [InlineData("http://camera.example.test:443/onvif/events", false)]
  [InlineData("https://camera.example.test:8443/onvif/events", false)]
  [InlineData("https://camera.example.test.other.example.test/onvif/events", false)]
  [InlineData("rtsp://camera.example.test/pull", false)]
  [InlineData("/onvif/events", false)]
  public void AdvertisedAddressesMustMatchTheCameraOrigin(string address, bool allowed)
  {
    var policy = new SoapCredentialPolicy(CameraUrl);
    Assert.Equal(allowed, policy.AllowsEndpoint(new Uri(address, UriKind.RelativeOrAbsolute)));
  }

  [Fact]
  public void ApprovalsAreSpecificToTheCameraProtocolHostPortAndPurpose()
  {
    var soap = new SoapCredentialPolicy(CameraUrl);
    var otherCamera = new SoapCredentialPolicy("https://other-camera.example.test/");
    var media = new MediaCredentialPolicy(CameraUrl);
    var mediaHost = new Uri("https://media.example.test");
    var eventHost = new Uri("https://events.example.test:8443");
    media.ApproveOrigin(mediaHost);
    soap.ApproveOrigin(eventHost);

    Assert.True(soap.AllowsEndpoint(new Uri(eventHost, "/pull/42?subscription=fixture")));
    Assert.False(soap.AllowsEndpoint(new Uri("http://events.example.test:8443/pull/42")));
    Assert.False(soap.AllowsEndpoint(new Uri("https://events.example.test/pull/42")));
    Assert.False(otherCamera.AllowsEndpoint(eventHost));
    Assert.False(soap.AllowsEndpoint(mediaHost));
    Assert.False(media.AllowsSnapshot(eventHost));
  }

  [Theory]
  [InlineData("rtsp://external.example.test")]
  [InlineData("file:///external.example.test")]
  [InlineData("https://external.example.test/subscriptions")]
  [InlineData("https://external.example.test/private/..")]
  [InlineData("https://external.example.test/?token=fixture")]
  [InlineData("https://user:fixture@external.example.test")]
  [InlineData("https://external.example.test:/")]
  [InlineData("relative")]
  public void OnlyBareHttpOriginsCanBeApproved(string text)
  {
    var policy = new SoapCredentialPolicy(CameraUrl);
    Assert.Throws<ArgumentException>(() => policy.ApproveOrigin(new Uri(text, UriKind.RelativeOrAbsolute)));
    Assert.False(policy.AllowsEndpoint(new Uri("https://external.example.test")));
  }
}
