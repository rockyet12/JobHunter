using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Tests.Web.Support;
using JobHunter.Web.Composition;
using JobHunter.Web.Endpoints;
using JobHunter.Web.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace JobHunter.Tests.Web.Support;

/// <summary>
/// Host de test propio. Reemplaza TODOS los contratos por fakes, así la suite no depende de
/// que las implementaciones de infraestructura estén listas ni de la red.
/// Cada instancia usa un directorio de datos temporal aislado.
/// </summary>
public class TestAppFactory : WebApplicationFactory<Program>
{
    private readonly CandidateProfile? _profile;
    private readonly Func<IReadOnlyList<JobPosting>> _jobs;
    private readonly bool _withFailingSource;
    private readonly bool _withBrokenStore;
    private readonly bool _withBrokenProfile;

    public TestAppFactory(
        CandidateProfile? profile = null,
        Func<IReadOnlyList<JobPosting>>? jobs = null,
        bool profileProvided = false,
        bool withFailingSource = false,
        bool withBrokenStore = false,
        bool withBrokenProfile = false)
    {
        _profile = profileProvided ? profile : profile ?? Fakes.Profile();
        _jobs = jobs ?? (() => [Fakes.Job("1"), Fakes.Job("2"), Fakes.Job("3", salaryMin: 3000, salaryMax: 5000)]);
        _withFailingSource = withFailingSource;
        _withBrokenStore = withBrokenStore;
        _withBrokenProfile = withBrokenProfile;

        DataDirectory = Path.Combine(
            Path.GetTempPath(),
            "jobhunter-tests-web",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(ReportsDirectory);

        // El almacén real resolvería su ruta por env var; acá aislamos todo en un temp dir.
        Environment.SetEnvironmentVariable(RepoLocations.DataDirEnvVar, DataDirectory);
    }

    /// <summary>Raíz de datos temporal del host de test.</summary>
    public string DataDirectory { get; }

    /// <summary>Directorio donde el servidor escribe los reportes.</summary>
    public string ReportsDirectory => Path.Combine(DataDirectory, "reports");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);
        builder.UseContentRoot(ResolveContentRoot());

        builder.ConfigureTestServices(services =>
        {
            // Estado estático entre hosts: se limpia para no contaminar otros tests.
            StoreAvailability.Clear();

            // --- fuentes ---------------------------------------------------
            services.RemoveAll<IJobSource>();
            services.AddSingleton<IJobSource>(new FakeJobSource("RemotiveFake", _jobs));
            if (_withFailingSource)
                services.AddSingleton<IJobSource>(new FailingJobSource());

            // --- perfil / scoring ------------------------------------------
            services.RemoveAll<IProfileProvider>();
            if (_withBrokenProfile)
                services.AddSingleton<IProfileProvider>(new BrokenProfileProvider());
            else
                services.AddSingleton<IProfileProvider>(new FakeProfileProvider(_profile));

            services.RemoveAll<IMatchScorer>();
            services.AddSingleton<IMatchScorer, FakeMatchScorer>();

            // --- almacén ---------------------------------------------------
            services.RemoveAll<IJobStore>();
            if (_withBrokenStore)
            {
                services.AddSingleton<IJobStore, BrokenJobStore>();
            }
            else
            {
                var store = new FakeJobStore();
                store.Seed(_jobs().ToArray());
                services.AddSingleton<IJobStore>(store);
            }

            // --- opciones de búsqueda / runner ----------------------------
            services.RemoveAll<SearchOptions>();
            services.AddSingleton(new SearchOptions
            {
                MinScore = 45,
                MaxResults = 40,
                RemoteOnly = true,
                RequiredRegions = ["Worldwide", "LATAM"]
            });

            services.RemoveAll<SearchRunnerFactory>();
            services.AddSingleton(sp => new SearchRunnerFactory(sp, sp.GetRequiredService<SearchOptions>()));

            // --- reportes --------------------------------------------------
            // Se dejan los writers de la Web (LocalReportWriters) para probar el
            // camino independiente de la infraestructura.
            services.RemoveAll<IReportWriter>();

            services.RemoveAll<ReportStorage>();
            services.AddSingleton(new ReportStorage(ReportsDirectory));
        });
    }

    /// <summary>
    /// Encuentra <c>src/JobHunter.Web</c> aunque el binario viva fuera del repo
    /// (por ejemplo con <c>--artifacts-path</c>): primero sube desde el binario, y si no
    /// aparece usa la ruta de este archivo fuente, que siempre está dentro del repo.
    /// </summary>
    private static string ResolveContentRoot()
    {
        foreach (var start in CandidateRoots())
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "src", "JobHunter.Web");
                if (Directory.Exists(candidate))
                    return candidate;

                dir = dir.Parent;
            }
        }

        throw new DirectoryNotFoundException(
            "No se encontró src/JobHunter.Web desde " + AppContext.BaseDirectory);
    }

    /// <summary>Puntos de partida para buscar el repo, del más al menos específico.</summary>
    private static IEnumerable<string> CandidateRoots()
    {
        yield return AppContext.BaseDirectory;
        yield return SourceDirectory();
        yield return Directory.GetCurrentDirectory();
    }

    /// <summary>Carpeta del código fuente de este archivo (capturada en tiempo de compilación).</summary>
    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        string.IsNullOrEmpty(path) ? AppContext.BaseDirectory : Path.GetDirectoryName(path)!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
            return;

        try
        {
            if (Directory.Exists(DataDirectory))
                Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Un temp dir que queda no rompe la suite.
        }
    }
}
