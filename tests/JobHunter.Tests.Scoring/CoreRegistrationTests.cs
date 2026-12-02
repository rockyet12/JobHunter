using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>Registro DI: el núcleo queda completo y los tres writers conviven como multi-registro.</summary>
public sealed class CoreRegistrationTests
{
    private static IConfiguration Configuration(IDictionary<string, string?>? values = null) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values ?? new Dictionary<string, string?>())
            .Build();

    [Fact]
    public void AddJobHunterCore_RegistersEveryCoreService()
    {
        using var provider = Build(Configuration());

        Assert.IsType<Infrastructure.Core.EnrichedProfileProvider>(provider.GetRequiredService<IProfileProvider>());
        Assert.IsType<Infrastructure.Core.JsonProfileProvider>(provider.GetRequiredService<JsonProfileProvider>());
        Assert.IsType<Infrastructure.Core.MatchScorer>(provider.GetRequiredService<IMatchScorer>());
        Assert.IsType<Infrastructure.Core.SqliteJobStore>(provider.GetRequiredService<IJobStore>());
        Assert.NotNull(provider.GetRequiredService<SearchRunner>());
    }

    [Fact]
    public void AddJobHunterCore_RegistersThreeReportWriters()
    {
        using var provider = Build(Configuration());

        var writers = provider.GetServices<IReportWriter>().ToList();

        Assert.Equal(3, writers.Count);
        Assert.Equal([".md", ".html", ".json"], writers.Select(w => w.Extension));
    }

    [Fact]
    public void AddJobHunterCore_IsIdempotent()
    {
        var services = new ServiceCollection();
        var configuration = Configuration();

        services.AddJobHunterCore(configuration);
        services.AddJobHunterCore(configuration);

        using var provider = services.BuildServiceProvider();

        Assert.Single(provider.GetServices<IReportWriter>(), w => w.Extension == ".md");
        Assert.Single(provider.GetServices<IProfileProvider>());
        Assert.Single(provider.GetServices<IMatchScorer>());
        Assert.Single(provider.GetServices<IJobStore>());
    }

    [Fact]
    public void SearchOptions_AreBoundFromTheSearchSection()
    {
        using var provider = Build(Configuration(new Dictionary<string, string?>
        {
            ["Search:MinScore"] = "60",
            ["Search:MaxResults"] = "25",
            ["Search:RequiredRegions:0"] = "Worldwide",
            ["Search:RequiredRegions:1"] = "Americas"
        }));

        var options = provider.GetRequiredService<SearchOptions>();

        Assert.Equal(60, options.MinScore);
        Assert.Equal(25, options.MaxResults);
        Assert.Equal(["Worldwide", "Americas"], options.RequiredRegions);
        Assert.True(options.RemoteOnly);
    }

    [Fact]
    public void SearchOptions_FallBackToSafeDefaults_AndForceRemoteOnly()
    {
        using var provider = Build(Configuration(new Dictionary<string, string?>
        {
            ["Search:MinScore"] = "500",
            ["Search:MaxResults"] = "-3",
            ["Search:RemoteOnly"] = "false"
        }));

        var options = provider.GetRequiredService<SearchOptions>();

        Assert.Equal(100, options.MinScore);
        Assert.Equal(50, options.MaxResults);
        Assert.True(options.RemoteOnly);
        Assert.NotEmpty(options.RequiredRegions);
    }

    [Fact]
    public void AddInfrastructure_ReadsTheSourcesSection()
    {
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["Sources:IncludeRemotive"] = "false",
            ["Sources:MaxPerSource"] = "42",
            ["Sources:UserAgent"] = "JobHunter-Test/1.0"
        });

        var options = InfrastructureRegistration.ReadSourceOptions(configuration);

        Assert.False(options.IncludeRemotive);
        Assert.True(options.IncludeJobicy);
        Assert.Equal(42, options.MaxPerSource);
        Assert.Equal("JobHunter-Test/1.0", options.UserAgent);
    }

    [Fact]
    public void AddInfrastructure_AcceptsTheLegacyJobSourcesSection()
    {
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["JobSources:MaxPerSource"] = "7"
        });

        var options = InfrastructureRegistration.ReadSourceOptions(configuration);

        Assert.Equal(7, options.MaxPerSource);
    }

    [Fact]
    public void ReadSourceOptions_WithoutAnySection_ReturnsTheDefaults()
    {
        var options = InfrastructureRegistration.ReadSourceOptions(Configuration());

        Assert.True(options.IncludeRemotive);
        Assert.Equal(120, options.MaxPerSource);
        Assert.False(string.IsNullOrWhiteSpace(options.UserAgent));
    }

    [Fact]
    public void AddInfrastructure_WithOptions_RegistersCore()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(new JobSourceOptions(), Configuration());

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IMatchScorer>());
        Assert.Equal(3, provider.GetServices<IReportWriter>().Count());
    }

    [Fact]
    public void AddInfrastructure_WithoutOptions_RegistersCore()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(Configuration());

        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IJobStore>());
        Assert.NotNull(provider.GetRequiredService<SearchRunner>());
    }

    private static ServiceProvider Build(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddJobHunterCore(configuration);
        return services.BuildServiceProvider();
    }
}
