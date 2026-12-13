using System.Net;
using System.ServiceModel;
using System.Text;
using OnvifLib.Gui.Infrastructure;

namespace OnvifLib.Tests;

public class AccountOperationLoggingTests
{
  private const string Dummy = "fixture-pass-71";
  private static readonly string Encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(Dummy));
  private readonly UiLogger _logger = new();

  private static FaultException SenderFault(string name, string ns, string reason)
  {
    var code = FaultCode.CreateSenderFaultCode(new FaultCode(name, ns));
    return new FaultException(new FaultReason(reason), code, "urn:onvif:test:fault");
  }

  [Fact]
  public void LibraryLogKeepsTheNestedFaultCodeAndStackWithoutEchoingAnyBranch()
  {
    var fault = SenderFault("InvalidArgVal", "http://www.onvif.org/ver10/error", Dummy);
    void Fail() => throw new AggregateException(Encoded, new TimeoutException(Dummy), fault);
    var failure = Assert.Throws<AggregateException>(Fail);

    var log = OnvifErrors.Describe(failure);
    Assert.Contains("SOAP fault InvalidArgVal", log);
    Assert.Contains(nameof(TimeoutException), log);
    Assert.False(string.IsNullOrEmpty(failure.StackTrace));
    Assert.Contains(failure.StackTrace!, log);
    Assert.DoesNotContain(Dummy, log);
    Assert.DoesNotContain(Encoded, log);
  }

  [Fact]
  public void LibraryLogRetainsTheMessageAndStackForOrdinaryFailures()
  {
    static void Fail() => throw new InvalidOperationException("configuration missing");
    var failure = Assert.Throws<InvalidOperationException>(Fail);
    Assert.Equal(failure.ToString(), OnvifErrors.Describe(failure));
    Assert.Equal("TimeoutException: timed out", OnvifErrors.Describe(new TimeoutException("timed out")));
  }

  [Fact]
  public async Task CredentialWriteKeepsHttpStatusAndStackWithoutLoggingTheResponseBody()
  {
    var runner = new OperationRunner(_logger);
    var failure = new InvalidOperationException(Encoded, new HttpRequestException(Dummy, null, HttpStatusCode.BadRequest));
    Assert.False(await runner.RunAsync("SetUser", () => throw failure, containsCredentials: true));

    var text = await CapturedFailure(runner);
    Assert.Contains("400", runner.Status);
    Assert.Contains(nameof(InvalidOperationException), text);
    Assert.Contains(nameof(HttpRequestException), text);
    Assert.False(string.IsNullOrEmpty(failure.StackTrace));
    Assert.Contains(failure.StackTrace!, text);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task WrappedFaultKeepsItsCodeWithoutLoggingTheReasonOrTheWrapper(bool containsCredentials)
  {
    var runner = new OperationRunner(_logger);
    var fault = SenderFault("PasswordTooWeak", "http://www.onvif.org/ver10/error", Dummy);
    Assert.False(await runner.RunAsync("Test operation", () => throw new CommunicationException(Encoded, fault), containsCredentials));

    await CapturedFailure(runner);
    Assert.Contains("PasswordTooWeak", runner.Status);
  }

  [Fact]
  public async Task NormalOperationKeepsTroubleshootingTextAndRemovesCredentialsFromUrls()
  {
    var runner = new OperationRunner(_logger);
    Assert.False(await runner.RunAsync($"GetStreamUri [https://camera.example.test/profile?key={Encoded}]", () => throw new InvalidOperationException(
      $"Unable to open rtsp://reader:{Dummy}@camera.example.test/live?signature={Encoded}")));

    Assert.Contains("Unable to open", await CapturedFailure(runner));
    Assert.Contains("camera.example.test/live", runner.Status);
  }

  [Fact]
  public async Task UnknownFaultCodeCannotEchoACredentialInAccountDiagnostics()
  {
    var runner = new OperationRunner(_logger);
    var fault = SenderFault(Dummy, "urn:example:vendor", Encoded);
    Assert.False(await runner.RunAsync("CreateUser", () => throw fault, containsCredentials: true));

    Assert.Contains("SOAP fault", await CapturedFailure(runner));
  }

  [Fact]
  public async Task DirectReportRedactsTheUrlInStatusAndLog()
  {
    var runner = new OperationRunner(_logger);
    runner.Report($"Player could not open rtsp://reader:{Dummy}@camera.example.test/live?signature={Encoded}", isError: true);

    const string expected = "Player could not open rtsp://camera.example.test/live";
    Assert.True(runner.StatusIsError);
    Assert.Equal(expected, runner.Status);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var batches = _logger.ReadBatchesAsync(timeout.Token).GetAsyncEnumerator();
    Assert.True(await batches.MoveNextAsync());
    Assert.Equal(expected, Assert.Single(batches.Current).Message);
  }

  private async Task<string> CapturedFailure(OperationRunner runner)
  {
    Assert.True(runner.StatusIsError);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var batches = _logger.ReadBatchesAsync(timeout.Token).GetAsyncEnumerator();
    Assert.True(await batches.MoveNextAsync());
    var log = Assert.Single(batches.Current, e => e.Level == LogLevel.Error);
    var text = string.Join("\n", batches.Current.Select(e => e.Message).Append(runner.Status));
    Assert.DoesNotContain(Dummy, text);
    Assert.DoesNotContain(Encoded, text);
    return log.Message;
  }
}
