using System.Net;
using System.ServiceModel.Channels;

namespace OnvifLib.Tests;

public class SoapTransportTests
{
  [Theory]
  [InlineData("http")]
  [InlineData("https")]
  public void DeviceBindingUsesTheEndpointsTransportAndPreservesSoapSettings(string scheme)
  {
    var provider = new CustomBindingProvider(17, cacheKey: $"{scheme}://camera.example.test/device");
    var binding = provider.Current;
    var transport = Assert.Single(binding.Elements.OfType<HttpTransportBindingElement>());
    var encoding = Assert.Single(binding.Elements.OfType<TextMessageEncodingBindingElement>());

    Assert.Equal(scheme, transport.Scheme);
    Assert.Equal(MessageVersion.Soap12WSAddressing10, encoding.MessageVersion);
    Assert.Equal(4 * 1024 * 1024L, transport.MaxReceivedMessageSize);
    Assert.Equal(TimeSpan.FromSeconds(17), binding.OpenTimeout);
    Assert.Equal(binding.OpenTimeout, binding.SendTimeout);
    Assert.Equal(binding.OpenTimeout, binding.ReceiveTimeout);
    Assert.Equal(binding.OpenTimeout, binding.CloseTimeout);
  }

  [Theory]
  [InlineData("http", AuthenticationSchemes.Basic, false)]
  [InlineData("https", AuthenticationSchemes.Basic, true)]
  [InlineData("http", AuthenticationSchemes.Digest, true)]
  [InlineData("https", AuthenticationSchemes.Digest, true)]
  public void AuthChallengeHonorsTheEndpointTransport(string scheme, AuthenticationSchemes challenge, bool accepted)
  {
    var url = $"{scheme}://camera.example.test/challenge/{challenge}";
    var provider = new CustomBindingProvider(15, AuthenticationSchemes.Anonymous, url);
    var error = new HttpRequestException($"The server requested {challenge} authentication.", null, HttpStatusCode.Unauthorized);

    Assert.Equal(accepted, provider.TrySwitchToChallenged(error));
    Assert.Equal(accepted ? challenge : AuthenticationSchemes.Anonymous, provider.Scheme);
    Assert.Equal(scheme, provider.Current.Scheme);
  }

  [Fact]
  public void PlainHttpCanNegotiateDigestWhenTheChallengeAlsoOffersBasic()
  {
    var provider = new CustomBindingProvider(15, AuthenticationSchemes.Anonymous, "http://camera.example.test/multiple");
    var error = new Exception("The authentication schemes offered are Basic and Digest.");
    Assert.True(provider.TrySwitchToChallenged(error));
    Assert.Equal(AuthenticationSchemes.Digest, provider.Scheme);
  }

  [Theory]
  [InlineData("http", AuthenticationSchemes.Anonymous)]
  [InlineData("https", AuthenticationSchemes.Basic)]
  public void CachedBasicIsRecheckedAgainstTheCurrentConnectionsPolicy(string scheme, AuthenticationSchemes expected)
  {
    var url = $"{scheme}://camera.example.test/cached-basic";
    AuthSchemeCache.Set(url, AuthenticationSchemes.Basic);

    var provider = new CustomBindingProvider(15, cacheKey: url);

    Assert.Equal(expected, provider.Scheme);
    Assert.Equal(scheme, provider.Current.Scheme);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("opaque cache key")]
  public void ProviderWithoutAnEndpointDefaultsToHttpAndRequiresExplicitBasic(string? cacheKey)
  {
    var provider = new CustomBindingProvider(15, AuthenticationSchemes.Anonymous, cacheKey);

    Assert.Equal("http", provider.Current.Scheme);
    Assert.False(provider.TrySwitchToChallenged(new Exception("Basic authentication required")));
    Assert.Equal(AuthenticationSchemes.Anonymous, provider.Scheme);
    Assert.True(provider.SwitchToBasic());
    Assert.Equal(AuthenticationSchemes.Basic, provider.Scheme);
    Assert.Equal(AuthenticationSchemes.Anonymous, new CustomBindingProvider(15, cacheKey).Scheme);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("cached-legacy-device")]
  public void PlaintextOptInWithNoEndpointCannotAuthorizeAutomaticBasic(string? cacheKey)
  {
    if (cacheKey != null)
      AuthSchemeCache.Set(cacheKey, AuthenticationSchemes.Basic);
    Assert.Throws<ArgumentException>("cacheKey", () => new CustomBindingProvider(15, cacheKey, allowPlaintextBasic: true));
  }

