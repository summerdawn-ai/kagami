using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Summerdawn.Kagami.Authentication;
using Summerdawn.Kagami.Configuration;
using Summerdawn.Kagami.DependencyInjection;

namespace Summerdawn.Kagami.Tests;

public sealed class KagamiServiceCollectionExtensionsTests
{
    [Fact]
    public void AddKagami_BindsEndpointCommandsAndCredentialsFromExistingKeys()
    {
        using var configuration = new ConfigurationManager
        {
            ["Kagami:Endpoints:Work:Type"] = "Google",
            ["Kagami:Endpoints:Work:Credential:Type"] = "GoogleOAuthCredential",
            ["Kagami:Endpoints:Work:Credential:ClientId"] = "test-client",
            ["Kagami:Endpoints:Work:Credential:ClientSecret"] = "test-secret",
            ["Kagami:Endpoints:Work:Properties:userId"] = "test@example.com",
        };

        using var provider = new ServiceCollection().AddKagami(configuration.GetSection("Kagami")).BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<EndpointCommandOptions>>().Value;
        var endpoint = options.Endpoints["Work"];
        Assert.Equal("Google", endpoint.Type);
        Assert.Equal("test-client", endpoint.Credential.ClientId);
        Assert.Equal("test@example.com", endpoint.Properties["userId"]);
        Assert.IsType<GoogleOAuthCredential>(provider.GetRequiredService<CredentialManager>().Get("Work"));
        Assert.Null(provider.GetService<KagamiSection>());
    }
}
