using System.ServiceModel.Channels;
using System.ServiceModel.Dispatcher;
using System.ServiceModel;

namespace OnvifLib
{
  public class CustomMessageInspector(IOnvifLogger? logger = null) : IClientMessageInspector
  {
    private const string WsseNamespace = @"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private readonly IOnvifLogger? _logger = DiagnosticUrls.ForSoap(logger);

    public List<MessageHeader> Headers { get; } = new List<MessageHeader>();
    internal Func<MessageHeader>? CreateSecurityHeader { get; init; }

    public void AfterReceiveReply(ref Message reply, object correlationState)
    {
      foreach (var header in reply.Headers)
        if (header.Name.IndexOf("Security", StringComparison.InvariantCulture) != -1 && header.Namespace.Contains(WsseNamespace))
          reply.Headers.UnderstoodHeaders.Add(header);

      // Buffering re-reads the one-shot message; only pay that cost when logging.
      if (_logger != null)
      {
        var capture = Capture(ref reply, correlationState as bool?, out _);
        // SOAP faults arrive as a normal HTTP 500 reply — surface them as errors.
        if (reply.IsFault)
          _logger.Error("[ONVIF <] " + capture);
        else
          _logger.Debug("[ONVIF <] " + capture);
      }
    }

    public object BeforeSendRequest(ref Message request, IClientChannel channel)
    {
      // WCF may serialize a buffered request several times. Give each message one stable UsernameToken.
      if (CreateSecurityHeader is { } createHeader)
        request.Headers.Insert(0, createHeader());
      foreach (var header in Headers)
        request.Headers.Insert(0, header);

      if (_logger == null) return request;
      _logger.Debug("[ONVIF >] " + Capture(ref request, null, out var containsCredentials));
      return containsCredentials;
    }

    private static string Capture(ref Message message, bool? requestContainedCredentials, out bool containsCredentials)
    {
      using var buffer = message.CreateBufferedCopy(int.MaxValue);
      message = buffer.CreateMessage();
      using var copy = buffer.CreateMessage();
      containsCredentials = true;
      try
      {
        if (copy.IsFault)
        {
          // A fault reason, detail or vendor-defined code can quote the submitted password.
          var fault = MessageFault.CreateFault(copy, SoapLog.MaxCaptureSize);
          // Without request context we cannot safely attribute a vendor-defined code.
          return OnvifErrors.DescribeFault(fault.Code, requestContainedCredentials != false);
        }
        return SoapLog.Redact(copy.ToString(), out containsCredentials, requestContainedCredentials == true);
      }
      catch (Exception ex) when (ex is CommunicationException or System.Xml.XmlException or FormatException
                                   or InvalidOperationException or ArgumentException or System.Runtime.Serialization.SerializationException)
      {
        // The wire copy is already restored. Camera-controlled exception text can contain the same secrets.
        return $"[SOAP capture omitted: {ex.GetType().Name}]";
      }
    }
  }
}
