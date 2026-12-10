using System.ServiceModel.Channels;
using System.Text;
using OnvifLib;

namespace OnvifLib.Tests;

public class DiagnosticUrlTests
{
  [Theory]
  [InlineData("https://operator:dummy@camera.example.test:8443/onvif/media?signature=dummy#dummy", "https://camera.example.test:8443/onvif/media")]
  [InlineData("rtsp://user:p%40ss@192.0.2.40:8554/live/main", "rtsp://192.0.2.40:8554/live/main")]
  [InlineData("rtsps://user:dummy@[2001:db8::1]:322/live?token=dummy", "rtsps://[2001:db8::1]:322/live")]
  [InlineData("rtsp://reader:dummy@[fe80::10%2512]/archive?sig=dummy", "rtsp://[fe80::10%2512]/archive")]
  [InlineData("http://camera.example.test/img?sig=dummy", "http://camera.example.test/img")]
  [InlineData("https://camera.example.test/onvif#dummy", "https://camera.example.test/onvif")]
  [InlineData("https://camera.example.test/onvif?token=!!!:::", "https://camera.example.test/onvif")]
  [InlineData("rtsp://viewer:dummy@camera.example.test", "rtsp://camera.example.test")]
  [InlineData("https://viewer:dummy'word@camera.example.test/img?sig=dummy", "https://camera.example.test/img")]
  [InlineData("http://camera.example.test:8080/onvif/services", "http://camera.example.test:8080/onvif/services")]
  public void NetworkUrlsKeepOnlyTheirSafeLocation(string input, string expected)
  {
    Assert.Equal(expected, DiagnosticUrls.Redact(input));
    Assert.Equal(expected, DiagnosticUrls.Redact(expected));
  }

  [Fact]
  public void PreservesOrdinaryTextAndRedactsEachAddressInADiagnostic()
  {
    const string input = "GetServices failed for 'HTTP://name:dummy@camera.example.test/device?auth=secret'.\nXAddrs: http://left.test/a?q=first rtsp://viewer:second@right.test/b";
    const string expected = "GetServices failed for 'HTTP://camera.example.test/device'.\nXAddrs: http://left.test/a rtsp://right.test/b";
    Assert.Equal(expected, DiagnosticUrls.Redact(input));
    Assert.Equal("HTTP: 401 Unauthorized.", DiagnosticUrls.Redact("HTTP: 401 Unauthorized."));
  }

  [Theory]
  [InlineData("https://:bad/dummy?sig=dummy")]
  [InlineData("rtsp://one@two:dummy@camera.example.test/resource")]
  [InlineData("http:/user:dummy@camera.example.test/resource")]
  [InlineData(@"http://camera.example.test\dummy?sig=dummy")]
  public void MalformedAddressIsOmitted(string input)
  {
    var safe = DiagnosticUrls.Redact("Cannot open " + input);
    Assert.Equal("Cannot open [redacted URL]", safe);
  }

  [Theory]
  [InlineData("/preview/a%2Fb?signature=dummy#private", "/preview/a%2Fb")]
  [InlineData("//operator:dummy@relay.test:8080/img?key=dummy", "//relay.test:8080/img")]
  [InlineData("relative/path?auth=dummy", "relative/path")]
  [InlineData("urn:onvif:device-ID", "urn:onvif:device-ID")]
  [InlineData("https://viewer:spaced password@camera.test/image", "[redacted URL]")]
  [InlineData("rtsp://cam.test/proxy/http://reader:dummy@relay.test/stream", "[redacted URL]")]
  public void SchemaUriFieldsHandleRelativeAndAmbiguousAddresses(string input, string expected) =>
    Assert.Equal(expected, DiagnosticUrls.RedactUriValue(input));

  [Fact]
  public void XmlSchemaAddressListSanitizesAllMembers()
  {
    Assert.Equal("https://a.test/d //b.test/path", DiagnosticUrls.RedactUriValue(
      "https://account:dummy@a.test/d?token=dummy\n//user:dummy@b.test/path#signature", allowList: true));
    Assert.Equal("[redacted URL]", DiagnosticUrls.RedactUriValue(
      "https://valid.test/a http:/malformed:dummy@host", allowList: true));
  }

  [Fact]
  public void AllTextLevelsSanitizeBeforeForwardingToTheCaller()
  {
    const string secret = "dummy-log-credential";
    var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
    string message = $"SOAP endpoint https://reader:{secret}@relay.test/path?key={encoded} failed";
    var sink = new Capture();
    var logger = DiagnosticUrls.ForText(sink)!;
    Assert.Same(logger, DiagnosticUrls.ForText(logger));
    Assert.Same(sink, DiagnosticUrls.ForSoap(logger));
    logger.Debug(message);
    logger.Info(message);
    logger.Warning(message);
    logger.Error(message);

    Assert.Equal(new[] { "Debug", "Info", "Warning", "Error" }, sink.Messages.Select(item => item.Level));
    foreach (var (_, text) in sink.Messages)
    {
      Assert.Equal("SOAP endpoint https://relay.test/path failed", text);
      Assert.DoesNotContain(secret, text);
      Assert.DoesNotContain(encoded, text);
    }
  }

  [Fact]
  public async Task AServiceFailureDoesNotExposeItsEndpointOrExceptionUrl()
  {
    const string secret = "dummy-service-value";
    var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
    var endpoint = $"http://operator:{secret}@device.test/onvif/service?signature={encoded}";
    var logger = new Capture();
    var services = new Dictionary<string, string> { ["diagnostic-test-service"] = endpoint };
    var instance = await OnvifServiceSelector.TryCreateService<FailingService>(services, new CustomBinding(), "", "", logger: logger);
    Assert.Null(instance);
    var (_, text) = Assert.Single(logger.Messages);
    Assert.Contains("http://device.test/onvif/service", text);
    Assert.Contains("InvalidOperationException", text);
    Assert.Contains("Failed to access ", text);
    Assert.DoesNotContain(secret, text);
    Assert.DoesNotContain(encoded, text);
  }

  private sealed class FailingService : IOnvifServiceFactory<FailingService>
  {
    public static string[] GetSupportedWsdls() => ["diagnostic-test-service"];
    public static Task<FailingService?> CreateAsync(string url, CustomBinding binding, string username, string password,
      string wsdlKey, Func<SecurityToken>? tokenFactory, IOnvifLogger? logger) =>
      Task.FromException<FailingService?>(new InvalidOperationException(url.Contains("dummy-service-value", StringComparison.Ordinal)
        ? "Failed to access " + url : "The service received a modified endpoint"));
  }

  private sealed class Capture : IOnvifLogger
  {
    public List<(string Level, string Text)> Messages { get; } = [];
    public void Debug(string message) => Messages.Add(("Debug", message));
    public void Info(string message) => Messages.Add(("Info", message));
    public void Warning(string message) => Messages.Add(("Warning", message));
    public void Error(string message) => Messages.Add(("Error", message));
  }
}
