using DurableApi.Infrastructure.Persistence;

namespace DurableApi.ArchitectureTests.Fixtures;

/// <summary>
/// Deliberately invalid fixture kept outside production assemblies to prove architecture rules fail on violations.
/// </summary>
internal static class InvalidDomainViolatingFixture
{
    public static Type ViolatingReference => typeof(ImportDbContext);
}
