using JobHunter.Domain;
using JobHunter.Infrastructure.Core;
using Microsoft.Data.Sqlite;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// Persistencia SQLite: roundtrip completo, idempotencia del upsert, regiones como JSON y orden
/// por fecha de publicación con NULLS LAST.
/// </summary>
public sealed class SqliteJobStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;

    public SqliteJobStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "jobhunter-sqlite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "jobs.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Archivos bloqueados en Windows: el test no falla por la limpieza.
        }
    }

    private SqliteJobStore NewStore() => new(_databasePath);

    [Fact]
    public async Task Upsert_ThenGet_RoundTripsEveryField()
    {
        var store = NewStore();
        await store.InitializeAsync();

        var job = new JobPosting
        {
            Id = "remotive-123",
            Source = "remotive",
            ExternalId = "123",
            Title = "Full Stack Developer (.NET + React)",
            Company = "Acme",
            Url = "https://example.test/jobs/123",
            DescriptionText = "C# .NET React TypeScript",
            LocationRestriction = "Worldwide",
            Regions = ["Worldwide", "LATAM"],
            IsRemote = true,
            RemoteScope = RemoteScope.Worldwide,
            Seniority = SeniorityLevel.Mid,
            Tags = ["dotnet", "react", "remote"],
            SalaryMin = 3000m,
            SalaryMax = 4500m,
            SalaryCurrency = "USD",
            SalaryPeriod = "month",
            EmploymentType = "full-time",
            PublishedAt = new DateTimeOffset(2026, 3, 10, 8, 30, 0, TimeSpan.Zero),
            FetchedAt = new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero)
        };

        var affected = await store.UpsertAsync([job]);
        Assert.Equal(1, affected);

        var loaded = await store.GetRecentAsync();
        var single = Assert.Single(loaded);

        Assert.Equal(job.Id, single.Id);
        Assert.Equal(job.Source, single.Source);
        Assert.Equal(job.ExternalId, single.ExternalId);
        Assert.Equal(job.Title, single.Title);
        Assert.Equal(job.Company, single.Company);
        Assert.Equal(job.Url, single.Url);
        Assert.Equal(job.DescriptionText, single.DescriptionText);
        Assert.Equal(job.LocationRestriction, single.LocationRestriction);
        Assert.True(single.IsRemote);
        Assert.Equal(RemoteScope.Worldwide, single.RemoteScope);
        Assert.Equal(SeniorityLevel.Mid, single.Seniority);
        Assert.Equal(job.Regions, single.Regions);
        Assert.Equal(job.Tags, single.Tags);
        Assert.Equal(job.SalaryMin, single.SalaryMin);
        Assert.Equal(job.SalaryMax, single.SalaryMax);
        Assert.Equal("USD", single.SalaryCurrency);
        Assert.Equal("month", single.SalaryPeriod);
        Assert.Equal("full-time", single.EmploymentType);
        Assert.Equal(job.PublishedAt, single.PublishedAt);
        Assert.Equal(job.FetchedAt, single.FetchedAt);
    }

    [Fact]
    public async Task Upsert_IsIdempotentBySameId()
    {
        var store = NewStore();
        await store.InitializeAsync();

        var original = BaseJob("dup-1", "Full Stack Developer", Build.Now.AddDays(-1));
        await store.UpsertAsync([original]);
        await store.UpsertAsync([original]);

        var loaded = await store.GetRecentAsync();
        Assert.Single(loaded);

        // Segundo upsert con el mismo id: actualiza, no duplica.
        var updated = BaseJob("dup-1", "Senior Full Stack Developer", Build.Now.AddDays(-1));
        await store.UpsertAsync([updated]);

        var afterUpdate = await store.GetRecentAsync();
        var single = Assert.Single(afterUpdate);
        Assert.Equal("Senior Full Stack Developer", single.Title);
    }

    [Fact]
    public async Task Upsert_ReturnsAffectedRowsForEveryJob()
    {
        var store = NewStore();
        await store.InitializeAsync();

        var jobs = Enumerable.Range(0, 5).Select(i => BaseJob($"job-{i}", $"Developer {i}", Build.Now.AddDays(-i)));

        var affected = await store.UpsertAsync(jobs);

        Assert.Equal(5, affected);
        Assert.Equal(5, (await store.GetRecentAsync()).Count);
    }

    [Fact]
    public async Task Upsert_EmptyInput_ReturnsZero()
    {
        var store = NewStore();
        await store.InitializeAsync();

        Assert.Equal(0, await store.UpsertAsync([]));
    }

    [Fact]
    public async Task Regions_AreStoredAsJsonArray()
    {
        var store = NewStore();
        await store.InitializeAsync();
        await store.UpsertAsync([BaseJob("regions-1", "Full Stack Developer", Build.Now.AddDays(-1))]);

        var raw = await ReadRawRegionAsync("regions-1");

        Assert.NotNull(raw);
        Assert.StartsWith("[", raw);
        Assert.Contains("\"Worldwide\"", raw);
        Assert.Contains("\"LATAM\"", raw);
    }

    [Fact]
    public void Regions_SerializationRoundTrips_WithoutJsonArraySyntaxLoss()
    {
        IReadOnlyList<string> regions = ["Worldwide", "LATAM", "Argentina"];

        var serialized = SqliteJobStore.SerializeRegions(regions);
        var restored = SqliteJobStore.DeserializeRegions(serialized);

        Assert.Equal(regions, restored);
        Assert.Empty(SqliteJobStore.DeserializeRegions(null));
        Assert.Empty(SqliteJobStore.DeserializeRegions("  "));
        Assert.Empty(SqliteJobStore.DeserializeRegions("no-es-json"));
    }

    [Fact]
    public async Task Tags_RoundTripAsSeparateList()
    {
        var store = NewStore();
        await store.InitializeAsync();

        var job = BaseJob("tags-1", "Full Stack Developer", Build.Now.AddDays(-2));
        await store.UpsertAsync([job]);

        var loaded = Assert.Single(await store.GetRecentAsync());
        Assert.Equal(["dotnet", "react", "remote"], loaded.Tags);
        Assert.Equal(3, loaded.Tags.Count);
    }

    [Fact]
    public async Task GetRecent_OrdersByPublishedAtDescending_WithNullsLast()
    {
        var store = NewStore();
        await store.InitializeAsync();

        var recent = BaseJob("a-recent", "Reciente", Build.Now.AddDays(-1));
        var older = BaseJob("b-older", "Viejo", Build.Now.AddDays(-40));
        var noDate = BaseJob("c-nodate", "Sin fecha", default);

        await store.UpsertAsync([noDate, older, recent]);

        var loaded = await store.GetRecentAsync();

        Assert.Equal(["a-recent", "b-older", "c-nodate"], loaded.Select(j => j.Id));
        Assert.Equal(default, loaded[^1].PublishedAt);
    }

    [Fact]
    public async Task GetRecent_HonoursTheLimit()
    {
        var store = NewStore();
        await store.InitializeAsync();

        await store.UpsertAsync(Enumerable.Range(0, 10)
            .Select(i => BaseJob($"limit-{i}", $"Developer {i}", Build.Now.AddDays(-i))));

        Assert.Equal(3, (await store.GetRecentAsync(3)).Count);
    }

    [Fact]
    public async Task GetRecent_OnEmptyDatabase_ReturnsEmptyList()
    {
        var store = NewStore();
        await store.InitializeAsync();

        Assert.Empty(await store.GetRecentAsync());
    }

    [Fact]
    public async Task InitializeAsync_IsIdempotent()
    {
        var store = NewStore();

        await store.InitializeAsync();
        await store.InitializeAsync();

        await store.UpsertAsync([BaseJob("idem", "Full Stack Developer", Build.Now)]);
        Assert.Single(await store.GetRecentAsync());
    }

    [Fact]
    public async Task MissingValues_StayNull_NeverInvented()
    {
        var store = NewStore();
        await store.InitializeAsync();

        var job = new JobPosting
        {
            Id = "sparse",
            Source = "test",
            ExternalId = "sparse",
            Title = "Developer",
            Company = "Acme",
            Url = "https://example.test/sparse",
            IsRemote = true,
            RemoteScope = RemoteScope.Latam,
            Seniority = SeniorityLevel.Unknown,
            PublishedAt = default,
            FetchedAt = Build.Now
        };

        await store.UpsertAsync([job]);
        var loaded = Assert.Single(await store.GetRecentAsync());

        Assert.Null(loaded.SalaryMin);
        Assert.Null(loaded.SalaryMax);
        Assert.Null(loaded.DescriptionText);
        Assert.Null(loaded.EmploymentType);
        Assert.Empty(loaded.Tags);
        Assert.Empty(loaded.Regions);
        Assert.Equal(default, loaded.PublishedAt);
        Assert.Equal("—", loaded.SalaryDisplay);
    }

    [Fact]
    public void Constructor_CreatesTheDirectoryOfTheDatabase()
    {
        var nested = Path.Combine(_directory, "sub", "deeper", "jobs.db");

        _ = new SqliteJobStore(nested);

        Assert.True(Directory.Exists(Path.GetDirectoryName(nested)));
    }

    private static JobPosting BaseJob(string id, string title, DateTimeOffset publishedAt) => new()
    {
        Id = id,
        Source = "test-source",
        ExternalId = id,
        Title = title,
        Company = "Acme",
        Url = $"https://example.test/{id}",
        DescriptionText = "C# .NET React",
        LocationRestriction = "Worldwide",
        Regions = ["Worldwide", "LATAM"],
        IsRemote = true,
        RemoteScope = RemoteScope.Worldwide,
        Seniority = SeniorityLevel.Mid,
        Tags = ["dotnet", "react", "remote"],
        SalaryMin = 1000m,
        SalaryMax = 2000m,
        SalaryCurrency = "USD",
        SalaryPeriod = "month",
        EmploymentType = "full-time",
        PublishedAt = publishedAt,
        FetchedAt = Build.Now
    };

    private async Task<string?> ReadRawRegionAsync(string id)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT region FROM jobs WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return (string?)await command.ExecuteScalarAsync();
    }
}
