using System.Net;
using System.ServiceModel.Channels;
using System.Text;

namespace OnvifLib
{
  /// <summary>
  /// Holds the active CustomBinding and can switch its HTTP transport authentication
  /// scheme (Anonymous/Digest/Basic) when a camera rejects a request with a 401.
  /// An HTTPS endpoint uses TLS. On HTTP, a cached scheme or challenge can select
  /// Basic only when the caller has approved it for that origin.
  /// </summary>
  public class CustomBindingProvider
  {
    private SoapBinding _binding;
    private readonly string? _cacheKey;

    // Service factories receive only a CustomBinding. Carry the approved origin with
    // library-created bindings so advertised service and pull-point URLs can recheck it.
    private sealed class SoapBinding : CustomBinding
    {
      public Uri? Endpoint { get; }
      public Uri? PlaintextBasicOrigin { get; set; }
      public HttpTransportBindingElement Transport => Elements.Find<HttpTransportBindingElement>();
      public bool CanNegotiateBasic => Endpoint?.Scheme == "https" ||
        (Endpoint?.Scheme == "http" && PlaintextBasicOrigin != null && MediaCredentialPolicy.SameOrigin(Endpoint, PlaintextBasicOrigin));

      public SoapBinding(double timeout, Uri? endpoint)
      {
        Endpoint = endpoint;
        var transport = CreateTransport(endpoint);
        transport.MaxReceivedMessageSize = 4 * 1024 * 1024;
        Elements.Add(new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8));
        Elements.Add(transport);
        OpenTimeout = CloseTimeout = SendTimeout = ReceiveTimeout = TimeSpan.FromSeconds(timeout);
      }

      public SoapBinding(CustomBinding source, Uri? endpoint) : base(source)
      {
        Endpoint = endpoint;
        var previous = source as SoapBinding;
        PlaintextBasicOrigin = previous?.PlaintextBasicOrigin;
        var transport = Transport;
        // An explicitly selected, unbound HTTP Basic binding applies to the first
        // service the caller supplies. Pull points subsequently inherit that origin.
        if (previous?.Endpoint == null && endpoint?.Scheme == "http" &&
            transport.Scheme == "http" && transport.AuthenticationScheme == AuthenticationSchemes.Basic)
          PlaintextBasicOrigin = endpoint;
        if (endpoint != null && endpoint.Scheme != transport.Scheme)
          Elements[Elements.IndexOf(transport)] = ChangeTransport(transport, endpoint);
      }

      private static HttpTransportBindingElement CreateTransport(Uri? endpoint) =>
        endpoint?.Scheme == "https" ? new HttpsTransportBindingElement() : new HttpTransportBindingElement();

      // WCF clones elements of the same type. Moving between HTTP and HTTPS needs a
      // different element type while retaining the caller's limits and proxy settings.
      private static HttpTransportBindingElement ChangeTransport(HttpTransportBindingElement source, Uri endpoint)
      {
        var target = CreateTransport(endpoint);
        target.AuthenticationScheme = source.AuthenticationScheme;
        target.MaxReceivedMessageSize = source.MaxReceivedMessageSize;
        target.MaxBufferPoolSize = source.MaxBufferPoolSize;
        target.MaxBufferSize = source.MaxBufferSize;
        target.TransferMode = source.TransferMode;
        target.ManualAddressing = source.ManualAddressing;
        target.AllowCookies = source.AllowCookies;
        target.DecompressionEnabled = source.DecompressionEnabled;
        target.KeepAliveEnabled = source.KeepAliveEnabled;
        target.UseDefaultWebProxy = source.UseDefaultWebProxy;
        target.BypassProxyOnLocal = source.BypassProxyOnLocal;
        target.ProxyAddress = source.ProxyAddress;
        target.Proxy = source.Proxy;
        target.ProxyAuthenticationScheme = source.ProxyAuthenticationScheme;
        if (source.ExtendedProtectionPolicy is { } protection)
          target.ExtendedProtectionPolicy = protection;
        target.WebSocketSettings = source.WebSocketSettings;
        return target;
      }
    }

    public CustomBindingProvider(double timeout, string? cacheKey = null)
      : this(timeout, cacheKey, allowPlaintextBasic: false)
    {
    }

    /// <summary>Uses the endpoint URL as the cache key. Opting in allows an HTTP Basic
    /// challenge at that origin to send the reusable password without encryption.</summary>
    public CustomBindingProvider(double timeout, string? cacheKey, bool allowPlaintextBasic)
      : this(timeout, AuthenticationSchemes.Anonymous, cacheKey)
    {
      if (allowPlaintextBasic && _binding.Endpoint == null)
        throw new ArgumentException("An HTTP or HTTPS endpoint URL is required to scope plaintext Basic authentication.", nameof(cacheKey));
      if (allowPlaintextBasic && _binding.Endpoint?.Scheme == "http")
        _binding.PlaintextBasicOrigin = _binding.Endpoint;
      SelectInitialScheme(AuthenticationSchemes.Anonymous);
    }

