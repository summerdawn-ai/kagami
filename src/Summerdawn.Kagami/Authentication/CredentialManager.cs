using System.Security.Cryptography.X509Certificates;

using Azure.Identity;

using Summerdawn.Kagami.Connectors;

namespace Summerdawn.Kagami.Authentication;

/// <summary>
/// Creates and manages the credentials configured for Kagami endpoints.
/// </summary>
internal sealed class CredentialManager(GoogleTokenCache tokenCache, HttpClient httpClient)
{
    private readonly Dictionary<string, IConnectorCredential> credentials = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Creates and retains the credential for an endpoint.
    /// </summary>
    public IConnectorCredential Create(string endpointName, EndpointDefinition endpoint)
    {
        IConnectorCredential credential = endpoint.Credential.Type switch
        {
            CredentialDefinition.GoogleOAuthCredential => CreateGoogleOAuth(endpointName, endpoint),
            CredentialDefinition.MicrosoftClientCredential => CreateMicrosoftClientCredential(endpoint.Credential),
            _ => throw new InvalidOperationException($"Unknown credential type '{endpoint.Credential.Type}'.")
        };

        credentials[endpointName] = credential;
        return credential;
    }

    /// <summary>
    /// Gets the retained credential for an endpoint.
    /// </summary>
    public IConnectorCredential Get(string endpointName) => credentials.TryGetValue(endpointName, out var credential)
        ? credential
        : throw new InvalidOperationException($"Endpoint '{endpointName}' has no configured credential.");

    /// <summary>
    /// Reports the configured credential and cached-token status for each endpoint.
    /// </summary>
    public IReadOnlyList<EndpointCredentialStatus> List(IReadOnlyDictionary<string, EndpointDefinition> endpoints) =>
        endpoints
            .Select(pair =>
            {
                string? status = pair.Value.Credential.Type switch
                {
                    CredentialDefinition.GoogleOAuthCredential => tokenCache.Load(pair.Key) is { AccessToken: not null } ? "Token cached" : "No token cached",
                    CredentialDefinition.MicrosoftClientCredential => "Not applicable",
                    _ => "Unknown",
                };

                return new EndpointCredentialStatus(pair.Key, pair.Value.Type, pair.Value.Credential.Type, status);
            })
            .OrderBy(status => status.EndpointName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// Gets a Google access token, using the cache or interactive authorization as required.
    /// </summary>
    public async Task<CredentialOperationResult> LoginAsync(string endpointName, EndpointDefinition endpoint, CancellationToken cancellationToken = default)
    {
        if (endpoint.Credential.Type == CredentialDefinition.MicrosoftClientCredential)
        {
            return new CredentialOperationResult("This credential does not require login.");
        }

        if (Get(endpointName) is not GoogleOAuthCredential credential)
        {
            throw new InvalidOperationException($"Endpoint '{endpointName}' does not support login.");
        }

        _ = await credential.GetAccessTokenAsync(cancellationToken);
        return new CredentialOperationResult("Google login successful.");
    }

    /// <summary>
    /// Removes the cached Google token for an endpoint.
    /// </summary>
    public CredentialOperationResult Logout(string endpointName, EndpointDefinition endpoint)
    {
        if (endpoint.Credential.Type == CredentialDefinition.MicrosoftClientCredential)
        {
            return new CredentialOperationResult("The credential type for this endpoint does not support logout.");
        }

        if (Get(endpointName) is GoogleOAuthCredential credential)
        {
            return new CredentialOperationResult(credential.Logout()
                ? "Google credential removed from cache."
                : "No cached Google credential found.");
        }

        throw new InvalidOperationException($"Endpoint '{endpointName}' does not support logout.");
    }

    private GoogleOAuthCredential CreateGoogleOAuth(string endpointName, EndpointDefinition endpoint)
    {
        string clientId = RequireField(endpoint.Credential.ClientId, "ClientId", CredentialDefinition.GoogleOAuthCredential);
        string clientSecret = RequireField(endpoint.Credential.ClientSecret, "ClientSecret", CredentialDefinition.GoogleOAuthCredential);
        string expectedUserId = RequireField(endpoint.Properties.GetOptionalValue("userId"), "userId", CredentialDefinition.GoogleOAuthCredential);
        return new GoogleOAuthCredential(clientId, clientSecret, endpointName, expectedUserId, ScopesFor(endpoint.Type), httpClient, tokenCache);
    }

    private static MicrosoftClientCredential CreateMicrosoftClientCredential(CredentialDefinition definition)
    {
        string tenantId = RequireField(definition.TenantId, "TenantId", CredentialDefinition.MicrosoftClientCredential);
        string clientId = RequireField(definition.ClientId, "ClientId", CredentialDefinition.MicrosoftClientCredential);

        if (!string.IsNullOrWhiteSpace(definition.ClientSecret))
        {
            return new MicrosoftClientCredential(new ClientSecretCredential(tenantId, clientId, definition.ClientSecret));
        }

        if (!string.IsNullOrWhiteSpace(definition.CertificatePath))
        {
            var cert = string.IsNullOrWhiteSpace(definition.CertificatePassword)
                ? X509CertificateLoader.LoadPkcs12FromFile(definition.CertificatePath, null)
                : X509CertificateLoader.LoadPkcs12FromFile(definition.CertificatePath, definition.CertificatePassword);
            return new MicrosoftClientCredential(new ClientCertificateCredential(tenantId, clientId, cert));
        }

        throw new InvalidOperationException($"{CredentialDefinition.MicrosoftClientCredential} requires either 'ClientSecret' or 'CertificatePath'.");
    }

    private static IReadOnlyList<string> ScopesFor(string endpointType) => endpointType switch
    {
        EndpointDefinition.Google => ["https://www.googleapis.com/auth/contacts", "https://www.googleapis.com/auth/calendar", "openid", "email"],
        EndpointDefinition.GoogleContacts => ["https://www.googleapis.com/auth/contacts", "openid", "email"],
        EndpointDefinition.GoogleEvents => ["https://www.googleapis.com/auth/calendar", "openid", "email"],
        _ => [],
    };

    private static string RequireField(string? value, string fieldName, string credentialType)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Credential type '{credentialType}' requires '{fieldName}'.");
        }

        return value;
    }
}

/// <summary>
/// Represents the credential and cached-token status of a configured endpoint.
/// </summary>
internal sealed record EndpointCredentialStatus(
    string EndpointName,
    string EndpointType,
    string CredentialType,
    string Status);

/// <summary>
/// Represents the result of an endpoint credential operation.
/// </summary>
internal sealed record CredentialOperationResult(string Message);
