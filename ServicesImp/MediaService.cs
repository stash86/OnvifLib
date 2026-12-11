using System.Collections.Concurrent;
using System.Net;
using System.ServiceModel.Channels;

namespace OnvifLib
{
  /// <param name="VideoSourceToken">
  /// The physical video source — the token Imaging is addressed by.
  /// </param>
  /// <param name="VideoSourceConfigToken">
  /// The video source <em>configuration</em> on the profile — the token OSDs are attached to.
  /// The two are easy to confuse and differ on most cameras.
  /// </param>
  /// <param name="Token">The profile token every media and PTZ call is addressed by.</param>
  /// <param name="Name">Display name.</param>
  /// <param name="Width">Encoder width.</param>
  /// <param name="Height">Encoder height.</param>
  /// <param name="Encoding">Encoder name, e.g. H264.</param>
  public record OnvifProfileInfo(
    string Token,
    string Name,
    int Width,
    int Height,
    string Encoding,
    string VideoSourceToken = "",
    string VideoSourceConfigToken = ""
  );

  public record OnvifVideoEncoderConfig(
    string Token,
    string Name,
    string Encoding,
    int Width,
    int Height,
    int FrameRateLimit,
    int BitrateLimit,
    int GovLength,
    string H264Profile,
    float Quality);

  public record OnvifResolutionOption(int Width, int Height);

  public record OnvifVideoEncoderOptions(
    string Encoding,
    List<OnvifResolutionOption> Resolutions,
    int MinFrameRate,
    int MaxFrameRate,
    int MinBitrate,
    int MaxBitrate,
    int MinGovLength,
    int MaxGovLength,
    List<string> H264Profiles);

  public record OnvifAudioEncoderConfig(
    string Token,
    string Name,
    string Encoding,
    int    Bitrate,
    int    SampleRate);

  public record OnvifAudioEncoderOption(
    string    Encoding,
    List<int> Bitrates,
    List<int> SampleRates);

  public record OnvifDeviceInfo(
    string Manufacturer,
    string Model,
    string FirmwareVersion,
    string SerialNumber,
    string HardwareId);

  public record OnvifCapabilities(bool HasPtz, bool HasImaging, bool HasEvents, bool HasDigitalInputs, bool HasEdgeRecording, bool HasAnalyticsService);

  /// <summary>
  /// A camera's MetadataConfiguration. <c>Analytics</c> is the flag that decides whether the
  /// metadata track carries Scene Description (object boxes) at all; the rest is reported so the
  /// admin UI can show what else the configuration is set to stream.
  /// </summary>
  public record OnvifMetadataConfig(
    string Token,
    string Name,
    bool Analytics,
    bool PtzStatus,
    bool Events,
    bool GeoLocation,
    bool ShapePolygon,
    string? SessionTimeout,
    string? CompressionType,
    // Profiles this configuration is attached to. A configuration with Analytics=true that is
    // attached to nothing changes no stream: the metadata track only appears in an RTSP session
    // pulled from a profile that carries the configuration.
    IReadOnlyList<string> AttachedProfileTokens);

  /// <summary>
  /// What a camera says it will accept for a MetadataConfiguration. Note there is no "supports
  /// analytics" option in the ONVIF schema — whether Scene Description is available is answered by
  /// the presence of the analytics service, not by these options.
  /// </summary>
  public record OnvifMetadataConfigOptions(
    bool SupportsPtzStatus,
    IReadOnlyList<string> CompressionTypes);

  /// <summary>
  /// Requested changes to a MetadataConfiguration. Null means "leave as is": some cameras treat an
  /// absent optional field in a Set request as "reset to default", so unchanged values are read
  /// back and re-sent rather than omitted (same hazard as SetImagingSettingsAsync).
  /// </summary>
  public record OnvifMetadataConfigUpdate(
    string Token,
    bool? Analytics = null,
    bool? PtzStatus = null,
    string? SessionTimeout = null,
    string? CompressionType = null);

  /// <summary>A VideoAnalyticsConfiguration — the engine whose modules/rules produce the objects.</summary>
  public record OnvifAnalyticsConfig(string Token, string Name, IReadOnlyList<string> AttachedProfileTokens);

  public class ImageResult
  {
    public byte[] Data { get; set; } = [];
    /// <summary>
    /// Extension hint from the server's MIME type, with or without a leading dot.
    /// Verify the image data before choosing a filename.
    /// </summary>
    public string? Extension { get; set; }
    public string? MimeType { get; set; }
  }
  public class MediaService : OnvifServiceBase, IOnvifServiceFactory<MediaService>
  {
    public const string WSDL_V10 = "http://www.onvif.org/ver10/media/wsdl";
    public const string WSDL_V20 = "http://www.onvif.org/ver20/media/wsdl";