    /// <summary>Explicitly selects the initial scheme. Selecting Basic for HTTP permits
    /// the reusable password to be sent without encryption.</summary>
    public CustomBindingProvider(double timeout, AuthenticationSchemes initialScheme, string? cacheKey = null)
    {
      _cacheKey = cacheKey;
      Uri.TryCreate(cacheKey, UriKind.Absolute, out var endpoint);
      _binding = new SoapBinding(timeout, endpoint?.Scheme is "http" or "https" ? endpoint : null);
      if (initialScheme == AuthenticationSchemes.Basic && _binding.Endpoint?.Scheme == "http")
        _binding.PlaintextBasicOrigin = _binding.Endpoint;
      _binding.Transport.AuthenticationScheme = initialScheme;
    }

    private CustomBindingProvider(SoapBinding binding, string url, AuthenticationSchemes fallbackScheme)
    {
      _binding = binding;
      _cacheKey = url;
      SelectInitialScheme(fallbackScheme);
    }

    private void SelectInitialScheme(AuthenticationSchemes fallback)
    {
      bool Allowed(AuthenticationSchemes scheme) => !scheme.HasFlag(AuthenticationSchemes.Basic) || _binding.CanNegotiateBasic;
      var cached = _cacheKey != null ? AuthSchemeCache.TryGet(_cacheKey) : null;
      var scheme = cached.HasValue && Allowed(cached.Value) ? cached.Value : fallback;
      _binding.Transport.AuthenticationScheme = Allowed(scheme) ? scheme : AuthenticationSchemes.Anonymous;
    }

    internal static CustomBinding ForService(CustomBinding binding, string url) =>
      binding is SoapBinding scoped && scoped.Endpoint?.OriginalString != url ? ForEndpoint(binding, url).Current : binding;

    internal static CustomBindingProvider ForEndpoint(CustomBinding binding, string url, AuthenticationSchemes? fallbackScheme = null)
    {
      if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https"))
        throw new ArgumentException("An absolute HTTP or HTTPS SOAP endpoint is required.", nameof(url));

      return new CustomBindingProvider(new SoapBinding(binding, endpoint), url, fallbackScheme ?? SchemeOf(binding));
    }

    public CustomBinding Current => _binding;
    internal Uri? Endpoint => _binding.Endpoint;

    /// <summary>The key this provider persists its scheme under in <see cref="AuthSchemeCache"/>, if any.</summary>
    public string? CacheKey => _cacheKey;

    public AuthenticationSchemes Scheme => _binding.Transport.AuthenticationScheme;

    public static AuthenticationSchemes SchemeOf(CustomBinding binding) =>
      binding.Elements.OfType<HttpTransportBindingElement>().First().AuthenticationScheme;

    public bool IsDigest => Scheme == AuthenticationSchemes.Digest;

    /// <summary>Switches to Digest transport; no-op if already Digest.</summary>
    public bool SwitchToDigest() => SwitchTo(AuthenticationSchemes.Digest);

    /// <summary>Explicitly selects Basic, including on plaintext HTTP. No-op if already Basic.</summary>
    public bool SwitchToBasic() => SwitchTo(AuthenticationSchemes.Basic);

    public bool SwitchTo(AuthenticationSchemes scheme)
    {
      if (Scheme == scheme) return false;
      var next = new SoapBinding(_binding, _binding.Endpoint);
      if (scheme == AuthenticationSchemes.Basic && next.Endpoint?.Scheme == "http")
        next.PlaintextBasicOrigin = next.Endpoint;
      next.Transport.AuthenticationScheme = scheme;
      _binding = next;
      if (_cacheKey != null)
        AuthSchemeCache.Set(_cacheKey, scheme);
      return true;
    }

    /// <summary>
    /// Inspects the exception chain for an HTTP 401 challenge that names "Basic" or
    /// "Digest" (e.g. "The authentication header received from the server was 'Basic
    /// realm=...'") and switches the binding to that scheme if it differs from the
    /// current one. Returns true if the binding was switched — the caller should
    /// retry the request with <see cref="Current"/>.
    /// </summary>
    public bool TrySwitchToChallenged(Exception ex)
      => TrySwitchToChallenged(ex, out _);

    internal bool TrySwitchToChallenged(Exception ex, out bool plaintextBasicBlocked)
    {
      bool allowBasic = _binding.CanNegotiateBasic;
      var required = ParseChallengedScheme(ex, allowBasic);
      plaintextBasicBlocked = required == AuthenticationSchemes.Basic && !allowBasic;
      return !plaintextBasicBlocked && required.HasValue && SwitchTo(required.Value);
    }

    /// <summary>Persists the currently active scheme as the known-working one for the cache key.</summary>
    public void RememberWorking()
    {
      if (_cacheKey != null)
        AuthSchemeCache.Set(_cacheKey, Scheme);
    }

    private static AuthenticationSchemes? ParseChallengedScheme(Exception? ex, bool allowBasic)
    {
      bool sawBasic = false;
      for (var e = ex; e != null; e = e.InnerException)
      {
        var message = e.Message;
        if (message.Contains("Basic", StringComparison.OrdinalIgnoreCase))
        {
          if (allowBasic) return AuthenticationSchemes.Basic;
          sawBasic = true;
        }
        if (message.Contains("Digest", StringComparison.OrdinalIgnoreCase))
          return AuthenticationSchemes.Digest;
      }
      return sawBasic ? AuthenticationSchemes.Basic : null;
    }
  }
}
