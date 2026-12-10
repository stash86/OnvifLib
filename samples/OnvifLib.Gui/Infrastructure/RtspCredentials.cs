namespace OnvifLib.Gui.Infrastructure;

/// <summary>
/// Splices credentials into an RTSP URI, because the library never does: both
/// <c>MediaService.GetStreamUri</c> and <c>ReplayService.GetReplayUriAsync</c> return the URI
/// exactly as the camera reported it, which is almost always without a user info component.
/// </summary>
public static class RtspCredentials
{
  /// <summary>Uses credentials supplied by a caller for its explicitly chosen RTSP(S) destination.</summary>
  public static string Inject(string uri, string user, string password) =>
    string.IsNullOrWhiteSpace(uri) || string.IsNullOrEmpty(user) ? uri : Inject(uri, user, password, null);

  internal static string ForCamera(string uri, Camera? camera) =>
    Inject(uri, camera?.User ?? "", camera?.Password ?? "", camera?.MediaCredentials);

  internal static string Inject(string uri, string user, string password, MediaCredentialPolicy? policy)
  {
    const string invalid = "A stream requires an absolute RTSP or RTSPS URL with a valid host and port.";
    if (string.IsNullOrWhiteSpace(uri) || uri.Contains('\\') || uri.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
        || !Uri.TryCreate(uri, UriKind.Absolute, out var destination) || destination.Scheme is not ("rtsp" or "rtsps")
        || !uri.StartsWith(destination.Scheme + "://", StringComparison.OrdinalIgnoreCase)
        || destination.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
        || destination.Port == 0)
      throw new UriFormatException(invalid);

    int authorityStart = destination.Scheme.Length + 3;
    int resourceStart = uri.IndexOfAny(['/', '?', '#'], authorityStart);
    var authority = uri[authorityStart..(resourceStart < 0 ? uri.Length : resourceStart)];
    int at = authority.LastIndexOf('@');
    // System.Uri can turn an empty or zero RTSP port into an omitted port.
    bool hasPort = authority.LastIndexOf(':') > Math.Max(at, authority.LastIndexOf(']'));
    if (authority.IndexOf('@') != at || (hasPort && destination.Port < 0))
      throw new UriFormatException(invalid);

    // Give the player the exact authority that was checked. In particular, keep the IPv6
    // scope from IdnHost, which UriBuilder and AbsoluteUri can discard.
    var host = destination.IdnHost;
    if (destination.HostNameType == UriHostNameType.IPv6)
    {
      int zone = host.IndexOf('%');
      if (zone >= 0 && host[(zone + 1)..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_' or '~' or '%')))
        throw new UriFormatException(invalid);
      host = $"[{host}]";
    }

    var userInfo = destination.UserInfo;
    if (userInfo.Length == 0 && !string.IsNullOrEmpty(user) && (policy is null || policy.AllowsStream(destination)))
    {
      userInfo = Uri.EscapeDataString(user);
      if (!string.IsNullOrEmpty(password)) userInfo += ":" + Uri.EscapeDataString(password);
    }

    var login = userInfo.Length == 0 ? "" : userInfo + "@";
    var port = destination.Port < 0 ? "" : ":" + destination.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    // Keep the resource as issued. Normalizing path segments or escapes can invalidate a signed URL.
    var resource = resourceStart < 0 ? "/" : uri[resourceStart..];
    for (int escape = resource.IndexOf('%'); escape >= 0; escape = resource.IndexOf('%', escape + 3))
      if (!Uri.IsHexEncoding(resource, escape)) throw new UriFormatException(invalid);
    if (resource[0] != '/') resource = "/" + resource;
    return $"{destination.Scheme}://{login}{host}{port}{resource}";
  }

  /// <summary>The same URI with the password blanked, for anything shown on screen or logged.</summary>
  public static string Mask(string uri)
  {
    if (string.IsNullOrWhiteSpace(uri)) return uri;

    var separator = uri.IndexOf("://", StringComparison.Ordinal);
    if (separator < 0) return uri;

    var start = separator + 3;
    var at = uri.IndexOf('@', start);
    if (at < 0) return uri;

    var colon = uri.IndexOf(':', start);
    if (colon < 0 || colon > at) return uri;

    return string.Concat(uri.AsSpan(0, colon + 1), "•••", uri.AsSpan(at));
  }
}