  [Fact]
  public void ExplicitInitialBasicSchemeStillWorksForAPlainHttpBinding()
  {
    var provider = new CustomBindingProvider(15, AuthenticationSchemes.Basic, "http://camera.example.test/manual");
    Assert.Equal("http", provider.Current.Scheme);
    Assert.Equal(AuthenticationSchemes.Basic, provider.Scheme);
  }

  [Fact]
  public async Task ExplicitBasicWithoutACacheKeyIsScopedWhenTheServiceEndpointIsKnown()
  {
    var provider = new CustomBindingProvider(15, AuthenticationSchemes.Basic);
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = "http://manual.example.test/service" };

    var service = await OnvifServiceSelector.TryCreateService<StubService>(services, provider.Current, "fixture-user", "fixture-password");
    Assert.NotNull(service);
    Assert.Equal(AuthenticationSchemes.Basic, CustomBindingProvider.SchemeOf(service.Binding));

    var same = CustomBindingProvider.ForEndpoint(service.Binding, "http://manual.example.test/subscription");
    var other = CustomBindingProvider.ForEndpoint(service.Binding, "http://other-manual.example.test/subscription");
    Assert.Equal(AuthenticationSchemes.Basic, same.Scheme);
    Assert.Equal(AuthenticationSchemes.Anonymous, other.Scheme);
    Assert.False(other.TrySwitchToChallenged(new Exception("Basic authentication required")));
  }

  [Fact]
  public void AllowingBasicOnOneConnectionDoesNotOptInTheNextConnection()
  {
    const string url = "http://camera.example.test/legacy-device";
    AuthSchemeCache.Set(url, AuthenticationSchemes.Anonymous);
    var provider = new CustomBindingProvider(15, url, allowPlaintextBasic: true);

    Assert.True(provider.TrySwitchToChallenged(new Exception("Basic authentication required")));
    provider.RememberWorking();
    Assert.Equal(AuthenticationSchemes.Basic, new CustomBindingProvider(15, url, allowPlaintextBasic: true).Scheme);
    Assert.Equal(AuthenticationSchemes.Anonymous, new CustomBindingProvider(15, url).Scheme);
  }

  [Theory]
  [InlineData("http://CAMERA.example.test:8080", false, true)]
  [InlineData("http://camera.example.test:8081", false, false)]
  [InlineData("http://other.example.test:8080", false, false)]
  [InlineData("http://camera.example.test:8081", true, false)]
  [InlineData("http://other.example.test:8080", true, false)]
  public void PullPointChecksItsOwnOriginBeforeReusingBasic(string origin, bool cached, bool allowed)
  {
    var provider = new CustomBindingProvider(15, "http://camera.example.test:8080/events", allowPlaintextBasic: true);
    var pullUrl = $"{origin}/pull/{cached}";
    if (cached)
      AuthSchemeCache.Set(pullUrl, AuthenticationSchemes.Basic);

    var pull = CustomBindingProvider.ForEndpoint(provider.Current, pullUrl, AuthenticationSchemes.Basic);

    Assert.Equal("http", pull.Current.Scheme);
    Assert.Equal(allowed ? AuthenticationSchemes.Basic : AuthenticationSchemes.Anonymous, pull.Scheme);
    Assert.True(pull.SwitchToDigest());
    Assert.Equal(allowed, pull.TrySwitchToChallenged(new Exception("Basic authentication required")));
  }

  [Fact]
  public void BlockedCachedBasicAtThePullPointKeepsTheDevicesDigestScheme()
  {
    var device = new CustomBindingProvider(15, AuthenticationSchemes.Digest, "http://digest.example.test/device");
    const string pullUrl = "http://digest.example.test/pull";
    AuthSchemeCache.Set(pullUrl, AuthenticationSchemes.Basic);

    var pull = CustomBindingProvider.ForEndpoint(device.Current, pullUrl);

    Assert.Equal(AuthenticationSchemes.Digest, pull.Scheme);
    Assert.False(pull.TrySwitchToChallenged(new Exception("Basic authentication required")));
  }

  [Fact]
  public async Task ServiceAndPullPointIndependentlyRetainCustomizedBindingSettings()
  {
    var device = new CustomBindingProvider(15, cacheKey: "https://custom.example.test/device").Current;
    device.SendTimeout = TimeSpan.FromSeconds(42);
    var transport = device.Elements.Find<HttpTransportBindingElement>()!;
    transport.MaxReceivedMessageSize = 8_000_000;
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = "https://custom.example.test/ptz" };

    var service = await OnvifServiceSelector.TryCreateService<StubService>(services, device, "", "");
    Assert.NotNull(service);
    var pull = CustomBindingProvider.ForEndpoint(service.Binding, "https://custom.example.test/pull").Current;
    Assert.Equal(device.SendTimeout, service.Binding.SendTimeout);
    Assert.Equal(device.SendTimeout, pull.SendTimeout);
    var serviceTransport = service.Binding.Elements.Find<HttpTransportBindingElement>()!;
    var pullTransport = pull.Elements.Find<HttpTransportBindingElement>()!;
    Assert.Equal(transport.MaxReceivedMessageSize, serviceTransport.MaxReceivedMessageSize);
    Assert.Equal(transport.MaxReceivedMessageSize, pullTransport.MaxReceivedMessageSize);

    pullTransport.MaxReceivedMessageSize = 2_000_000;
    service.Binding.SendTimeout = TimeSpan.FromSeconds(5);
    Assert.Equal(8_000_000L, transport.MaxReceivedMessageSize);
    Assert.Equal(8_000_000L, serviceTransport.MaxReceivedMessageSize);
    Assert.Equal(TimeSpan.FromSeconds(42), device.SendTimeout);
    Assert.Equal(TimeSpan.FromSeconds(42), pull.SendTimeout);
  }

  [Theory]
  [InlineData("https", "http", AuthenticationSchemes.Basic, AuthenticationSchemes.Anonymous)]
  [InlineData("http", "https", AuthenticationSchemes.Digest, AuthenticationSchemes.Digest)]
  public async Task AdvertisedSoapServiceUsesItsOwnTransport(string deviceScheme, string serviceScheme,
    AuthenticationSchemes deviceAuth, AuthenticationSchemes serviceAuth)
  {
    var device = new CustomBindingProvider(15, deviceAuth, $"{deviceScheme}://camera.example.test/advertising-device");
    var services = new Dictionary<string, string> { [PtzService2.WSDL_V20] = $"{serviceScheme}://camera.example.test/ptz" };
    var cache = new OnvifServiceCache(device, "fixture-user", "fixture-password");
    cache.SoapCredentials!.ApproveOrigin(new Uri($"{serviceScheme}://camera.example.test"));

    var service = await cache.GetServiceAsync<StubService>(services);

    Assert.NotNull(service);
    Assert.Equal(serviceScheme, service.Binding.Scheme);
    Assert.Equal(serviceAuth, CustomBindingProvider.SchemeOf(service.Binding));
    Assert.Equal(deviceScheme, device.Current.Scheme);
    Assert.Equal(deviceAuth, device.Scheme);
  }

  private sealed record StubService(CustomBinding Binding) : IOnvifServiceFactory<StubService>
  {
    public static string[] GetSupportedWsdls() => [PtzService2.WSDL_V20];
    public static Task<StubService?> CreateAsync(string url, CustomBinding binding, string username, string password,
      string wsdlKey, Func<SecurityToken>? tokenFactory, IOnvifLogger? logger)
      => Task.FromResult<StubService?>(new(binding));
  }
}
