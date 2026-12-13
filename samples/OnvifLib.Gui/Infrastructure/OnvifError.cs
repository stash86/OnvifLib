using System.Net.Sockets;
using System.ServiceModel;
using System.ServiceModel.Security;

namespace OnvifLib.Gui.Infrastructure;

/// <summary>
/// Turns a WCF/ONVIF exception into one line a person can act on.
/// </summary>
/// <remarks>
/// The GUI supplies task-specific troubleshooting hints. The library handles fault codes
/// and redaction for diagnostic output shared with the probe.
/// </remarks>
public static class OnvifError
{
  public static string Describe(Exception ex)
    => ForLog(ex, containsCredentials: false).Summary;

  internal static (string Summary, string Details) ForLog(Exception ex, bool containsCredentials)
  {
    var (fault, details) = OnvifErrors.DescribeForDiagnostics(ex, containsCredentials);
    return (fault ?? DiagnosticUrls.Redact(DescribeNonFault(ex, containsCredentials)), details);
  }

  private static string DescribeNonFault(Exception ex, bool containsCredentials)
  {
    // WCF wraps aggressively (CommunicationException → WebException → SocketException), so the
    // whole chain is searched for the most specific thing worth reporting.
    for (Exception? e = ex; e is not null; e = e.InnerException)
    {
      switch (e)
      {
        case OperationCanceledException:
          return "cancelled";

        case MessageSecurityException:
          return "authentication failed — check the user name and password";

        // Must come before CommunicationException: cameras report a rejected credential in
        // wildly different ways, and the common one — an HTTP 400 whose body says "Not
        // Authorized" — arrives as a ProtocolException, which would otherwise be described as a
        // generic communication error and read like a network problem.
        case var _ when LooksLikeAuthFailure(e.Message):
          return "not authorized — check the user name and password";

        case EndpointNotFoundException:
          return "endpoint not found — this service is not served at that address";

        case TimeoutException:
          return "timed out — raise the timeout in the connection bar if the camera is slow";

        case SocketException socket:
          return $"network error: {socket.SocketErrorCode}";

        case HttpRequestException { StatusCode: { } status }:
          return $"HTTP {(int)status} {status}";

        case HttpRequestException http when !containsCredentials:
          return $"network error: {http.Message}";

        // The base of the WCF family, so it must come after the specific ones above.
        case CommunicationException when !containsCredentials:
          return $"communication error: {e.Message}";

        // The library uses this for "client not initialized" and for refusing a read-modify-write.
        case InvalidOperationException when !containsCredentials:
          return e.Message;
      }
    }

    return containsCredentials ? ex.GetType().Name : $"{ex.GetType().Name}: {ex.Message}";
  }

  private static bool LooksLikeAuthFailure(string message) =>
    message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
    || message.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase)
    || message.Contains("not Authorized", StringComparison.OrdinalIgnoreCase);
}
