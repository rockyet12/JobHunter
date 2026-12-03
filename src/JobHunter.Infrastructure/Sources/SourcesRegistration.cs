using JobHunter.Application;
using JobHunter.Infrastructure.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace JobHunter.Infrastructure;

/// <summary>
/// Registro DI de las fuentes de empleo (extensión del Agente A).
///
/// Cada fuente se registra como <see cref="IJobSource"/> sólo si su flag <c>IncludeX</c> está activo y
/// comparte un único <see cref="JobSourceHttp"/> por tipo (cliente HTTP reutilizado + rate limiter propio).
/// El <c>ILogger&lt;T&gt;</c> se resuelve del contenedor y, si no hay logging registrado, la fuente cae a
/// <c>NullLogger</c> en vez de fallar al construir.
/// </summary>
public static class SourcesRegistration
{
    /// <summary>Marca para que <c>AddJobSources</c> sea idempotente (llamarlo dos veces no duplica fuentes).</summary>
    private sealed class JobSourcesMarker;

    public static IServiceCollection AddJobSources(this IServiceCollection services, JobSourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        options ??= new JobSourceOptions();

        if (services.Any(d => d.ServiceType == typeof(JobSourcesMarker)))
            return services; // ya registradas

        services.AddSingleton<JobSourcesMarker>();
        services.TryAddSingleton(options);

        if (options.IncludeRemotive)
            services.AddSingleton<IJobSource>(sp =>
                new RemotiveSource(options, sp.GetService<ILogger<RemotiveSource>>()));

        if (options.IncludeJobicy)
            services.AddSingleton<IJobSource>(sp =>
                new JobicySource(options, sp.GetService<ILogger<JobicySource>>()));

        if (options.IncludeArbeitnow)
            services.AddSingleton<IJobSource>(sp =>
                new ArbeitnowSource(options, sp.GetService<ILogger<ArbeitnowSource>>()));

        if (options.IncludeHimalayas)
            services.AddSingleton<IJobSource>(sp =>
                new HimalayasSource(options, sp.GetService<ILogger<HimalayasSource>>()));

        if (options.IncludeRemoteOk)
            services.AddSingleton<IJobSource>(sp =>
                new RemoteOkSource(options, sp.GetService<ILogger<RemoteOkSource>>()));

        if (options.IncludeGreenhouse)
            services.AddSingleton<IJobSource>(sp =>
                new GreenhouseSource(options, sp.GetService<ILogger<GreenhouseSource>>()));

        if (options.IncludeAshby)
            services.AddSingleton<IJobSource>(sp =>
                new AshbySource(options, sp.GetService<ILogger<AshbySource>>()));

        return services;
    }

    /// <summary>Nombres de las fuentes que se registrarían con estas opciones (para <c>/api/health</c>).</summary>
    public static IReadOnlyList<string> EnabledSourceNames(JobSourceOptions options)
    {
        var options2 = options ?? new JobSourceOptions();
        var names = new List<string>(7);
        if (options2.IncludeRemotive) names.Add("Remotive");
        if (options2.IncludeJobicy) names.Add("Jobicy");
        if (options2.IncludeArbeitnow) names.Add("Arbeitnow");
        if (options2.IncludeHimalayas) names.Add("Himalayas");
        if (options2.IncludeRemoteOk) names.Add("RemoteOK");
        if (options2.IncludeGreenhouse) names.Add("Greenhouse");
        if (options2.IncludeAshby) names.Add("Ashby");
        return names;
    }
}
