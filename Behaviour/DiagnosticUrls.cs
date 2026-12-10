using System.Text;
using System.Text.RegularExpressions;

namespace OnvifLib;

/// <summary>Removes credentials, query strings and fragments from network URLs in diagnostic text.</summary>
public static class DiagnosticUrls
{
  private const string Omitted = "[redacted URL]";
  private static readonly Regex NetworkUrl = new(@"(?:https?|rtsps?):\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
  private static readonly char[] UrlSuffix = ['?', '#'];
  private static readonly char[] EndOfAuthority = ['/', '?', '#'];

  /// <summary>Preserves the host and path of HTTP(S) and RTSP(S) addresses in a log message.
  /// A malformed address and the text after it are omitted when its bounds are uncertain.</summary>
  public static string Redact(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    var match = NetworkUrl.Match(text);
    if (!match.Success) return text;

    var output = new StringBuilder(text.Length);
    int start = 0;
    for (; match.Success; match = match.NextMatch())
    {
      output.Append(text, start, match.Index - start);
      var candidate = match.Value;
      // A closing quote marks punctuation as part of the exception message. Without it,
      // trailing punctuation can itself be part of a signed query and must be dropped.
      int end = candidate.Length;
      if (match.Index > 0 && text[match.Index - 1] is ('\'' or '"'))
      {
        int closing = end - 1;
        while (closing >= 0 && candidate[closing] is '.' or ',' or ';' or ':' or ')') closing--;
        if (closing >= 0 && candidate[closing] == text[match.Index - 1]) end = closing;
      }
      var safe = CleanAddress(candidate[..end], allowRelative: false);
      // With a malformed address the next word can be part of a credential split by whitespace.
      if (safe is null) return output.Append(Omitted).ToString();
      output.Append(safe).Append(candidate, end, candidate.Length - end);
      start = match.Index + match.Length;
    }
    return output.Append(text, start, text.Length - start).ToString();
  }

  // XML URI fields can contain relative references. XAddrs is an XML Schema list of anyURI.
  internal static string RedactUriValue(string value, bool allowList = false)
  {
    if (string.IsNullOrWhiteSpace(value)) return value;
    if (!allowList) return CleanAddress(value.Trim(), allowRelative: true) ?? Omitted;
    var addresses = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    for (int i = 0; i < addresses.Length; i++)
    {
      var safe = CleanAddress(addresses[i], allowRelative: true);
      if (safe is null) return Omitted;
      addresses[i] = safe;
    }
    return string.Join(" ", addresses);
  }

  private static string? CleanAddress(string value, bool allowRelative)
  {
    if (value.Length == 0 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '\\' or '<' or '>' or '"')) return null;
    int suffix = value.IndexOfAny(UrlSuffix);
    int end = suffix < 0 ? value.Length : suffix;
    int colon = value.IndexOf(':');
    bool hasScheme = colon > 0 && Uri.CheckSchemeName(value[..colon]);
    int authority = hasScheme ? colon + 1 : 0;
    if (!value.AsSpan(authority).StartsWith("//", StringComparison.Ordinal))
    {
      if (!allowRelative) return null;
      if (hasScheme && !value.StartsWith("urn:", StringComparison.OrdinalIgnoreCase)) return null;
      // Names such as "user:password@host" are ambiguous without a scheme and authority.
      if (value.AsSpan(0, end).Contains('@')) return null;
      return value[..end];
    }

    string absolute = hasScheme ? value : "http:" + value;
    if (!Uri.TryCreate(absolute, UriKind.Absolute, out var uri) ||
        uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)) return null;
    authority += 2;
    int authorityEnd = value.IndexOfAny(EndOfAuthority, authority);
    if (authorityEnd < 0) authorityEnd = value.Length;
    var hostAndLogin = value.AsSpan(authority, authorityEnd - authority);
    int at = hostAndLogin.IndexOf('@');
    if (at != hostAndLogin.LastIndexOf('@') || value.AsSpan(authorityEnd, end - authorityEnd).Contains("://", StringComparison.Ordinal)) return null;
    return at < 0 ? value[..end] : string.Concat(value.AsSpan(0, authority), value.AsSpan(authority + at + 1, end - authority - at - 1));
  }

  /// <summary>Redacts network URLs before forwarding diagnostic text to the supplied logger.</summary>
  [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(logger))]
  public static IOnvifLogger? ForText(IOnvifLogger? logger) =>
    logger is null or TextLogger ? logger : new TextLogger(logger);

  // The inspector sanitizes XML before serialization. Keep namespace declarations intact.
  internal static IOnvifLogger? ForSoap(IOnvifLogger? logger) => logger is TextLogger text ? text.Sink : logger;

  private sealed class TextLogger(IOnvifLogger sink) : IOnvifLogger
  {
    internal IOnvifLogger Sink { get; } = sink;
    public void Debug(string message) => Sink.Debug(Redact(message));
    public void Info(string message) => Sink.Info(Redact(message));
    public void Warning(string message) => Sink.Warning(Redact(message));
    public void Error(string message) => Sink.Error(Redact(message));
  }
}