    // Shared between Media v1/v2 — stream URIs don't change for the lifetime of a profile.
    private readonly Dictionary<string, string> _streamUriCache = new();

    public virtual List<OnvifProfileInfo> GetProfiles()
    {
      return [];
    }

    public async Task<string> GetStreamUri(string profile_token)
    {
      if (_streamUriCache.TryGetValue(profile_token, out var cached))
        return cached;

      var uri = await ResolveStreamUriAsync(profile_token);
      if (!string.IsNullOrEmpty(uri))
        _streamUriCache[profile_token] = uri;
      return uri;
    }

    protected virtual async Task<string> ResolveStreamUriAsync(string profile_token)
    {
      await Task.CompletedTask;
      return string.Empty;
    }

    public virtual Task<List<OnvifVideoEncoderConfig>> GetVideoEncoderConfigsAsync()
      => Task.FromResult<List<OnvifVideoEncoderConfig>>([]);
    public virtual Task<List<OnvifVideoEncoderOptions>> GetVideoEncoderConfigOptionsAsync(string configToken)
      => Task.FromResult<List<OnvifVideoEncoderOptions>>([]);
    public virtual Task SetVideoEncoderConfigAsync(OnvifVideoEncoderConfig config)
      => Task.CompletedTask;
    public virtual Task<List<OnvifAudioEncoderConfig>> GetAudioEncoderConfigsAsync()
      => Task.FromResult<List<OnvifAudioEncoderConfig>>([]);
    public virtual Task<List<OnvifAudioEncoderOption>> GetAudioEncoderConfigOptionsAsync(string configToken)
      => Task.FromResult<List<OnvifAudioEncoderOption>>([]);
    public virtual Task SetAudioEncoderConfigAsync(OnvifAudioEncoderConfig config)
      => Task.CompletedTask;

    // ---- Metadata / analytics configurations -------------------------------------------------
    // Enabling the camera's own Scene Description takes two steps that both live here: a
    // MetadataConfiguration with Analytics=true has to exist, and it has to be attached to the
    // media profile the stream is pulled from — only then does the RTSP session carry a metadata
    // track. The VideoAnalyticsConfiguration is what actually runs the detector behind it, and it
    // has to be attached to the same profile.

    /// <summary>
    /// Re-reads the camera's profiles. The attachment lists reported below are derived from them,
    /// and the profile snapshot is otherwise taken once at connect and kept for the lifetime of the
    /// cached Camera — so without this, attaching a configuration would keep reading back as
    /// "not attached" for as long as the connection stayed cached.
    /// </summary>
    public virtual Task RefreshProfilesAsync() => Task.CompletedTask;

    public virtual Task<List<OnvifMetadataConfig>> GetMetadataConfigsAsync()
      => Task.FromResult<List<OnvifMetadataConfig>>([]);
    public virtual Task<OnvifMetadataConfigOptions?> GetMetadataConfigOptionsAsync(string configToken)
      => Task.FromResult<OnvifMetadataConfigOptions?>(null);
    public virtual Task SetMetadataConfigAsync(OnvifMetadataConfigUpdate update)
      => Task.CompletedTask;
    public virtual Task<List<OnvifAnalyticsConfig>> GetAnalyticsConfigsAsync()
      => Task.FromResult<List<OnvifAnalyticsConfig>>([]);
    public virtual Task AttachMetadataConfigAsync(string profileToken, string configToken)
      => Task.CompletedTask;
    public virtual Task DetachMetadataConfigAsync(string profileToken, string configToken)
      => Task.CompletedTask;
    public virtual Task AttachAnalyticsConfigAsync(string profileToken, string configToken)
      => Task.CompletedTask;
    public virtual Task DetachAnalyticsConfigAsync(string profileToken, string configToken)
      => Task.CompletedTask;

    // ---- Video sources and OSD ----------------------------------------------------------------
    // OSDs hang off a video source *configuration* (OnvifProfileInfo.VideoSourceConfigToken), not
    // off the profile and not off the physical source.

    public virtual Task<List<OnvifVideoSourceConfig>> GetVideoSourceConfigurationsAsync()
      => Task.FromResult<List<OnvifVideoSourceConfig>>([]);
    public virtual Task<List<OnvifVideoSource>> GetVideoSourcesAsync()
      => Task.FromResult<List<OnvifVideoSource>>([]);

