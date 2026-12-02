using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Resolución de rutas: la variable de entorno manda, el override de tests manda sobre la variable
/// y la subida de directorios encuentra la raíz del repo desde <c>bin/</c>.
/// </summary>
[Collection(nameof(RepoPathsCollection))]
public sealed class RepoPathsTests : IDisposable
{
    private readonly string _tempRoot;

    public RepoPathsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "jobhunter-paths-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        RepoPaths.UseDataDirectory(null);
    }

    public void Dispose()
    {
        RepoPaths.UseDataDirectory(null);
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Un archivo bloqueado en Windows no debe hacer fallar el test.
        }
    }

    [Fact]
    public void FindRoot_WalksUpUntilTheSolutionFile()
    {
        var repo = Path.Combine(_tempRoot, "repo");
        var nested = Path.Combine(repo, "src", "JobHunter.Infrastructure", "bin", "Debug", "net10.0");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(repo, RepoPaths.SolutionFileName), "<Solution />");

        Assert.Equal(repo, RepoPaths.FindRoot(nested));
    }

    [Fact]
    public void FindRoot_ReturnsNull_WhenNoSolutionIsFound()
    {
        var orphan = Path.Combine(_tempRoot, "sin-slnx", "a", "b");
        Directory.CreateDirectory(orphan);

        Assert.Null(RepoPaths.FindRoot(orphan));
        Assert.Null(RepoPaths.FindRoot(null));
        Assert.Null(RepoPaths.FindRoot("   "));
    }

    [Fact]
    public void Data_UsesTheEnvironmentVariableAndCreatesTheDirectories()
    {
        var dataDir = Path.Combine(_tempRoot, "env-data");

        using var scope = new EnvironmentVariableScope(RepoPaths.DataDirectoryVariable, dataDir);
        RepoPaths.UseDataDirectory(null);
        RepoPaths.ResetCache();

        Assert.Equal(Path.GetFullPath(dataDir), RepoPaths.Data);
        Assert.True(Directory.Exists(dataDir));
        Assert.Equal(Path.Combine(Path.GetFullPath(dataDir), "reports"), RepoPaths.Reports);
        Assert.True(Directory.Exists(RepoPaths.Reports));
        Assert.Equal(Path.Combine(Path.GetFullPath(dataDir), "jobs.db"), RepoPaths.DbFile);
        Assert.EndsWith("jobs.db", RepoPaths.DbFile, StringComparison.Ordinal);
    }

    [Fact]
    public void UseDataDirectory_OverridesTheEnvironmentVariable()
    {
        var envDir = Path.Combine(_tempRoot, "env");
        var overrideDir = Path.Combine(_tempRoot, "override");

        using var scope = new EnvironmentVariableScope(RepoPaths.DataDirectoryVariable, envDir);
        RepoPaths.ResetCache();
        RepoPaths.UseDataDirectory(overrideDir);

        Assert.Equal(Path.GetFullPath(overrideDir), RepoPaths.Data);
        Assert.Equal(Path.Combine(Path.GetFullPath(overrideDir), "reports"), RepoPaths.Reports);
        Assert.True(Directory.Exists(Path.Combine(overrideDir, "reports")));
    }

    [Fact]
    public void UseDataDirectory_Null_RestoresTheDefaultResolution()
    {
        var envDir = Path.Combine(_tempRoot, "env-restore");

        using var scope = new EnvironmentVariableScope(RepoPaths.DataDirectoryVariable, envDir);
        RepoPaths.ResetCache();
        RepoPaths.UseDataDirectory(Path.Combine(_tempRoot, "override"));
        RepoPaths.UseDataDirectory(null);

        Assert.Equal(Path.GetFullPath(envDir), RepoPaths.Data);
    }

    [Fact]
    public void DefaultResolution_FindsTheRepositoryDataFolder()
    {
        using var scope = new EnvironmentVariableScope(RepoPaths.DataDirectoryVariable, null);
        RepoPaths.UseDataDirectory(null);

        // La raíz se ubica desde el archivo fuente del test, que siempre vive dentro del repo.
        var root = Build.RepoRoot();
        Assert.True(File.Exists(Path.Combine(root, RepoPaths.SolutionFileName)));

        var data = RepoPaths.Data;

        Assert.True(Directory.Exists(data));
        Assert.Equal("data", Path.GetFileName(data));

        // Si el proceso corre desde dentro del repo (caso normal de dotnet test), la carpeta
        // resuelta es exactamente <root>/data.
        if (RepoPaths.FindRoot(Directory.GetCurrentDirectory()) is not null)
            Assert.Equal(Path.Combine(root, "data"), data);
    }

    [Fact]
    public void DataAndReports_AreCreatedOnFirstAccess()
    {
        var dataDir = Path.Combine(_tempRoot, "nuevo", "data");
        RepoPaths.UseDataDirectory(dataDir);

        Assert.False(Directory.Exists(dataDir));

        _ = RepoPaths.Data;
        Assert.True(Directory.Exists(dataDir));

        _ = RepoPaths.Reports;
        Assert.True(Directory.Exists(Path.Combine(dataDir, "reports")));
    }
}

/// <summary>Serializa los tests que tocan variables de entorno y el estado global de <see cref="RepoPaths"/>.</summary>
[CollectionDefinition(nameof(RepoPathsCollection), DisableParallelization = true)]
public sealed class RepoPathsCollection;

/// <summary>Cambia una variable de entorno y la restaura al salir.</summary>
internal sealed class EnvironmentVariableScope : IDisposable
{
    private readonly string _name;
    private readonly string? _previous;

    public EnvironmentVariableScope(string name, string? value)
    {
        _name = name;
        _previous = Environment.GetEnvironmentVariable(name);

        if (value is null)
            Environment.SetEnvironmentVariable(name, null);
        else
            Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_name, _previous);
        RepoPaths.ResetCache();
    }
}
