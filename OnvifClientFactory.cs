using System.Net;
using System.ServiceModel;
using System.ServiceModel.Channels;

namespace OnvifLib
{
  public class OnvifClientFactory(IOnvifLogger? logger = null)
  {
    private SecurityToken? _securityToken = null;
    public TClient CreateClient<TClient, TInterface>(
        EndpointAddress endpoint,
        CustomBinding binding,
        string username,
        string password)
        where TInterface : class
        where TClient : ClientBase<TInterface>, TInterface
    {
      var serviceBinding = CustomBindingProvider.ForService(binding, endpoint.Uri.OriginalString);
      var client = (TClient)Activator.CreateInstance(typeof(TClient), serviceBinding, endpoint)!;

      // Configure digest / username credentials on the client
      client.ClientCredentials.UserName.UserName = username;
      client.ClientCredentials.UserName.Password = password;

      client.ClientCredentials.HttpDigest.ClientCredential.UserName = username;
      client.ClientCredentials.HttpDigest.ClientCredential.Password = password;

      var inspector = CreateMessageInspector(client.ClientCredentials.HttpDigest.ClientCredential);
      client.Endpoint.EndpointBehaviors.Add(new CustomEndpointBehavior(inspector));

      return client;
    }

    internal CustomMessageInspector CreateMessageInspector(NetworkCredential credential)
    {
      var token = _securityToken;
      return new CustomMessageInspector(logger)
      {
        CreateSecurityHeader = token is null ? null : () =>
          new DigestSecurityHeader(credential, token.CurrentServerTime, SecurityToken.CreateNonce())
      };
    }

    public void SetSecurityToken(SecurityToken? token)
    {
      _securityToken = token;
    }
    public SecurityToken? GetSecurityToken()
    {
      return _securityToken;
    }
  }

}