    /// <param name="videoSourceConfigToken">Null lists the OSDs of every configuration.</param>
    public virtual Task<List<OnvifOsd>> GetOsdsAsync(string? videoSourceConfigToken = null)
      => Task.FromResult<List<OnvifOsd>>([]);
    public virtual Task<OnvifOsdOptions?> GetOsdOptionsAsync(string videoSourceConfigToken)
      => Task.FromResult<OnvifOsdOptions?>(null);

    /// <summary>Creates an OSD and returns the token the camera gave it. <c>osd.Token</c> is ignored.</summary>
    public virtual Task<string> CreateOsdAsync(OnvifOsd osd)
      => Task.FromResult(string.Empty);

    /// <summary>Updates an existing OSD; null members of <paramref name="osd"/> are left as the camera has them.</summary>
    public virtual Task SetOsdAsync(OnvifOsd osd)
      => Task.CompletedTask;
    public virtual Task DeleteOsdAsync(string osdToken)
      => Task.CompletedTask;

    protected static T FindConfigOrThrow<T>(IEnumerable<T> configs, string token, Func<T, string?> tokenSelector, string configTypeName)
      => configs.FirstOrDefault(c => tokenSelector(c) == token)
        ?? throw new InvalidOperationException($"{configTypeName} '{token}' not found on camera");

    public static string? GetExtensionFromMime(string? mime)
    {
      if (string.IsNullOrWhiteSpace(mime))
        return null;

      var parts = mime.Split('/');
      if (parts.Length != 2)
        return null;

      return "." + parts[1]; // e.g. "image/jpeg" → ".jpeg"
    }

    protected MediaService(
      string url,
      CustomBinding binding,
      string username,
      string password,
      string profile,
      Func<SecurityToken>? tokenFactory = null,
      IOnvifLogger? logger = null) : base(url, binding, username, password, profile, tokenFactory, logger)
    {
      CredentialPolicy = new MediaCredentialPolicy(url);
    }

    /// <summary>Controls which snapshot destinations may authenticate with this camera's credentials.</summary>
    public MediaCredentialPolicy CredentialPolicy { get; internal set; }

    public static string[] GetSupportedWsdls()
    {
      return new[] { WSDL_V20, WSDL_V10 };
    }

    public static async Task<MediaService?> CreateAsync(
      string url,
      CustomBinding binding,
      string username,
      string password,
      string profile,
      Func<SecurityToken>? tokenFactory = null,
      IOnvifLogger? logger = null)
    {
      if (profile == WSDL_V10)
      {
        var instance1 = new MediaService1(url, binding, username, password, profile, tokenFactory, logger);
        await instance1.InitializeAsync();
        return instance1;
      }

      var instance = new MediaService2(url, binding, username, password, profile, tokenFactory, logger);
      await instance.InitializeAsync();
      return instance;
    }

    // Authenticated sessions may have cookies as well as a password. Keep their connection
    // pools and cookie jars specific to both the login and the exact HTTP origin.
    private static readonly ConcurrentDictionary<(string Scheme, string Host, int Port, string User, string Password), HttpClient> _imageClients = new();
    private static readonly HttpClient _anonymousImageClient = new(CreateImageHandler(null));
    internal const int MaxSnapshotBytes = 16 * 1024 * 1024;

