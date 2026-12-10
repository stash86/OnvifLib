using System.Net;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OnvifLib.Tests;

public class SoapLogRedactionTests
{
  private static readonly XNamespace Device = "http://www.onvif.org/ver10/device/wsdl";
  private static readonly XNamespace Schema = "http://www.onvif.org/ver10/schema";
  private static readonly MessageVersion Version = MessageVersion.Soap12WSAddressing10;
  private const string Password = "dummy-account-secret";
  private const string EncodedPassword = "ZHVtbXktYWNjb3VudC1zZWNyZXQ=";

  [Theory]
  [InlineData("CreateUsers")]
  [InlineData("SetUser")]
  public void AccountChangesAndSecurityHeadersAreRedactedOnlyInTheLog(string operation)
  {
    var logger = new CaptureLog();
    var inspector = new CustomMessageInspector(logger);
    var nonce = Encoding.UTF8.GetBytes("dummy-nonce");
    inspector.Headers.Add(new DigestSecurityHeader(new NetworkCredential("operator", "dummy-login"),
      new SecurityToken(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), nonce)));

    using var original = WithBody(new XElement(Device + operation,
      new XElement(Device + "User", new XElement(Schema + "Username", "reader"),
        new XElement(Schema + "Password", Password), new XElement(Schema + "UserLevel", "User")),
      new XElement(Device + "User", new XElement(Schema + "Username", "operator"),
        new XElement(Schema + "Password", EncodedPassword), new XElement(Schema + "UserLevel", "Operator"))));
    var request = original;
    inspector.BeforeSendRequest(ref request, null!);
    using (request)
    {
      var wire = ReadEnvelope(request);
      Assert.Equal(new[] { Password, EncodedPassword }, wire.Descendants(Schema + "Password").Select(x => x.Value));
      var header = wire.Descendants().Single(x => x.Name.LocalName == "Security");
      var digest = header.Descendants().Single(x => x.Name.LocalName == "Password").Value;
      Assert.NotEmpty(digest);
      Assert.Equal(Convert.ToBase64String(nonce), header.Descendants().Single(x => x.Name.LocalName == "Nonce").Value);
      var capture = Assert.Single(logger.Messages);
      Assert.Equal("debug", capture.Level);
      Assert.Contains(operation, capture.Text);
      foreach (var sensitive in new[] { Password, EncodedPassword, digest, Convert.ToBase64String(nonce) })
        Assert.DoesNotContain(sensitive, capture.Text);
      // WCF may serialize the header twice with different Created timestamps and hence different digests.
      Assert.DoesNotMatch(@">[A-Za-z0-9+/]{27}=<", capture.Text);
    }
  }

  [Theory]
  [InlineData("https")]
  [InlineData("rtsp")]
  public void ReplyUrlsInTextAndAttributesKeepTheirFullValueOnlyOnTheWire(string scheme)
  {
    const string mediaUser = "dummy-media-user";
    var url = $"{scheme}://{mediaUser}:{Password}@media.example.test:8443/live?first=one&signature={EncodedPassword}#dummy-fragment";
    var response = new XElement(Device + "GetStreamUriResponse", new XAttribute("address", url),
      new XElement(Schema + "Uri", url), new XElement(Schema + "Timeout", "PT30S"));
    var logger = new CaptureLog();
    using var original = WithBody(response);
    var reply = original;
    new CustomMessageInspector(logger).AfterReceiveReply(ref reply, new object());
    using (reply)
    {
      var wire = ReadEnvelope(reply);
      Assert.Equal(url, wire.Descendants(Schema + "Uri").Single().Value);
      Assert.Equal(url, wire.Descendants(response.Name).Single().Attribute("address")?.Value);
      var capture = Assert.Single(logger.Messages);
      Assert.Equal("debug", capture.Level);
      Assert.Contains("GetStreamUriResponse", capture.Text);
      Assert.Contains("media.example.test:8443/live", capture.Text);
      Assert.Contains("PT30S", capture.Text);
      foreach (var sensitive in new[] { Password, EncodedPassword, mediaUser, "dummy-fragment" })
        Assert.DoesNotContain(sensitive, capture.Text);
    }
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void FaultsKeepTheirCodeButNeverLogEchoedSecretsFromTheReasonOrDetail(bool soap11)
  {
    var logger = new CaptureLog();
    var reason = new FaultReason("The camera rejected " + Password);
    var code = FaultCode.CreateSenderFaultCode("InvalidArgVal", "http://www.onvif.org/ver10/error");
    var fault = MessageFault.CreateFault(code, reason, EncodedPassword);
    using var original = Message.CreateMessage(soap11 ? MessageVersion.Soap11 : Version, fault, "urn:onvif:test:fault");
    var reply = original;
    new CustomMessageInspector(logger).AfterReceiveReply(ref reply, new object());
    using (reply)
    {
      var received = MessageFault.CreateFault(reply, 8192);
      Assert.Equal(reason.ToString(), received.Reason.ToString());
      Assert.Equal(EncodedPassword, received.GetDetail<string>());
      var capture = Assert.Single(logger.Messages);
      Assert.Equal("error", capture.Level);
      Assert.Contains("InvalidArgVal", capture.Text);
      Assert.DoesNotContain(Password, capture.Text);
      Assert.DoesNotContain(EncodedPassword, capture.Text);
    }
  }

  [Fact]
  public void UnknownFaultSubcodeCannotCarryAPasswordIntoTheErrorLog()
  {
    var logger = new CaptureLog();
    var code = FaultCode.CreateSenderFaultCode(Password, "urn:example:vendor");
    var fault = MessageFault.CreateFault(code, "The request was refused");
    using var original = Message.CreateMessage(Version, fault, "urn:onvif:test:fault");
    var reply = original;
    new CustomMessageInspector(logger).AfterReceiveReply(ref reply, new object());
    using (reply)
    {
      Assert.Equal(Password, MessageFault.CreateFault(reply, 8192).Code.SubCode?.Name);
      var capture = Assert.Single(logger.Messages);
      Assert.Equal("error", capture.Level);
      Assert.Contains("Sender", capture.Text);
      Assert.DoesNotContain(Password, capture.Text);
    }
  }

  [Theory]
  [InlineData("SetUser", Password, false)]
  [InlineData("CreateUsers", Password, false)]
  [InlineData("GetDeviceInformation", "MaintenanceInProgress", true)]
  public void CorrelatedFaultsKeepVendorCodesForOrdinaryCalls(string operation, string vendorCode, bool retainVendorCode)
  {
    var logger = new CaptureLog();
    var inspector = new CustomMessageInspector(logger);
    using var outgoing = WithBody(new XElement(Device + operation));
    var request = outgoing;
    var correlation = inspector.BeforeSendRequest(ref request, null!);
    using (request)
    {
      var code = FaultCode.CreateSenderFaultCode(vendorCode, "urn:example:vendor");
      using var incoming = Message.CreateMessage(Version, MessageFault.CreateFault(code, Password), "urn:onvif:test:fault");
      var reply = incoming;
      inspector.AfterReceiveReply(ref reply, correlation);
      using (reply)
      {
        Assert.Equal(vendorCode, MessageFault.CreateFault(reply, 8192).Code.SubCode?.Name);
        var error = Assert.Single(logger.Messages, entry => entry.Level == "error");
        Assert.Contains(retainVendorCode ? vendorCode : "Sender", error.Text);
        Assert.DoesNotContain(Password, error.Text);
      }
    }
  }

  [Fact]
  public void NamedCredentialItemsAndAttributesAreHiddenWhileProfileTokensRemainUseful()
  {
    var payload = new XElement(Schema + "Profiles", new XAttribute("token", "profile-012"),
      new XElement(Schema + "Configuration", new XAttribute("Password", Password),
        new XElement(Schema + "SimpleItem", new XAttribute("Name", "Password"), new XAttribute("Value", EncodedPassword)),
        new XElement(Schema + "SimpleItem", new XAttribute("Name", "Codec"), new XAttribute("Value", "H264"))));
    var logger = new CaptureLog();
    using var original = WithBody(payload);
    var reply = original;
    new CustomMessageInspector(logger).AfterReceiveReply(ref reply, new object());
    using (reply)
    {
      var profile = ReadEnvelope(reply).Descendants(payload.Name).Single();
      Assert.Equal(Password, (string?)profile.Element(Schema + "Configuration")?.Attribute("Password"));
      var item = profile.Descendants(Schema + "SimpleItem").Single(x => (string?)x.Attribute("Name") == "Password");
      Assert.Equal(EncodedPassword, (string?)item.Attribute("Value"));
      var capture = Assert.Single(logger.Messages);
      Assert.Equal("debug", capture.Level);
      Assert.Contains("profile-012", capture.Text);
      Assert.Contains("H264", capture.Text);
      Assert.DoesNotContain(Password, capture.Text);
      Assert.DoesNotContain(EncodedPassword, capture.Text);
    }
  }

  [Fact]
  public void APrivateXmlNamespaceOmitsTheCaptureWithoutDroppingTheWireMessage()
  {
    XNamespace vendor = $"https://vendor.example.test/extensions?sig={EncodedPassword}";
    var logger = new CaptureLog();
    using var original = WithBody(new XElement(vendor + "Configuration", new XElement(vendor + "Label", "Hall")));
    var reply = original;
    new CustomMessageInspector(logger).AfterReceiveReply(ref reply, new object());
    using (reply)
    {
      Assert.Equal("Hall", ReadEnvelope(reply).Descendants(vendor + "Label").Single().Value);
      var capture = Assert.Single(logger.Messages);
      Assert.Contains("omitted", capture.Text);
      Assert.DoesNotContain(EncodedPassword, capture.Text);
    }
  }

  [Fact]
  public void SuccessfulAccountWritesCannotEchoCredentialsThroughVendorResponseExtensions()
  {
    var logger = new CaptureLog();
    var inspector = new CustomMessageInspector(logger);
    using var outgoing = WithBody(new XElement(Device + "SetUser",
      new XElement(Device + "User", new XElement(Schema + "Password", Password))));
    var request = outgoing;
    var correlation = inspector.BeforeSendRequest(ref request, null!);
    using (request)
    {
      XNamespace vendor = "urn:example:vendor";
      using var incoming = WithBody(new XElement(Device + "SetUserResponse",
        new XElement(vendor + "Result", new XAttribute("status", EncodedPassword), Password)));
      var reply = incoming;
      reply.Headers.Add(MessageHeader.CreateHeader("RequestId", vendor.NamespaceName, "fixture-request-572"));
      inspector.AfterReceiveReply(ref reply, correlation);
      using (reply)
      {
        var wire = ReadEnvelope(reply).Descendants(vendor + "Result").Single();
        Assert.Equal(Password, wire.Value);
        Assert.Equal(EncodedPassword, (string?)wire.Attribute("status"));
        var response = Assert.Single(logger.Messages, e => e.Text.Contains("SetUserResponse", StringComparison.Ordinal));
        Assert.Equal("debug", response.Level);
        Assert.Contains("fixture-request-572", response.Text);
        Assert.DoesNotContain(Password, response.Text);
        Assert.DoesNotContain(EncodedPassword, response.Text);
      }
    }
  }

  [Theory]
  [InlineData("<Envelope><Body>dummy-account-secret")]
  [InlineData("<!DOCTYPE Envelope [<!ENTITY local 'dummy-account-secret'>]><Envelope><Body>&local;</Body></Envelope>")]
  public void UnreadableOrProhibitedXmlUsesASafePlaceholder(string xml)
  {
    var capture = SoapLog.Redact(xml, out var containsCredentials);
    Assert.True(containsCredentials);
    Assert.Contains("omitted", capture);
    Assert.DoesNotContain(Password, capture);
  }

  private static Message WithBody(XElement body) =>
    Message.CreateMessage(Version, Device.NamespaceName + "/" + body.Name.LocalName, new XmlBody(body));

  private static XDocument ReadEnvelope(Message message)
  {
    var xml = new StringBuilder();
    using (var writer = XmlWriter.Create(xml, new XmlWriterSettings { OmitXmlDeclaration = true }))
      message.WriteMessage(writer);
    return XDocument.Parse(xml.ToString());
  }

  private sealed class XmlBody(XElement body) : BodyWriter(true)
  {
    protected override void OnWriteBodyContents(XmlDictionaryWriter writer) => body.WriteTo(writer);
  }

  private sealed class CaptureLog : IOnvifLogger
  {
    public List<(string Level, string Text)> Messages { get; } = [];
    public void Debug(string message) => Messages.Add(("debug", message));
    public void Info(string message) => Messages.Add(("info", message));
    public void Warning(string message) => Messages.Add(("warning", message));
    public void Error(string message) => Messages.Add(("error", message));
  }
}
