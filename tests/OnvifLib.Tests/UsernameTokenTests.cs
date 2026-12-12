using System.Net;
using System.Security.Cryptography;
using System.ServiceModel.Channels;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OnvifLib.Tests;

public class UsernameTokenTests
{
  private const string Username = "fixture-user";
  private const string Password = "dummy-päss猫";
  private static readonly DateTime DeviceTime = new(2001, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc);
  private static readonly XNamespace Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
  private static readonly XNamespace Wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
  private static readonly MessageVersion Version = MessageVersion.Soap12WSAddressing10;

  [Fact]
  public void EachOutgoingRequestHasItsOwnNonceAndDigestEvenWhenTheClientOrTokenIsReused()
  {
    var credentials = new NetworkCredential(Username, Password);
    var suppliedNonce = new byte[20];
    var clock = new SecurityToken(DeviceTime, suppliedNonce);
    var factory = new OnvifClientFactory();
    factory.SetSecurityToken(clock);
    var inspector = factory.CreateMessageInspector(credentials);

    // Keep the messages outstanding together so a subsequent send cannot mutate the first header.
    using var first = Prepare(inspector);
    using var second = Prepare(inspector);
    using var third = Prepare(factory.CreateMessageInspector(credentials));
    var observed = new HashSet<string>(StringComparer.Ordinal);
    foreach (var message in new[] { first, second, third })
    {
      var preview = XDocument.Parse(message.ToString()).Descendants(Wsse + "Security").Single();
      var wire = WriteEnvelope(message).Descendants(Wsse + "Security").Single();
      var encodedNonce = Field(wire, "Nonce").Value;
      Assert.True(observed.Add(encodedNonce), "Two requests used the same WS-Security nonce.");
      Assert.NotEqual(Convert.ToBase64String(suppliedNonce), encodedNonce);
      var nonce = Convert.FromBase64String(encodedNonce);
      Assert.Equal(20, nonce.Length);
      Assert.Equal(Convert.ToBase64String(nonce), encodedNonce);
      Assert.Equal(Username, Field(wire, "Username").Value);

      var created = wire.Descendants(Wsu + "Created").Single().Value;
      Assert.InRange(XmlConvert.ToDateTime(created, XmlDateTimeSerializationMode.Utc), DeviceTime, DeviceTime.AddHours(1));
      using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
      digest.AppendData(nonce);
      digest.AppendData(Encoding.UTF8.GetBytes(created + Password));
      var passwordDigest = Field(wire, "Password").Value;
      Assert.Equal(Convert.ToBase64String(digest.GetHashAndReset()), passwordDigest);
      Assert.Equal(encodedNonce, Field(preview, "Nonce").Value);
      Assert.Equal(created, Field(preview, "Created").Value);
      Assert.Equal(passwordDigest, Field(preview, "Password").Value);
    }
  }

  [Fact]
  public void EncodesKnownNonceAndPasswordDigestFromBinaryNonceAndUtf8Credentials()
  {
    byte[] nonce = Convert.FromHexString("FBFF00010203808182FEFDFC0011223344556677");
    using var request = Message.CreateMessage(Version, "urn:fixture:read");
    request.Headers.Add(new DigestSecurityHeader(new NetworkCredential(Username, Password), DeviceTime, nonce));
    var wire = WriteEnvelope(request).Descendants(Wsse + "Security").Single();
    Assert.Equal("2001-02-03T04:05:06.789Z", wire.Descendants(Wsu + "Created").Single().Value);
    var nonceElement = Field(wire, "Nonce");
    Assert.Equal("+/8AAQIDgIGC/v38ABEiM0RVZnc=", nonceElement.Value);
    Assert.Equal("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary",
      (string?)nonceElement.Attribute("EncodingType"));
    var passwordElement = Field(wire, "Password");
    Assert.Equal("sl+L1TBzJLAMgPgFL1UnOvdmDXw=", passwordElement.Value);
    Assert.Equal("http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest",
      (string?)passwordElement.Attribute("Type"));
  }

  [Fact]
  public void ClearingTheSecurityTokenOmitsAuthenticationAndPreservesCustomHeaders()
  {
    var factory = new OnvifClientFactory();
    factory.SetSecurityToken(new SecurityToken(DeviceTime, new byte[20]));
    factory.SetSecurityToken(null);
    var inspector = factory.CreateMessageInspector(new NetworkCredential(Username, Password));
    inspector.Headers.Add(MessageHeader.CreateHeader("RequestId", "urn:fixture", "fixture-id"));
    using var request = Prepare(inspector);
    var envelope = WriteEnvelope(request);
    Assert.Empty(envelope.Descendants(Wsse + "Security"));
    Assert.Equal("fixture-id", envelope.Descendants(XName.Get("RequestId", "urn:fixture")).Single().Value);
  }

  private static Message Prepare(CustomMessageInspector inspector)
  {
    var request = Message.CreateMessage(Version, "urn:fixture:read");
    inspector.BeforeSendRequest(ref request, null!);
    return request;
  }

  private static XElement Field(XElement security, string name) =>
    security.Descendants().Single(element => element.Name.LocalName == name);

  private static XDocument WriteEnvelope(Message message)
  {
    var xml = new StringBuilder();
    using (var writer = XmlWriter.Create(xml))
      message.WriteMessage(writer);
    return XDocument.Parse(xml.ToString());
  }
}