    internal static SocketsHttpHandler CreateImageHandler(NetworkCredential? credentials) => new()
    {
      AllowAutoRedirect = false,
      UseCookies = credentials is not null,
      PreAuthenticate = credentials is not null,
      Credentials = credentials,
      PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    /// <summary>Fetches an explicitly selected HTTP(S) URL. Only its original origin may use the supplied credentials.</summary>
    /// <exception cref="HttpRequestException">The HTTP request failed or the snapshot exceeds 16 MiB.</exception>
    public static Task<ImageResult> DownloadImageAsync(string url, string username, string password, IOnvifLogger? logger = null)
      => FetchImageAsync(url, username, password, null, logger);

    /// <summary>Fetches a camera-supplied snapshot. Origins outside the caller's policy are contacted anonymously.</summary>
    /// <exception cref="HttpRequestException">The HTTP request failed or the snapshot exceeds 16 MiB.</exception>
    public static Task<ImageResult> DownloadImageAsync(
      string url, string username, string password, MediaCredentialPolicy credentialPolicy, IOnvifLogger? logger)
      => FetchImageAsync(url, username, password, credentialPolicy ?? throw new ArgumentNullException(nameof(credentialPolicy)), logger);

    private static async Task<ImageResult> FetchImageAsync(
      string url, string username, string password, MediaCredentialPolicy? policy, IOnvifLogger? logger)
    {
      if (!Uri.TryCreate(url, UriKind.Absolute, out var destination) || destination.Scheme is not ("http" or "https"))
        throw new HttpRequestException("The snapshot URL must be an absolute HTTP or HTTPS address.");
      policy ??= new MediaCredentialPolicy(destination.OriginalString);

      HttpClient AuthenticatedClient(Uri uri) => _imageClients.GetOrAdd(
        (uri.Scheme, uri.IdnHost, uri.Port, username, password),
        static key => new HttpClient(CreateImageHandler(new NetworkCredential(key.User, key.Password))));
      return await ReadSnapshotAsync(destination, policy, AuthenticatedClient, _anonymousImageClient, logger);
    }

    internal static async Task<ImageResult> ReadSnapshotAsync(Uri destination, MediaCredentialPolicy policy,
      Func<Uri, HttpClient> authenticatedClient, HttpClient anonymousClient, IOnvifLogger? logger,
      int maxBytes = MaxSnapshotBytes)
    {
      ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
      // Cover redirects and body reads with the same overall timeout as a single HttpClient GET.
      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(100));
      for (var redirects = 0; ; redirects++)
      {
        var authorized = policy.AllowsSnapshot(destination);
        if (destination.UserInfo.Length > 0)
        {
          // UriBuilder(Uri) can discard an IPv6 scope ID. Keep the authorized interface.
          destination = new UriBuilder(destination) { Host = destination.IdnHost, UserName = "", Password = "" }.Uri;
        }
        var client = authorized ? authenticatedClient(destination) : anonymousClient;
        using var response = await client.GetAsync(destination, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.MultipleChoices or HttpStatusCode.MovedPermanently or HttpStatusCode.Found
            or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
            && response.Headers.Location is { } location)
        {
          if (redirects >= 50)
            throw new HttpRequestException("The snapshot download exceeded the redirect limit.");
          if (!Uri.TryCreate(destination, location, out var next) || next.Scheme is not ("http" or "https"))
            throw new HttpRequestException("The snapshot redirected to an invalid or unsupported address.");
          if (destination.Scheme == "https" && next.Scheme == "http")
            throw new HttpRequestException("The snapshot redirected from HTTPS to HTTP.");
          destination = next;
          continue;
        }

        if (!response.IsSuccessStatusCode)
        {
          // A camera may place a token in the URL, reason phrase or response body.
          var origin = destination.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
          var message = $"ONVIF snapshot download from {origin} failed with HTTP {(int)response.StatusCode}.";
          logger?.Error(message);
          throw new HttpRequestException(message, null, response.StatusCode);
        }
        HttpRequestException SizeLimitExceeded()
        {
          var origin = destination.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
          var message = $"ONVIF snapshot download from {origin} exceeded the {maxBytes}-byte limit (HTTP {(int)response.StatusCode}).";
          logger?.Error(message);
          return new HttpRequestException(message, null, response.StatusCode);
        }

        if (response.Content.Headers.ContentLength > maxBytes)
          throw SizeLimitExceeded();

        var mime = response.Content.Headers.ContentType?.MediaType;
        var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        byte[] buffer = new byte[16 * 1024];
        using var data = new MemoryStream(Math.Min(buffer.Length, maxBytes));
        while (true)
        {
          // Length can be absent or understated. One extra byte distinguishes an
          // exactly-full snapshot from an oversized one without retaining the excess.
          long remaining = maxBytes - data.Length;
          int requested = (int)Math.Min(buffer.Length, remaining + 1);
          int read = await input.ReadAsync(buffer.AsMemory(0, requested), timeout.Token).ConfigureAwait(false);
          if (read == 0) break;
          if (read > remaining) throw SizeLimitExceeded();
          data.Write(buffer, 0, read);
        }
        return new ImageResult { Data = data.ToArray(), Extension = GetExtensionFromMime(mime), MimeType = mime };
      }
    }
    public async Task<ImageResult?> GetImage()
    {
      try
      {
        var snapshotUri = await GetSnapshotUriAsync();
        if (string.IsNullOrEmpty(snapshotUri))
          return null;

        return await DownloadImageAsync(snapshotUri, _username, _password, CredentialPolicy, null);
      }
      catch (Exception ex)
      {
        _logger?.Error($"ONVIF GetImage failed: {OnvifErrors.Describe(ex)}");
        return null;
      }
    }

    protected virtual async Task<string?> GetSnapshotUriAsync()
    {
      await Task.CompletedTask;
      return null;
    }
  }
}
