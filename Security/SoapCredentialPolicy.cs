namespace OnvifLib
{
  /// <summary>Destinations allowed to receive one camera's login for SOAP services and event subscriptions.</summary>
  public sealed class SoapCredentialPolicy
  {
    private readonly CredentialOrigins _origins;

    /// <param name="cameraUrl">The HTTP(S) device service address chosen by the caller, before service discovery.</param>
    public SoapCredentialPolicy(string cameraUrl) => _origins = new CredentialOrigins(cameraUrl);

    /// <summary>Allows SOAP authentication at this HTTP(S) scheme, host and port for the lifetime of this policy.
    /// Supply an origin without a path, credentials, query or fragment.</summary>
    public void ApproveOrigin(Uri origin)
    {
      if (!_origins.TryApprove(origin, allowStreams: false))
        throw new ArgumentException("Enter an HTTP or HTTPS origin with only a host and optional port.", nameof(origin));
    }

    /// <summary>Whether a service or subscription at this address may receive the camera's SOAP credentials.</summary>
    public bool AllowsEndpoint(Uri destination) => _origins.AllowsHttp(destination);

    internal bool IsForCamera(Uri camera) => _origins.IsForCamera(camera);
    internal Uri CameraEndpoint => _origins.CameraEndpoint;
  }
}
