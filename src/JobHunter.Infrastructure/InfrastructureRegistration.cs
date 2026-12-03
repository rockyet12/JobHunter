using JobHunter.Application;
using JobHunter.Infrastructure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobHunter.Infrastructure;

/// <summary>
/// Punto de entrada único de la infraestructura: registra el núcleo propio (perfil, scoring, SQLite,
/// reportes, SearchRunner) y las fuentes HTTP del Agente A.
/// </summary>
public static class InfrastructureRegistration
{
    /// <summary>Sección de configuración de las fuentes.</summary>
    public const string SourcesSectionName = "Sources";

    /// <summary>Nombre alternativo que usa la Web (<c>JobSources</c>).</summary>
    public const string LegacySourcesSectionName = "JobSources";

    /// <summary>Registra todo con las opciones de fuentes ya resueltas por el llamador.</summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        JobSourceOptions options,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        options ??= new JobSourceOptions();

        services.AddJobHunterCore(configuration);

#if JOBHUNTER_SOURCES_AVAILABLE
        // Registro del Agente A: Infrastructure/Sources/SourcesRegistration.cs.
        services.AddJobSources(options);
#else
        // Sources/SourcesRegistration.cs todavía no está en el árbol. La constante la define
        // JobHunter.Infrastructure.csproj en cuanto el archivo aparece, así que este bloque
        // desaparece solo, sin tocar nada más.
#endif

        return services;
    }

    /// <summary>
    /// Registra todo leyendo las opciones de fuentes de la sección <c>Sources</c>
    /// (o <c>JobSources</c> si aquella no existe).
    /// </summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        return services.AddInfrastructure(ReadSourceOptions(configuration), configuration);
    }

    /// <summary>Enlaza <see cref="JobSourceOptions"/> desde la configuración.</summary>
    public static JobSourceOptions ReadSourceOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = ConfigBinding.ResolveSection(configuration, SourcesSectionName, LegacySourcesSectionName);
        var options = new JobSourceOptions();
        if (!section.Exists()) return options;

        options.IncludeRemotive = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeRemotive), options.IncludeRemotive);
        options.IncludeJobicy = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeJobicy), options.IncludeJobicy);
        options.IncludeArbeitnow = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeArbeitnow), options.IncludeArbeitnow);
        options.IncludeHimalayas = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeHimalayas), options.IncludeHimalayas);
        options.IncludeRemoteOk = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeRemoteOk), options.IncludeRemoteOk);
        options.IncludeGreenhouse = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeGreenhouse), options.IncludeGreenhouse);
        options.IncludeAshby = ConfigBinding.ReadBool(section, nameof(JobSourceOptions.IncludeAshby), options.IncludeAshby);

        var greenhouseBoards = ConfigBinding.ReadStringArray(section, nameof(JobSourceOptions.GreenhouseBoards));
        if (greenhouseBoards.Count > 0) options.GreenhouseBoards = greenhouseBoards;

        var ashbyBoards = ConfigBinding.ReadStringArray(section, nameof(JobSourceOptions.AshbyBoards));
        if (ashbyBoards.Count > 0) options.AshbyBoards = ashbyBoards;

        var maxPerSource = ConfigBinding.ReadInt(section, nameof(JobSourceOptions.MaxPerSource), options.MaxPerSource);
        options.MaxPerSource = maxPerSource is >= 1 and <= 1_000 ? maxPerSource : options.MaxPerSource;

        var userAgent = ConfigBinding.ReadString(section, nameof(JobSourceOptions.UserAgent));
        if (userAgent is not null) options.UserAgent = userAgent;

        return options;
    }
}
