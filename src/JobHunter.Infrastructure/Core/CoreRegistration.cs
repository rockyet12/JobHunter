using JobHunter.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Lectura manual de configuración (sin Microsoft.Extensions.Configuration.Binder):
/// mantiene la infraestructura liviana y con comportamiento explícito ante valores raros.
/// </summary>
public static class ConfigBinding
{
    public static bool ReadBool(IConfiguration section, string key, bool fallback) =>
        bool.TryParse(section[key], out var value) ? value : fallback;

    public static int ReadInt(IConfiguration section, string key, int fallback) =>
        int.TryParse(section[key], out var value) ? value : fallback;

    public static string? ReadString(IConfiguration section, string key)
    {
        var value = section[key];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Lee un array de strings; acepta tanto índices (<c>0,1,2</c>) como valores separados por coma.</summary>
    public static IReadOnlyList<string> ReadStringArray(IConfiguration section, string key)
    {
        var child = section.GetSection(key);
        var values = child.GetChildren()
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .ToList();

        if (values.Count > 0) return values;

        var inline = section[key];
        if (string.IsNullOrWhiteSpace(inline)) return [];

        return inline
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    /// <summary>Resuelve una sección por nombre, aceptando un nombre alternativo de compatibilidad.</summary>
    public static IConfigurationSection ResolveSection(IConfiguration configuration, string name, string? legacyName)
    {
        var section = configuration.GetSection(name);
        if (section.Exists()) return section;
        return legacyName is not null ? configuration.GetSection(legacyName) : section;
    }
}

/// <summary>
/// Registro de los servicios propios del núcleo: perfil, scoring, persistencia, reportes,
/// <see cref="SearchOptions"/> y el caso de uso <see cref="SearchRunner"/>.
/// Siempre con <c>TryAdd*</c>, así una app puede sobrescribir cualquier pieza sin pelear con el orden.
/// </summary>
public static class CoreRegistration
{
    /// <summary>Sección de configuración que alimenta <see cref="SearchOptions"/>.</summary>
    public const string SearchSectionName = "Search";

    public static IServiceCollection AddJobHunterCore(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Las carpetas data/ y data/reports/ se garantizan al arrancar.
        _ = RepoPaths.Data;
        _ = RepoPaths.Reports;

        services.TryAddSingleton<JsonProfileProvider>();
        services.TryAddSingleton<IProfileProvider>(sp => new EnrichedProfileProvider(
            sp.GetRequiredService<JsonProfileProvider>(),
            sp.GetServices<IProfileEnricher>()));
        services.TryAddSingleton<IMatchScorer>(_ => new MatchScorer());
        services.TryAddSingleton<IJobStore>(_ => new SqliteJobStore());

        // Multi-registro: un IReportWriter por formato.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportWriter, MarkdownReportWriter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportWriter, HtmlReportWriter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportWriter, JsonReportWriter>());

        // Evidencia externa: multi-registro, en el orden en que se aplican al perfil.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProfileEnricher, GitHubEnricher>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProfileEnricher, LinkedInEnricher>());

        services.TryAddSingleton(ReadSearchOptions(configuration));

        services.TryAddSingleton(sp => new SearchRunner(
            sp.GetServices<IJobSource>(),
            sp.GetRequiredService<IProfileProvider>(),
            sp.GetRequiredService<IMatchScorer>(),
            sp.GetRequiredService<SearchOptions>()));

        return services;
    }

    /// <summary>Enlaza <see cref="SearchOptions"/> desde la sección <c>Search</c> y sanea los valores.</summary>
    public static SearchOptions ReadSearchOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SearchSectionName);
        var options = new SearchOptions();

        if (section.Exists())
        {
            options.MinScore = ConfigBinding.ReadInt(section, nameof(SearchOptions.MinScore), options.MinScore);
            options.MaxResults = ConfigBinding.ReadInt(section, nameof(SearchOptions.MaxResults), options.MaxResults);
            options.RemoteOnly = ConfigBinding.ReadBool(section, nameof(SearchOptions.RemoteOnly), options.RemoteOnly);

            var regions = ConfigBinding.ReadStringArray(section, nameof(SearchOptions.RequiredRegions));
            if (regions.Count > 0) options.RequiredRegions = regions;
        }

        return Normalize(options);
    }

    /// <summary>Reglas de producto: puntaje 0–100, resultados positivos, regiones por defecto y sólo remotos.</summary>
    public static SearchOptions Normalize(SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.MinScore = Math.Clamp(options.MinScore, 0, 100);
        if (options.MaxResults <= 0) options.MaxResults = 50;
        options.MaxResults = Math.Clamp(options.MaxResults, 1, 500);
        if (options.RequiredRegions is null || options.RequiredRegions.Count == 0)
            options.RequiredRegions = ["Worldwide", "LATAM"];
        options.RemoteOnly = true; // sólo remotos, siempre

        return options;
    }
}
