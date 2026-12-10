using System.Xml;
using System.Xml.Linq;

namespace OnvifLib
{
  internal static class SoapLog
  {
    internal const int MaxCaptureSize = 4 * 1024 * 1024;
    private const string Hidden = "[redacted]";
    private const string Omitted = "[SOAP capture omitted: could not safely render the envelope]";
    private static readonly HashSet<string> SecretFields = new(StringComparer.OrdinalIgnoreCase)
    {
      "Password", "PasswordDigest", "Passphrase", "PSK", "Key", "PrivateKey", "Secret", "ClientSecret",
      "Credentials", "UserCredential", "UsernameToken", "BinarySecurityToken", "SecurityToken", "Nonce",
      "AccessToken", "RefreshToken", "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie",
      "EncryptedData", "EncryptedKey", "BackupFiles", "SystemLog", "SupportInformation",
    };

    internal static string Redact(string xml, out bool containsCredentials, bool protectReplyBody = false)
    {
      containsCredentials = true;
      try
      {
        // Only the diagnostic copy has this limit. A formatting failure must never expose the raw message.
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
          DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCaptureSize,
          IgnoreComments = true, IgnoreProcessingInstructions = true,
        });
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        var envelope = document.Root;
        if (envelope == null || envelope.Name.LocalName != "Envelope") return Omitted;
        var soap = envelope.Name.Namespace;
        var body = envelope.Element(soap + "Body");
        if (body == null || body.Element(soap + "Fault") != null) return Omitted;
        var operation = body.Elements().FirstOrDefault()?.Name;
        var sensitiveBody = operation?.LocalName is "CreateUsers" or "SetUser" or "SetRemoteUser";
        var accountReply = operation?.LocalName is "CreateUsersResponse" or "SetUserResponse" or "SetRemoteUserResponse";
        if (protectReplyBody || accountReply)
        {
          // The standard account replies are empty. Vendor extensions can echo the submitted credentials.
          body.RemoveAttributes();
          if (accountReply) body.ReplaceNodes(new XElement(operation!, Hidden));
          else body.Value = Hidden;
        }

        foreach (var element in document.Descendants())
        {
          // Changing an xmlns attribute alone leaves the original namespace on expanded XML names.
          // Omit this capture if serialization could emit a credential-bearing namespace URI again.
          if (PrivateNamespace(element.Name.NamespaceName) || element.Attributes().Any(a =>
              PrivateNamespace(a.Name.NamespaceName) || (a.IsNamespaceDeclaration && PrivateNamespace(a.Value)))) return Omitted;

          string field = element.Name.LocalName;
          string? itemName = (string?)element.Attribute("Name");
          if (SecretFields.Contains(field) || (field == "Token" && element.Parent?.Name.LocalName == "User")
              || (itemName != null && SecretFields.Contains(itemName))
              || (field == "Security" && element.Parent?.Name == soap + "Header"))
          {
            if (element.Ancestors().Contains(body)) sensitiveBody = true;
            element.RemoveAttributes();
            element.Value = Hidden;
            continue;
          }

          foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
          {
            var name = attribute.Name.LocalName;
            if (SecretFields.Contains(name))
            {
              if (element.AncestorsAndSelf().Contains(body)) sensitiveBody = true;
              attribute.Value = Hidden;
            }
            else attribute.Value = SafeValue(name == "Value" && itemName != null ? itemName : name, attribute.Value);
          }

          if (!element.HasElements)
          {
            // Combine text and CDATA first so splitting a URL across XML nodes cannot bypass redaction.
            var value = element.Value;
            var safe = SafeValue(field, value);
            if (value != safe) element.Value = safe;
          }
          else
          {
            // ONVIF structured values are in child elements. Mixed prose can contain embedded markup.
            foreach (var node in element.Nodes().OfType<XText>())
              if (!string.IsNullOrWhiteSpace(node.Value)) node.Value = Hidden;
          }
        }
        var capture = document.ToString(SaveOptions.DisableFormatting);
        containsCredentials = sensitiveBody;
        return capture;
      }
      catch (XmlException) { return Omitted; }
    }

    private static bool PrivateNamespace(string value)
    {
      if (!value.Contains("://", StringComparison.Ordinal)) return false;
      int hash = value.IndexOf('#');
      return value.Contains('@') || value.Contains('?') || (hash >= 0 && hash < value.Length - 1);
    }

    private static string SafeValue(string name, string value)
    {
      if (value.Contains('<')) return Hidden;
      if (name.Equals("XAddrs", StringComparison.OrdinalIgnoreCase))
        return DiagnosticUrls.RedactUriValue(value, allowList: true);
      if (name.EndsWith("Uri", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Url", StringComparison.OrdinalIgnoreCase)
          || name is "XAddr" or "Address" or "To" or "href")
        return DiagnosticUrls.RedactUriValue(value);
      return DiagnosticUrls.Redact(value);
    }
  }
}
