using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using DurableApi.Api.Endpoints;
using DurableApi.Application.Imports;
using DurableApi.ArchitectureTests.Fixtures;
using DurableApi.Domain.Imports;
using DurableApi.Infrastructure;
using DurableApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Assembly = System.Reflection.Assembly;

namespace DurableApi.ArchitectureTests;

public sealed class CleanArchitectureTests
{
    private static readonly Assembly DomainAssembly = typeof(ImportOperation).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(SubmitImportCommandHandler).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(DependencyInjection).Assembly;
    private static readonly Assembly ApiAssembly = typeof(ImportEndpoints).Assembly;
    private static readonly Assembly WorkerAssembly = Assembly.Load("DurableApi.Worker");
    private static readonly Assembly MigratorAssembly = Assembly.Load("DurableApi.Migrator");

    private static readonly Assembly[] ProductionAssemblies =
    [
        DomainAssembly,
        ApplicationAssembly,
        InfrastructureAssembly,
        ApiAssembly,
        WorkerAssembly,
        MigratorAssembly,
    ];

    private static readonly Architecture ProductionArchitecture =
        new ArchLoader().LoadAssemblies(ProductionAssemblies).Build();

    private static readonly IObjectProvider<IType> DomainLayer =
        Types().That().ResideInAssembly(DomainAssembly).As("Domain Layer");

    private static readonly IObjectProvider<IType> ApplicationLayer =
        Types().That().ResideInAssembly(ApplicationAssembly).As("Application Layer");

    private static readonly IObjectProvider<IType> InfrastructureLayer =
        Types().That().ResideInAssembly(InfrastructureAssembly).As("Infrastructure Layer");

    private static readonly IObjectProvider<IType> ApiLayer =
        Types().That().ResideInAssembly(ApiAssembly).As("Api Layer");

    private static readonly IObjectProvider<IType> WorkerLayer =
        Types().That().ResideInAssembly(WorkerAssembly).As("Worker Layer");

    [Fact]
    public void Discovery_ShouldFindAllProductionAssembliesAndTypes()
    {
        Assert.Equal(6, ProductionAssemblies.Length);
        Assert.NotEmpty(ProductionArchitecture.Types);
        Assert.Contains(ProductionAssemblies, a => string.Equals(a.GetName().Name, DomainAssembly.GetName().Name, StringComparison.Ordinal));
        Assert.Contains(ProductionAssemblies, a => string.Equals(a.GetName().Name, ApplicationAssembly.GetName().Name, StringComparison.Ordinal));
        Assert.Contains(ProductionAssemblies, a => string.Equals(a.GetName().Name, InfrastructureAssembly.GetName().Name, StringComparison.Ordinal));
        Assert.Contains(ProductionAssemblies, a => string.Equals(a.GetName().Name, ApiAssembly.GetName().Name, StringComparison.Ordinal));
        Assert.Contains(ProductionAssemblies, a => string.Equals(a.GetName().Name, WorkerAssembly.GetName().Name, StringComparison.Ordinal));
        Assert.Contains(ProductionAssemblies, a => string.Equals(a.GetName().Name, MigratorAssembly.GetName().Name, StringComparison.Ordinal));
    }

