using System.Net;
using System.Net.Http.Headers;

namespace OnvifLib.Tests;

public class SnapshotCredentialTests
{
  private static readonly Uri Camera = new("https://camera.example.test/onvif/device_service");
  private readonly MediaCredentialPolicy _policy = new(Camera.AbsoluteUri);

  [Theory]
  [InlineData("https://camera.example.test/snapshot", true)]
  [InlineData("https://gallery.example.test/snapshot", false)]
  [InlineData("https://camera.example.test:8443/snapshot", false)]
  public async Task TheFirstRequestUsesOnlyCredentialsApprovedForItsOrigin(string url, bool authorized)
  {
    var requests = new List<(Uri Destination, bool Authenticated)>();
    var destination = new Uri(url);
    var image = await DownloadAsync(destination, requests, _ => Image());

    Assert.Equal((destination, authorized), Assert.Single(requests));
    Assert.Equal("image/jpeg", image.MimeType);
    Assert.Equal(new byte[] { 1, 2, 3 }, image.Data);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task RedirectsReevaluateAuthorizationAndPreserveRelativePaths(bool approveServer)
  {
    var external = new Uri("https://gallery.example.test:8443/");
    if (approveServer) _policy.ApproveOrigin(external);
    var requests = new List<(Uri Destination, bool Authenticated)>();
    await DownloadAsync(new Uri(Camera, "/start"), requests, uri => uri.AbsolutePath switch
    {
      "/start" => Redirect("/next"),
      "/next" => Redirect(new Uri(external, "/image?signature=example").AbsoluteUri),
      _ => Image(),
    });

    Assert.Equal(new[]
    {
      (new Uri(Camera, "/start"), true),
      (new Uri(Camera, "/next"), true),
      (new Uri(external, "/image?signature=example"), approveServer),
    }, requests);
  }

  [Theory]
  [InlineData("http://gallery.example.test/image")]
  [InlineData("file:///image")]
  public async Task BlockedRedirectsMakeNoSecondRequest(string location)
  {
    _policy.ApproveOrigin(new Uri("http://gallery.example.test/"));
    var requests = new List<(Uri Destination, bool Authenticated)>();
    await Assert.ThrowsAsync<HttpRequestException>(() =>
      DownloadAsync(new Uri(Camera, "/start"), requests, _ => Redirect(location)));
    Assert.Equal((new Uri(Camera, "/start"), true), Assert.Single(requests));
  }

  [Fact]
  public async Task RemovingUserInfoPreservesTheAuthorizedIpv6Interface()
  {
    var initial = new Uri("https://example-user:example-password@[fe80::1%2512]:8443/camera.jpg");
    var cameraPolicy = new MediaCredentialPolicy(initial.OriginalString);
    var requests = new List<(Uri Destination, bool Authenticated)>();
    var second = new Uri("https://[fe80::1%2513]:8443/other.jpg");
    await DownloadAsync(initial, requests, uri => uri.AbsolutePath == "/camera.jpg" ? Redirect(second.OriginalString) : Image(),
      policy: cameraPolicy);

    Assert.Equal(2, requests.Count);
    Assert.True(requests[0].Authenticated);
    Assert.Empty(requests[0].Destination.UserInfo);
    Assert.Equal(initial.IdnHost, requests[0].Destination.IdnHost);
    Assert.False(requests[1].Authenticated);
    Assert.Equal(second.IdnHost, requests[1].Destination.IdnHost);
  }

  [Fact]
  public async Task UnapprovedAuthenticationChallengeDoesNotRetryOrLogSnapshotSecrets()
  {
    var logger = new CaptureErrors();
    var requests = new List<(Uri Destination, bool Authenticated)>();
    var uri = new Uri("https://example-user:example-password@gallery.example.test/image?token=example-query&signature=ZXhhbXBsZS1xdWVyeQ%3D%3D");
    var failure = await Assert.ThrowsAsync<HttpRequestException>(() => DownloadAsync(uri, requests, _ =>
      new HttpResponseMessage(HttpStatusCode.Unauthorized)
      {
        ReasonPhrase = "example-reason",
        Content = new StringContent("example-body"),
      }, logger));

    var request = Assert.Single(requests);
    Assert.False(request.Authenticated);
    Assert.Empty(request.Destination.UserInfo);
    Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
    var diagnostics = Assert.Single(logger.Errors) + failure.ToString();
    Assert.Contains("401", diagnostics);
    foreach (var secret in new[] { "example-user", "example-password", "example-query", "ZXhhbXBsZS1xdWVyeQ", "example-reason", "example-body" })
      Assert.DoesNotContain(secret, diagnostics);
  }

  [Fact]
  public void TransportsFollowOnlyExplicitRedirectsAndTheAnonymousTransportHasNoCredentialsOrCookies()
  {
    using var anonymous = MediaService.CreateImageHandler(null);
    using var authenticated = MediaService.CreateImageHandler(new NetworkCredential("camera-user", "test-password"));
    Assert.False(anonymous.AllowAutoRedirect);
    Assert.False(authenticated.AllowAutoRedirect);
    Assert.Null(anonymous.Credentials);
    Assert.False(anonymous.UseCookies);
    Assert.True(authenticated.UseCookies);
    Assert.NotNull(authenticated.Credentials);
  }

  [Theory]
  [InlineData(null)]
  [InlineData(8)]
  public async Task SnapshotExactlyAtTheLimitPreservesItsBytes(int? contentLength)
  {
    byte[] image = [0xff, 0xd8, 0, 1, 2, 3, 0xff, 0xd9];
    var body = new ObservedBody(image);
    var result = await DownloadAsync(new Uri(Camera, "/exact"), [], _ => ResponseWithBody(body, contentLength),
      maxBytes: image.Length);

    Assert.Equal(image, result.Data);
    Assert.Equal((long)image.Length, body.PositionAtDisposal);
    Assert.True(body.ReadWithDeadline);
  }

  [Theory]
  [InlineData(null)]
  [InlineData(1)]
  public async Task StreamedSnapshotStopsAtTheFirstExcessByte(int? contentLength)
  {
    const int limit = 8;
    var body = new ObservedBody(new byte[32]);
    var url = new Uri(Camera, "/large?signature=fixture-snapshot-signature");
    var logger = new CaptureErrors();
    var failure = await Assert.ThrowsAsync<HttpRequestException>(() =>
      DownloadAsync(url, [], _ => ResponseWithBody(body, contentLength), logger, maxBytes: limit));

    Assert.Equal((long)limit + 1, body.PositionAtDisposal);
    Assert.DoesNotContain("fixture-snapshot-signature", failure.ToString());
    Assert.All(logger.Errors, message => Assert.DoesNotContain("fixture-snapshot-signature", message));
  }

  [Fact]
  public async Task DeclaredOversizedSnapshotIsRejectedBeforeReading()
  {
    var body = new ObservedBody([1]);
    using var client = new HttpClient(new ReplyHandler(_ => ResponseWithBody(body, MediaService.MaxSnapshotBytes + 1)));
    await Assert.ThrowsAsync<HttpRequestException>(() =>
      MediaService.ReadSnapshotAsync(new Uri(Camera, "/large"), _policy, _ => client, client, null));

    Assert.Equal(0L, body.PositionAtDisposal);
  }

  [Theory]
  [InlineData(null)]
  [InlineData(32)]
  public async Task RedirectAndErrorBodiesAreDisposedUnread(int? contentLength)
  {
    var redirectBody = new ObservedBody(new byte[32]);
    var errorBody = new ObservedBody(new byte[32]);
    var requests = new List<(Uri Destination, bool Authenticated)>();
    var failure = await Assert.ThrowsAsync<HttpRequestException>(() => DownloadAsync(new Uri(Camera, "/start"), requests, uri =>
    {
      if (uri.AbsolutePath == "/denied")
        return ResponseWithBody(errorBody, contentLength, HttpStatusCode.Forbidden);
      var redirect = ResponseWithBody(redirectBody, contentLength, HttpStatusCode.Found);
      redirect.Headers.Location = new Uri("/denied", UriKind.Relative);
      return redirect;
    }, maxBytes: 8));

    Assert.Equal(HttpStatusCode.Forbidden, failure.StatusCode);
    Assert.Equal(2, requests.Count);
    Assert.Equal(0L, redirectBody.PositionAtDisposal);
    Assert.Equal(0L, errorBody.PositionAtDisposal);
  }

  private async Task<ImageResult> DownloadAsync(Uri destination, List<(Uri Destination, bool Authenticated)> requests,
    Func<Uri, HttpResponseMessage> respond, IOnvifLogger? logger = null, MediaCredentialPolicy? policy = null,
    int maxBytes = MediaService.MaxSnapshotBytes)
  {
    using var authenticated = new HttpClient(new ReplyHandler(uri =>
    {
      requests.Add((uri, true));
      return respond(uri);
    }));
    using var anonymous = new HttpClient(new ReplyHandler(uri =>
    {
      requests.Add((uri, false));
      return respond(uri);
    }));
    return await MediaService.ReadSnapshotAsync(destination, policy ?? _policy, _ => authenticated, anonymous, logger, maxBytes);
  }

  private static HttpResponseMessage ResponseWithBody(ObservedBody body, int? contentLength,
    HttpStatusCode status = HttpStatusCode.OK)
  {
    var response = new HttpResponseMessage(status) { Content = new StreamContent(body) };
    response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
    response.Content.Headers.ContentLength = contentLength;
    return response;
  }

  private sealed class ObservedBody(byte[] bytes) : MemoryStream(bytes, writable: false)
  {
    // Like a network stream, this body cannot supply a length to StreamContent.
    public override bool CanSeek => false;
    public long? PositionAtDisposal { get; private set; }
    public bool ReadWithDeadline { get; private set; }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
      ReadWithDeadline |= cancellationToken.CanBeCanceled;
      return base.ReadAsync(buffer, cancellationToken);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
      ReadWithDeadline |= cancellationToken.CanBeCanceled;
      return base.ReadAsync(buffer, offset, count, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
      if (disposing && CanRead) PositionAtDisposal = Position;
      base.Dispose(disposing);
    }
  }

  private static HttpResponseMessage Image()
  {
    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
    response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
    return response;
  }

  private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
  {
    Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
  };

  private sealed class ReplyHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
      Task.FromResult(respond(request.RequestUri!));
  }

  private sealed class CaptureErrors : IOnvifLogger
  {
    public List<string> Errors { get; } = [];
    public void Debug(string message) { }
    public void Info(string message) { }
    public void Warning(string message) { }
    public void Error(string message) => Errors.Add(message);
  }
}
