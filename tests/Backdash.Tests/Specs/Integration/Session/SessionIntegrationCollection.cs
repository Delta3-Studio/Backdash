namespace Backdash.Tests.Specs.Integration.Session;

/// <summary>
///     Sessions over the in-memory network depend on timing: running them alongside the other tests starves
///     the thread pool that delivers the packets, and network stalls of about a second make them flaky.
/// </summary>
[CollectionDefinition(nameof(SessionIntegrationCollection), DisableParallelization = true)]
public sealed class SessionIntegrationCollection;
