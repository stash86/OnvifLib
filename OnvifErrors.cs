using System.Net.Sockets;
using System.ServiceModel;
using System.Xml;

namespace OnvifLib
{
  /// <summary>Formats camera failures for diagnostic output.</summary>
  public static class OnvifErrors
  {
    /// <summary>Returns the most specific usable SOAP fault code, omitting camera-supplied reasons and details.</summary>
    /// <param name="code">The outer SOAP code, including any nested subcode.</param>
    /// <param name="containsCredentials">Restricts the result to known codes when a request contains credentials.</param>
    public static string DescribeFault(FaultCode? code, bool containsCredentials = false)
    {
      string summary = "SOAP fault";
      for (; code is not null; code = code.SubCode)
      {
        if (IsReportableCode(code.Name, containsCredentials)) summary = $"SOAP fault {code.Name}";
      }
      return summary;
    }

    private static bool IsReportableCode(string name, bool containsCredentials)
    {
      // A vendor-defined code can contain a submitted password, even when it is a valid XML name.
      if (containsCredentials)
        return name is "Sender" or "Receiver" or "Client" or "Server" or "VersionMismatch" or "MustUnderstand"
          or "DataEncodingUnknown" or "InvalidArgVal" or "ActionNotSupported" or "NotAuthorized" or "OperationProhibited"
          or "PasswordTooWeak" or "PasswordTooLong" or "UsernameTooLong" or "UsernameClash" or "TooManyUsers"
          or "UsernameMissing" or "FixedUser" or "AnonymousNotAllowed";
      if (string.IsNullOrEmpty(name)) return false;
      try { return XmlConvert.VerifyNCName(name) == name; }
      catch (XmlException) { return false; }
    }

    /// <summary>Returns safe exception details for a diagnostic log and a single-line summary for a SOAP fault.</summary>
    /// <param name="ex">The operation failure, including wrapped or aggregated exceptions.</param>
    /// <param name="containsCredentials">Omits unstructured exception messages for requests that contain credentials.</param>
    public static (string? FaultSummary, string Details) DescribeForDiagnostics(Exception ex, bool containsCredentials = false)
    {
      var (fault, details) = Format(ex, containsCredentials, omitUnreachableStack: false);
      return (fault, DiagnosticUrls.Redact(details));
    }

    internal static string Describe(Exception ex)
    {
      var (fault, details) = Format(ex, containsCredentials: false, omitUnreachableStack: true);
      return fault is null ? details : $"{fault}{Environment.NewLine}{details}";
    }

    private static (string? FaultSummary, string Details) Format(Exception ex, bool containsCredentials, bool omitUnreachableStack)
    {
      var chain = Causes(ex).ToArray();
      var fault = chain.OfType<FaultException>().FirstOrDefault();
      if (containsCredentials || fault is not null)
      {
        // A wrapper's message or a sibling in an aggregate can include the entire fault.
        var trace = string.Join(Environment.NewLine, chain.Select(e => $"{e.GetType().FullName}{Environment.NewLine}{e.StackTrace}"));
        return (fault is null ? null : DescribeFault(fault.Code, containsCredentials), trace);
      }

      // A camera that cannot be reached may be polled repeatedly. The library keeps its
      // routine network errors short while an explicitly requested diagnostic trace stays complete.
      return (null, omitUnreachableStack && IsUnreachable(ex) ? $"{ex.GetType().Name}: {ex.Message}" : ex.ToString());
    }

    private static IEnumerable<Exception> Causes(Exception ex)
    {
      yield return ex;
      if (ex is AggregateException group)
      {
        foreach (var inner in group.InnerExceptions)
          foreach (var cause in Causes(inner)) yield return cause;
      }
      else if (ex.InnerException is { } inner)
      {
        foreach (var cause in Causes(inner)) yield return cause;
      }
    }

    private static bool IsUnreachable(Exception ex)
    {
      // WCF wraps the transport's failure (CommunicationException -> HttpRequestException ->
      // SocketException), so walk the chain as IsAuthError does.
      for (var e = ex; e != null; e = e.InnerException)
      {
        switch (e)
        {
          case SocketException:
          case TimeoutException:
          case EndpointNotFoundException:
          // No status code: the request never got an answer, as opposed to an HTTP error from it.
          case HttpRequestException { StatusCode: null }:
            return true;
        }
      }
      return false;
    }
  }
}
