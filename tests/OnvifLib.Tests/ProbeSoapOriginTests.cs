using OnvifLib.Probe;

namespace OnvifLib.Tests;

public class ProbeSoapOriginTests
{
  [Fact]
  public void MultipleOriginsApplyToTheCameraSelectedAfterTheOptions()
  {
    var options = ProbeOptions.Parse([
      "--soap-origin", "https://broker.example.test:8443", "--soap-origin", "https://services.example.test",
      "--scan", "192.0.2.1", "192.0.2.2", "--xaddr", "https://camera.example.test/onvif/device_service"
    ], out var error);

    Assert.Null(error);
    Assert.NotNull(options);
    Assert.True(options.SoapCredentials.AllowsEndpoint(new Uri("https://broker.example.test:8443/pull")));
    Assert.True(options.SoapCredentials.AllowsEndpoint(new Uri("https://services.example.test/ptz")));
    Assert.True(options.SoapCredentials.AllowsEndpoint(new Uri("https://camera.example.test/imaging")));
    Assert.False(options.SoapCredentials.AllowsEndpoint(new Uri("http://192.0.2.1/onvif/device_service")));
  }

  [Theory]
  [InlineData("https://user:dummy-private@relay.example.test/")]
  [InlineData("https://relay.example.test/?signature=ZHVtbXktcHJpdmF0ZQ==")]
  [InlineData("rtsp://relay.example.test")]
  [InlineData("relative")]
  public void InvalidOriginReturnsUsageErrorWithoutEchoingItsValue(string value)
  {
    Assert.Null(ProbeOptions.Parse(["--xaddr", "https://camera.example.test/onvif", "--soap-origin", value], out var error));
    Assert.Contains("--soap-origin", error);
    Assert.DoesNotContain(value, error);
    Assert.DoesNotContain("dummy-private", error);
    Assert.DoesNotContain("ZHVtbXktcHJpdmF0ZQ==", error);
  }
}
