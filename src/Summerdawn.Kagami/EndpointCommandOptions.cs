using Summerdawn.Kagami.Connectors;

namespace Summerdawn.Kagami;

/// <summary>
/// Represents the endpoints available to the list, login, and logout commands.
/// </summary>
internal sealed record EndpointCommandOptions(IReadOnlyDictionary<string, EndpointDefinition> Endpoints);
