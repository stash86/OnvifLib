using System.Collections.Concurrent;

namespace OnvifLib
{
  /// <summary>Destinations allowed to receive one camera's login for snapshots and streams.</summary>
  public sealed class MediaCredentialPolicy
  {
    private readonly CredentialOrigins _origins;

    /// <param name="cameraUrl">The HTTP(S) device service address chosen by the caller, before service discovery.</param>
    public MediaCredentialPolicy(string cameraUrl) => _origins = new CredentialOrigins(cameraUrl);

    /// <summary>Allows credentials at this exact scheme, host and port for the lifetime of this policy.
    /// Supply an HTTP(S) or RTSP(S) origin without a path, credentials, query or fragment.</summary>
    public void ApproveOrigin(Uri origin)
    {
      if (!_origins.TryApprove(origin, allowStreams: true))
        throw new ArgumentException("Enter an HTTP, HTTPS, RTSP or RTSPS origin with only a host and optional port.", nameof(origin));
    }

    /// <summary>Whether the snapshot request may authenticate. Check again for each redirect.</summary>
    public bool AllowsSnapshot(Uri destination) => _origins.AllowsHttp(destination);

    /// <summary>Allows the camera's usual RTSP(S) port or its configured service port.
    /// A different origin, or plain RTSP for an HTTPS camera, needs explicit approval.</summary>
    public bool AllowsStream(Uri destination) => _origins.AllowsStream(destination);

    internal bool IsForCamera(Uri camera) => _origins.IsForCamera(camera);
    internal Uri CameraEndpoint => _origins.CameraEndpoint;
    internal static bool SameOrigin(Uri first, Uri second) => CredentialOrigins.SameOrigin(first, second);
  }

  // Each credential policy owns a separate set. Only the rules for identifying origins are shared.
  internal sealed class CredentialOrigins
  {
    private readonly (string Scheme, string Host, int Port) _camera;
    private readonly ConcurrentDictionary<(string Scheme, string Host, int Port), byte> _approved = new();
    internal Uri CameraEndpoint { get; }

    internal CredentialOrigins(string cameraUrl)
    {
      if (!Uri.TryCreate(cameraUrl, UriKind.Absolute, out var camera) || !IsHttp(camera) || !IsNetworkAddress(camera))
        throw new ArgumentException("A camera HTTP or HTTPS service URL with a host is required.", nameof(cameraUrl));
      CameraEndpoint = camera;
      _camera = Origin(camera);
    }

    internal bool TryApprove(Uri origin, bool allowStreams)
    {
      if (!IsNetworkAddress(origin) || !(IsHttp(origin) || allowStreams && IsRtsp(origin)) || !IsBareOrigin(origin))
        return false;
      _approved.TryAdd(Origin(origin), 0);
      return true;
    }

    internal bool AllowsHttp(Uri destination)
    {
      if (!IsNetworkAddress(destination) || !IsHttp(destination)) return false;
      var origin = Origin(destination);
      return origin == _camera || _approved.ContainsKey(origin);
    }

    internal bool AllowsStream(Uri destination)
    {
      if (!IsNetworkAddress(destination) || !IsRtsp(destination)) return false;
      var origin = Origin(destination);
      return _approved.ContainsKey(origin)
        || (origin.Host == _camera.Host && (_camera.Scheme != "https" || origin.Scheme == "rtsps")
            && (origin.Port == StreamPort(origin.Scheme) || origin.Port == _camera.Port));
    }

    internal bool IsForCamera(Uri camera) => IsNetworkAddress(camera) && IsHttp(camera) && Origin(camera) == _camera;

    internal static bool SameOrigin(Uri first, Uri second) => Origin(first) == Origin(second);

    private static bool IsHttp(Uri uri) => uri.Scheme is "http" or "https";
    private static bool IsRtsp(Uri uri) => uri.Scheme is "rtsp" or "rtsps";
    private static int StreamPort(string scheme) => scheme == "rtsps" ? 322 : 554;

    private static bool IsBareOrigin(Uri uri)
    {
      // Check the spelling the operator entered. Uri can normalize a path such as /private/..
      // to / or discard an empty userinfo field before we examine its parsed properties.
      string text = uri.OriginalString;
      if (!text.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase) || text.Any(char.IsWhiteSpace)) return false;
      int end = text.IndexOfAny(new[] { '/', '@', '?', '#' }, uri.Scheme.Length + 3);
      return end < 0 || (end == text.Length - 1 && text[end] == '/');
    }

    private static bool IsNetworkAddress(Uri? uri)
    {
      if (uri is not { IsAbsoluteUri: true } || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
          || uri.Port == 0 || uri.OriginalString.Contains('\\') || uri.OriginalString.Any(char.IsControl)) return false;
      string text = uri.OriginalString;
      if (!text.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase)) return false;
      int start = uri.Scheme.Length + 3;
      int end = text.IndexOfAny(new[] { '/', '?', '#' }, start);
      string authority = text.Substring(start, (end < 0 ? text.Length : end) - start);
      // Some URI parsers turn an explicit empty or zero RTSP port into the default.
      int colon = authority.LastIndexOf(':');
      return colon <= Math.Max(authority.LastIndexOf(']'), authority.LastIndexOf('@'))
        || (colon + 1 < authority.Length && uri.Port > 0);
    }

    // System.Uri has no registered default port for RTSP(S). Explicit and omitted defaults
    // must name the same origin without changing which network interface a scoped IPv6 URI uses.
    private static (string Scheme, string Host, int Port) Origin(Uri uri) =>
      (uri.Scheme, uri.HostNameType == UriHostNameType.IPv6 ? uri.IdnHost : uri.IdnHost.ToLowerInvariant(),
       uri.Port < 0 ? StreamPort(uri.Scheme) : uri.Port);
  }
}
