using EventServiceReference1;
using System.ServiceModel.Channels;
using System.Xml;

namespace OnvifLib.Tests;

public class EventSubscriptionCredentialTests
{
  private const string CameraUrl = "https://camera.example.test/onvif/events";
  private static CustomBinding Binding => new CustomBindingProvider(15, CameraUrl).Current;

  // Direct factory callers anchor subscriptions to the event URL they chose.
  private sealed class DirectEvents(string username, string password)
    : EventService1(CameraUrl, Binding, username, password, WSDL_EVENTS) { }

  private static EndpointReferenceType Reference(string address) => new()
  {
    Address = new AttributedURIType { Value = address }
  };

  [Theory]
  [InlineData("operator", "dummy")]
  [InlineData("operator", "")]
  [InlineData("", "dummy")]
  public void EverySubscriptionChecksTheOriginBeforeCreatingEitherChannel(string username, string password)
  {
    using var service = new DirectEvents(username, password);
    var reference = Reference("https://CAMERA.example.test:443/pull/1?session=fixture");
    var parameter = new XmlDocument().CreateElement("id", "SubscriptionId", "urn:fixture");
    parameter.InnerText = "subscription-one";
    reference.ReferenceParameters = new ReferenceParametersType { Any = [parameter] };
    var first = service.ResolvePullPointAddress(reference);
    Assert.Equal(new Uri(reference.Address.Value), first.Uri);
    var header = Assert.Single(first.Headers);
    Assert.Equal(parameter.LocalName, header.Name);
    Assert.Equal(parameter.NamespaceURI, header.Namespace);

    reference.Address.Value = "https://other.example.test/pull/private-path?token=fixture-secret";
    var refused = Assert.Throws<InvalidOperationException>(() => service.ResolvePullPointAddress(reference));
    Assert.Contains("other.example.test", refused.Message);
    Assert.DoesNotContain("private-path", refused.Message);
    Assert.DoesNotContain("fixture-secret", refused.Message);

    Assert.Equal("/pull/2", service.ResolvePullPointAddress(Reference("https://camera.example.test/pull/2")).Uri.AbsolutePath);
  }

  [Fact]
  public void ADelegatedEventServiceAndItsPullPointRequireTheirOwnApprovedOrigins()
  {
    var policy = new SoapCredentialPolicy(CameraUrl);
    policy.ApproveOrigin(new Uri("https://events.example.test"));
    using var service = new EventService1("https://events.example.test/service", Binding, "operator", "dummy",
      EventService1.WSDL_EVENTS, null, null, policy);
    var reference = Reference("https://pull.example.test:8443/subscription/1");
    Assert.Throws<InvalidOperationException>(() => service.ResolvePullPointAddress(reference));
    policy.ApproveOrigin(new Uri("https://pull.example.test:8443"));
    Assert.Equal(new Uri(reference.Address.Value), service.ResolvePullPointAddress(reference).Uri);
    Assert.Throws<InvalidOperationException>(() => service.ResolvePullPointAddress(Reference("https://pull.example.test/subscription/1")));
  }

  [Fact]
  public async Task RefusesAnUnapprovedEventServiceBeforeInitializingItsAuthentication()
  {
    bool createdToken = false;
    var policy = new SoapCredentialPolicy(CameraUrl);
    await Assert.ThrowsAsync<InvalidOperationException>(() => EventService1.CreateAsync(
      "https://events.example.test/service", Binding, "operator", "dummy", EventService1.WSDL_EVENTS,
      () => { createdToken = true; return new SecurityToken(DateTime.UtcNow, []); }, null, policy));
    Assert.False(createdToken);
  }

  [Fact]
  public void AnonymousCrossOriginSubscriptionsStillRequireAnAbsoluteHttpEndpoint()
  {
    using var service = new DirectEvents("", "");
    var reference = Reference("http://anonymous.example.test:8080/subscription/1");
    Assert.Equal(new Uri(reference.Address.Value), service.ResolvePullPointAddress(reference).Uri);
    Assert.Throws<InvalidOperationException>(() => service.ResolvePullPointAddress(null));
    Assert.Throws<InvalidOperationException>(() => service.ResolvePullPointAddress(Reference("/subscription")));
    Assert.Throws<InvalidOperationException>(() => service.ResolvePullPointAddress(Reference("file:///subscription")));
  }
}
