using System.ServiceModel.Channels;


namespace OnvifLib
{
  public static class OnvifServiceSelector
  {
    /// <summary>Creates a service from caller-trusted endpoints. For a camera-advertised map,
    /// pass the selected camera's credential policies.</summary>
    public static Task<T?> TryCreateService<T>(
      Dictionary<string, string> services,
      CustomBinding binding,
      string username,
      string password,
      Func<SecurityToken>? tokenFactory = null,
      IOnvifLogger? logger = null)
      where T : class, IOnvifServiceFactory<T>
      => TryCreateService<T>(services, binding, username, password, tokenFactory, logger, null);

    /// <summary>Uses the media policy for media and replay. Other credentialed services must use the selected camera's origin.</summary>
    public static Task<T?> TryCreateService<T>(
      Dictionary<string, string> services, CustomBinding binding, string username, string password,
      Func<SecurityToken>? tokenFactory, IOnvifLogger? logger, MediaCredentialPolicy? mediaCredentials)
      where T : class, IOnvifServiceFactory<T>
      => TryCreateService<T>(services, binding, username, password, tokenFactory, logger, mediaCredentials, null);

    /// <summary>Checks advertised service addresses before opening a credentialed client. If only one policy
    /// is supplied, the other permits only its camera origin. Omitting both treats the map as caller-trusted.</summary>
    public static async Task<T?> TryCreateService<T>(
      Dictionary<string, string> services, CustomBinding binding, string username, string password,
      Func<SecurityToken>? tokenFactory, IOnvifLogger? logger, MediaCredentialPolicy? mediaCredentials,
      SoapCredentialPolicy? soapCredentials)
      where T : class, IOnvifServiceFactory<T>
    {
      logger = DiagnosticUrls.ForText(logger);
      if (mediaCredentials != null)
      {
        soapCredentials ??= new SoapCredentialPolicy(mediaCredentials.CameraEndpoint.OriginalString);
        if (!soapCredentials.IsForCamera(mediaCredentials.CameraEndpoint))
          throw new ArgumentException("The SOAP and media policies must belong to the same camera.", nameof(soapCredentials));
      }
      else if (soapCredentials != null)
        mediaCredentials = new MediaCredentialPolicy(soapCredentials.CameraEndpoint.OriginalString);

      var wsdls = T.GetSupportedWsdls();
      // Some cameras advertise events only at their Media1 address. The event client still uses SOAP approvals.
      bool mediaService = wsdls.All(wsdl => wsdl is MediaService.WSDL_V10 or MediaService.WSDL_V20 or ReplayService.WSDL_V10);
      foreach (var wsdl in wsdls)
      {
        if (services.TryGetValue(wsdl, out var url))
        {
          if (soapCredentials != null && (!string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password))
              && (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint)
                  || !(mediaService ? mediaCredentials!.AllowsSnapshot(endpoint) : soapCredentials.AllowsEndpoint(endpoint))))
          {
            var origin = endpoint?.Scheme is "http" or "https"
              ? endpoint.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) : "an unsupported address";
            var scope = mediaService ? "media" : "SOAP";
            logger?.Warning($"Skipped {typeof(T).Name} at {origin}. Approve the {scope} service origin before sending camera credentials.");
            continue;
          }
          try
          {
            var serviceBinding = CustomBindingProvider.ForService(binding, url);
            // Event initialization follows the subscription address before CreateAsync returns.
            var instance = typeof(T) == typeof(EventService1) && soapCredentials != null
              ? (await EventService1.CreateAsync(url, serviceBinding, username, password, wsdl, tokenFactory, logger, soapCredentials)) as T
              : await T.CreateAsync(url, serviceBinding, username, password, wsdl, tokenFactory, logger);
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
