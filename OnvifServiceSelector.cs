using System.ServiceModel.Channels;


namespace OnvifLib
{
  public static class OnvifServiceSelector
  {
    /// <summary>Creates a service from caller-trusted endpoints. For a camera-advertised map,
    /// use the overload that accepts the selected camera's media credential policy.</summary>
    public static Task<T?> TryCreateService<T>(
      Dictionary<string, string> services,
      CustomBinding binding,
      string username,
      string password,
      Func<SecurityToken>? tokenFactory = null,
      IOnvifLogger? logger = null)
      where T : class, IOnvifServiceFactory<T>
      => TryCreateService<T>(services, binding, username, password, tokenFactory, logger, null);

    /// <summary>Checks advertised media and replay service origins before opening a credentialed client.</summary>
    public static async Task<T?> TryCreateService<T>(
      Dictionary<string, string> services, CustomBinding binding, string username, string password,
      Func<SecurityToken>? tokenFactory, IOnvifLogger? logger, MediaCredentialPolicy? mediaCredentials)
      where T : class, IOnvifServiceFactory<T>
    {
      logger = DiagnosticUrls.ForText(logger);
      foreach (var wsdl in T.GetSupportedWsdls())
      {
        if (services.TryGetValue(wsdl, out var url))
        {
          // Media factories authenticate during initialization, before returning the service.
          if (mediaCredentials != null && wsdl is (MediaService.WSDL_V10 or MediaService.WSDL_V20 or ReplayService.WSDL_V10)
              && (username.Length != 0 || password.Length != 0)
              && (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || !mediaCredentials.AllowsSnapshot(endpoint)))
          {
            var origin = endpoint?.Scheme is "http" or "https"
              ? endpoint.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) : "an unsupported address";
            logger?.Warning($"Skipped {typeof(T).Name} at {origin}. Approve the media service origin before sending camera credentials.");
            continue;
          }
          try
          {
            var instance = await T.CreateAsync(url, CustomBindingProvider.ForService(binding, url), username, password, wsdl, tokenFactory, logger);
            if (instance is MediaService media && mediaCredentials != null)
              media.CredentialPolicy = mediaCredentials;
            if (instance != null)
              return instance;
          }
          catch(Exception ex)
          {
            logger?.Error($"ONVIF {typeof(T).Name} creation failed for {url}: {OnvifErrors.Describe(ex)}");
          }
        }
      }

      return null;
    }
  }
}
