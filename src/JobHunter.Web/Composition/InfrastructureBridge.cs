using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure;

namespace JobHunter.Web.Composition;

/// <summary>
/// Punto único donde la Web se engancha a la infraestructura.
///
/// Contrato de coordinación (AGENTS.md): <c>AddInfrastructure(IServiceCollection,
/// JobSourceOptions, IConfiguration)</c> lo aporta el Agente B y llama internamente a
/// <c>AddJobSources</c> del Agente A, que registra las fuentes HTTP.
///
/// Los servicios de reserva (<see cref="ServiceFallbacks"/>) se registran con <c>TryAdd</c>:
/// no reemplazan nada de la infraestructura real y sólo cubren registros que falten, para que
/// la Web nunca quede sin arrancar.
/// </summary>
public static class InfrastructureBridge
{
    private static readonly List<string> Log = [];

    /// <summary>Mensajes de diagnóstico del registro (se vuelcan al log de arranque).</summary>
    public static IReadOnlyList<string> Diagnostics => Log;

    public static void Register(
        IServiceCollection services,
        JobSourceOptions sourceOptions,
        IConfiguration configuration)
    {
        Log.Clear();

        try
        {
            services.AddInfrastructure(sourceOptions, configuration);
            Log.Add("AddInfrastructure ejecutado (núcleo de Agente B + fuentes de Agente A).");
        }
        catch (Exception ex)
        {
            // Un fallo de registro no debe impedir que la app levante y reporte el problema.
            Log.Add($"AddInfrastructure falló: {ex.GetType().Name} — {ex.Message}");
        }

        ServiceFallbacks.Register(services, configuration, sourceOptions, Log);
    }

    /// <summary>
    /// Inicializa el almacén de forma tolerante a fallos: si falla, se registra el error y la
    /// aplicación sigue levantada (los endpoints de lectura devolverán 503 con el detalle).
    /// </summary>
    public static async Task InitializeStoreAsync(IServiceProvider services, ILogger logger)
    {
        IJobStore? store;
        try
        {
            store = services.GetService<IJobStore>();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo resolver IJobStore; se continúa sin almacén.");
            StoreAvailability.Record(ex, logger);
            return;
        }

        if (store is null)
        {
            logger.LogWarning("No hay IJobStore registrado: /api/jobs devolverá 503.");
            StoreAvailability.Record(new InvalidOperationException("IJobStore no registrado."), logger);
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await store.InitializeAsync(timeout.Token);
            logger.LogInformation("IJobStore inicializado correctamente con {Type}.", store.GetType().Name);
        }
        catch (Exception ex)
        {
            // Regla del proyecto: el arranque no se cae por un almacén roto.
            logger.LogError(ex, "Falló IJobStore.InitializeAsync; se continúa y /api/jobs devolverá 503.");
            StoreAvailability.Record(ex, logger);
        }
    }
}

/// <summary>Estado del almacén para poder responder 503 con un mensaje honesto.</summary>
public static class StoreAvailability
{
    private static string? _failure;

    /// <summary>Error de inicialización del almacén, si lo hubo.</summary>
    public static string? Failure => _failure;

    public static void Record(Exception exception, ILogger logger)
    {
        _failure = $"{exception.GetType().Name}: {exception.Message}";
        logger.LogDebug("Estado del almacén registrado como no disponible: {Failure}", _failure);
    }

    public static void Clear() => _failure = null;
}