    [Fact]
    public void Domain_ShouldHaveNoForbiddenDependencies()
    {
        var referenced = DomainAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();

        Assert.DoesNotContain(referenced, name =>
            name.StartsWith(InfrastructureAssembly.GetName().Name!, StringComparison.Ordinal)
            || name.StartsWith(ApiAssembly.GetName().Name!, StringComparison.Ordinal)
            || name.StartsWith(WorkerAssembly.GetName().Name!, StringComparison.Ordinal)
            || name.StartsWith(ApplicationAssembly.GetName().Name!, StringComparison.Ordinal)
            || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || name.StartsWith("Npgsql", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
            || name.StartsWith("OpenTelemetry", StringComparison.Ordinal));

        Types().That().Are(DomainLayer)
            .Should().NotDependOnAny(ApplicationLayer)
            .AndShould().NotDependOnAny(InfrastructureLayer)
            .AndShould().NotDependOnAny(ApiLayer)
            .AndShould().NotDependOnAny(WorkerLayer)
            .Check(ProductionArchitecture);
    }

    [Fact]
    public void Application_ShouldNotReferenceOuterLayers()
    {
        var referenced = ApplicationAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();

        Assert.DoesNotContain(referenced, name =>
            name.StartsWith(InfrastructureAssembly.GetName().Name!, StringComparison.Ordinal)
            || name.StartsWith(ApiAssembly.GetName().Name!, StringComparison.Ordinal)
            || name.StartsWith(WorkerAssembly.GetName().Name!, StringComparison.Ordinal));

        Types().That().Are(ApplicationLayer)
            .Should().NotDependOnAny(InfrastructureLayer)
            .AndShould().NotDependOnAny(ApiLayer)
            .AndShould().NotDependOnAny(WorkerLayer)
            .Check(ProductionArchitecture);
    }

    [Fact]
    public void ApiAndWorker_ShouldNotReferenceEachOther()
    {
        var apiRefs = ApiAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
        var workerRefs = WorkerAssembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();

        Assert.DoesNotContain(WorkerAssembly.GetName().Name!, apiRefs, StringComparer.Ordinal);
        Assert.DoesNotContain(ApiAssembly.GetName().Name!, workerRefs, StringComparer.Ordinal);

        Types().That().Are(ApiLayer).Should().NotDependOnAny(WorkerLayer).Check(ProductionArchitecture);
        Types().That().Are(WorkerLayer).Should().NotDependOnAny(ApiLayer).Check(ProductionArchitecture);
    }

    [Fact]
    public void Endpoints_ShouldNotDependOnDbContextOrRepositories()
    {
        var forbiddenPersistence = Types().That()
            .ResideInNamespace(typeof(ImportDbContext).Namespace!)
            .And().HaveNameEndingWith("Repository")
            .Or().AreAssignableTo(typeof(DbContext))
            .As("DbContext or Repository Implementations");

        Types().That()
            .ResideInNamespace(typeof(ImportEndpoints).Namespace!)
            .Should().NotDependOnAny(forbiddenPersistence)
            .Check(ProductionArchitecture);
    }

    [Fact]
    public void ProductionProjects_ShouldHaveNoCycles()
    {
        var names = ProductionAssemblies.Select(a => a.GetName().Name!).ToHashSet(StringComparer.Ordinal);
        var graph = ProductionAssemblies.ToDictionary(
            a => a.GetName().Name!,
            a => a.GetReferencedAssemblies()
                .Select(r => r.Name!)
                .Where(names.Contains)
                .ToList(),
            StringComparer.Ordinal);

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in graph.Keys)
        {
            Assert.False(HasCycle(node, graph, visiting, visited), $"Cycle detected starting at {node}.");
        }
    }

    [Fact]
    public void CommandHandlers_ShouldBeSealed()
    {
        Classes().That()
            .ResideInAssembly(ApplicationAssembly)
            .And().HaveNameEndingWith("CommandHandler")
            .Should().BeSealed()
            .Check(ProductionArchitecture);
    }

    [Fact]
    public void PublicResponseContracts_ShouldNotBeEntityFrameworkEntities()
    {
        var entityNamespace = typeof(ImportDbContext).Namespace + ".Entities";
        var contracts = Types().That()
            .ResideInAssembly(ApplicationAssembly)
            .And().HaveNameEndingWith("Contract");

        contracts.Should()
            .NotResideInNamespace(entityNamespace)
            .Check(ProductionArchitecture);

        var publicContracts = ApplicationAssembly.GetExportedTypes()
            .Where(t => t.Name.EndsWith("Contract", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(publicContracts);
        Assert.All(publicContracts, t => Assert.NotEqual(entityNamespace, t.Namespace, StringComparer.Ordinal));
    }

    [Fact]
    public void InvalidArchitectureFixture_ShouldFailRule()
    {
        var testArchitecture = new ArchLoader().LoadAssemblies(
            typeof(CleanArchitectureTests).Assembly,
            InfrastructureAssembly).Build();

        var invalidFixtureDomain = Types().That()
            .HaveFullName(typeof(InvalidDomainViolatingFixture).FullName)
            .As("Invalid Domain Fixture");

        var rule = Types().That().Are(invalidFixtureDomain)
            .Should().NotDependOnAny(
                Types().That().ResideInAssembly(InfrastructureAssembly));

        Assert.ThrowsAny<Exception>(() => rule.Check(testArchitecture));
    }

    private static bool HasCycle(
        string node,
        Dictionary<string, List<string>> graph,
        HashSet<string> visiting,
        HashSet<string> visited)
    {
        if (visited.Contains(node))
        {
            return false;
        }

        if (!visiting.Add(node))
        {
            return true;
        }

        foreach (var dep in graph[node])
        {
            if (HasCycle(dep, graph, visiting, visited))
            {
                return true;
            }
        }

        visiting.Remove(node);
        visited.Add(node);
        return false;
    }
}
