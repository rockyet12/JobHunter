using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Sources;

namespace JobHunter.Tests.Sources;

/// <summary>
/// Helpers compartidos: lectura de fixtures locales (nunca red) y construcción de las fuentes.
/// Los tests ejercitan el parser puro de cada fuente (<c>Parse</c>) más el clasificador real.
/// </summary>
internal static class Fixture
{
    private static readonly string FixturesRoot = Path.Combine(AppContext.BaseDirectory, "fixtures");

    public static string PathOf(string fileName) => Path.Combine(FixturesRoot, fileName);

    public static JsonDocument Load(string fileName)
    {
        var path = PathOf(fileName);
        Assert.True(File.Exists(path), $"Falta el fixture '{fileName}' en {FixturesRoot}.");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    public static JobSourceOptions Options(Action<JobSourceOptions>? configure = null)
    {
        var options = new JobSourceOptions();
        configure?.Invoke(options);
        return options;
    }

    public static HttpClient UnusedHttpClient() =>
        new() { Timeout = TimeSpan.FromMilliseconds(1) };

    public static IReadOnlyList<JobPosting> ParseRemotive(string fixture)
    {
        using var doc = Load(fixture);
        return new RemotiveSource(Options()).Parse(doc.RootElement);
    }

    public static IReadOnlyList<JobPosting> ParseJobicy(string fixture)
    {
        using var doc = Load(fixture);
        return new JobicySource(Options()).Parse(doc.RootElement);
    }

    public static IReadOnlyList<JobPosting> ParseArbeitnow(string fixture)
    {
        using var doc = Load(fixture);
        return new ArbeitnowSource(Options()).Parse(doc.RootElement);
    }

    public static (IReadOnlyList<JobPosting> Jobs, int DiscardedOnSite) ParseArbeitnowWithStats(string fixture)
    {
        using var doc = Load(fixture);
        return new ArbeitnowSource(Options()).ParseWithStats(doc.RootElement);
    }

    public static IReadOnlyList<JobPosting> ParseHimalayas(string fixture)
    {
        using var doc = Load(fixture);
        return new HimalayasSource(Options()).Parse(doc.RootElement);
    }

    public static IReadOnlyList<JobPosting> ParseRemoteOk(string fixture)
    {
        using var doc = Load(fixture);
        return new RemoteOkSource(Options()).Parse(doc.RootElement);
    }

    public static IReadOnlyList<JobPosting> ParseGreenhouse(string fixture)
    {
        using var doc = Load(fixture);
        return new GreenhouseSource(Options()).Parse(doc.RootElement);
    }

    public static IReadOnlyList<JobPosting> ParseAshby(string fixture)
    {
        using var doc = Load(fixture);
        return new AshbySource(Options()).Parse(doc.RootElement);
    }
}
