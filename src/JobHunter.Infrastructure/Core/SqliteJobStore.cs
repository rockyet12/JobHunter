using System.Text.Json;
using JobHunter.Application;
using JobHunter.Domain;
using Microsoft.Data.Sqlite;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Persistencia SQLite de los avisos. Sin EF Core: Microsoft.Data.Sqlite directo, una conexión corta
/// por operación, WAL y <c>busy_timeout</c> para convivir con lecturas concurrentes.
/// <c>UpsertAsync</c> es idempotente por <c>id</c> y devuelve la cantidad de filas afectadas.
/// </summary>
public sealed class SqliteJobStore : IJobStore
{
    private const string RegionsSeparator = "\u0001";
    private const int BusyTimeoutMilliseconds = 5_000;

    private static readonly JsonSerializerOptions RegionsJson = new() { WriteIndented = false };

    private readonly string _connectionString;

    public SqliteJobStore()
        : this(null)
    {
    }

    /// <param name="databasePath">Ruta del archivo .db; por defecto <c>RepoPaths.DbFile</c>.</param>
    public SqliteJobStore(string? databasePath)
    {
        var path = string.IsNullOrWhiteSpace(databasePath)
            ? RepoPaths.DbFile
            : Path.GetFullPath(databasePath);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        DatabasePath = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = BusyTimeoutMilliseconds / 1_000
        }.ToString();
    }

    /// <summary>Ruta del archivo de base de datos en uso.</summary>
    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CreateJobsTableSql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await using var index = connection.CreateCommand();
        index.CommandText = """
            CREATE INDEX IF NOT EXISTS ix_jobs_published_at ON jobs (published_at DESC);
            """;
        await index.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> UpsertAsync(IEnumerable<JobPosting> jobs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        var materialized = jobs.Where(j => j is not null).ToList();
        if (materialized.Count == 0) return 0;

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        var affected = 0;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = UpsertSql;

        var parameters = new[]
        {
            command.Parameters.Add("$id", SqliteType.Text),
            command.Parameters.Add("$source", SqliteType.Text),
            command.Parameters.Add("$external_id", SqliteType.Text),
            command.Parameters.Add("$title", SqliteType.Text),
            command.Parameters.Add("$company", SqliteType.Text),
            command.Parameters.Add("$url", SqliteType.Text),
            command.Parameters.Add("$description_text", SqliteType.Text),
            command.Parameters.Add("$location_restriction", SqliteType.Text),
            command.Parameters.Add("$is_remote", SqliteType.Integer),
            command.Parameters.Add("$remote_scope", SqliteType.Text),
            command.Parameters.Add("$region", SqliteType.Text),
            command.Parameters.Add("$seniority", SqliteType.Text),
            command.Parameters.Add("$tags", SqliteType.Text),
            command.Parameters.Add("$salary_min", SqliteType.Real),
            command.Parameters.Add("$salary_max", SqliteType.Real),
            command.Parameters.Add("$salary_currency", SqliteType.Text),
            command.Parameters.Add("$salary_period", SqliteType.Text),
            command.Parameters.Add("$employment_type", SqliteType.Text),
            command.Parameters.Add("$published_at", SqliteType.Text),
            command.Parameters.Add("$fetched_at", SqliteType.Text),
            command.Parameters.Add("$updated_at", SqliteType.Text)
        };

        var now = DateTimeOffset.UtcNow;

        foreach (var job in materialized)
        {
            parameters[0].Value = job.Id;
            parameters[1].Value = job.Source;
            parameters[2].Value = job.ExternalId;
            parameters[3].Value = job.Title;
            parameters[4].Value = job.Company;
            parameters[5].Value = job.Url;
            parameters[6].Value = (object?)job.DescriptionText ?? DBNull.Value;
            parameters[7].Value = (object?)job.LocationRestriction ?? DBNull.Value;
            parameters[8].Value = job.IsRemote ? 1 : 0;
            parameters[9].Value = job.RemoteScope.ToString();
            parameters[10].Value = SerializeRegions(job.Regions);
            parameters[11].Value = job.Seniority.ToString();
            parameters[12].Value = SerializeTags(job.Tags);
            parameters[13].Value = job.SalaryMin is null ? DBNull.Value : (double)job.SalaryMin.Value;
            parameters[14].Value = job.SalaryMax is null ? DBNull.Value : (double)job.SalaryMax.Value;
            parameters[15].Value = (object?)job.SalaryCurrency ?? DBNull.Value;
            parameters[16].Value = (object?)job.SalaryPeriod ?? DBNull.Value;
            parameters[17].Value = (object?)job.EmploymentType ?? DBNull.Value;
            parameters[18].Value = FormatTimestamp(Optional(job.PublishedAt));
            parameters[19].Value = FormatTimestamp(Optional(job.FetchedAt) ?? now);
            parameters[20].Value = FormatTimestamp(now);

            affected += await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return affected;
    }

    public async Task<IReadOnlyList<JobPosting>> GetRecentAsync(int limit = 500, CancellationToken ct = default)
    {
        var take = limit <= 0 ? 500 : limit;

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, source, external_id, title, company, url, description_text, location_restriction,
                   is_remote, remote_scope, region, seniority, tags,
                   salary_min, salary_max, salary_currency, salary_period, employment_type,
                   published_at, fetched_at
            FROM jobs
            ORDER BY published_at IS NULL, published_at DESC, updated_at DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", take);

        var jobs = new List<JobPosting>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            jobs.Add(new JobPosting
            {
                Id = reader.GetString(0),
                Source = reader.GetString(1),
                ExternalId = reader.GetString(2),
                Title = reader.GetString(3),
                Company = reader.GetString(4),
                Url = reader.GetString(5),
                DescriptionText = reader.IsDBNull(6) ? null : reader.GetString(6),
                LocationRestriction = reader.IsDBNull(7) ? null : reader.GetString(7),
                IsRemote = reader.GetInt64(8) != 0,
                RemoteScope = ParseEnum(reader.GetString(9), RemoteScope.Unknown),
                Regions = DeserializeRegions(reader.IsDBNull(10) ? null : reader.GetString(10)),
                Seniority = ParseEnum(reader.GetString(11), SeniorityLevel.Unknown),
                Tags = DeserializeTags(reader.IsDBNull(12) ? null : reader.GetString(12)),
                SalaryMin = reader.IsDBNull(13) ? null : (decimal)reader.GetDouble(13),
                SalaryMax = reader.IsDBNull(14) ? null : (decimal)reader.GetDouble(14),
                SalaryCurrency = reader.IsDBNull(15) ? null : reader.GetString(15),
                SalaryPeriod = reader.IsDBNull(16) ? null : reader.GetString(16),
                EmploymentType = reader.IsDBNull(17) ? null : reader.GetString(17),
                PublishedAt = ParseTimestamp(reader.IsDBNull(18) ? null : reader.GetString(18)),
                FetchedAt = ParseTimestamp(reader.IsDBNull(19) ? null : reader.GetString(19))
            });
        }

        return jobs;
    }

    // ---------------------------------------------------------------- helpers

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        foreach (var pragmaSql in new[]
                 {
                     "PRAGMA journal_mode=WAL;",
                     $"PRAGMA busy_timeout={BusyTimeoutMilliseconds};",
                     "PRAGMA synchronous=NORMAL;"
                 })
        {
            await using var pragma = connection.CreateCommand();
            pragma.CommandText = pragmaSql;
            await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return connection;
    }

    private static DateTimeOffset? Optional(DateTimeOffset value) => value == default ? null : value;

    private static object FormatTimestamp(DateTimeOffset? value) =>
        value is null ? DBNull.Value : value.Value.ToUniversalTime().ToString("O");

    private static DateTimeOffset ParseTimestamp(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? default
            : DateTimeOffset.TryParse(
                text,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var parsed)
                ? parsed
                : default;

    /// <summary>Las regiones se guardan como JSON array (<c>["Worldwide","LATAM"]</c>).</summary>
    public static string SerializeRegions(IReadOnlyList<string> regions) =>
        JsonSerializer.Serialize(regions?.ToArray() ?? [], RegionsJson);

    public static IReadOnlyList<string> DeserializeRegions(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        if (text.TrimStart().StartsWith('['))
        {
            try
            {
                return JsonSerializer.Deserialize<string[]>(text, RegionsJson) ?? [];
            }
            catch (JsonException)
            {
                // Dato corrupto: no rompe la lectura del resto de la fila.
                return [];
            }
        }

        // Compatibilidad con filas antiguas: lista separada por \u0001.
        return text.Contains(RegionsSeparator, StringComparison.Ordinal) ? SplitSeparated(text) : [];
    }

    /// <summary>Los tags se guardan separados por <c>\u0001</c> (no tienen comas ni JSON en medio).</summary>
    public static string SerializeTags(IReadOnlyList<string> tags) =>
        tags is null || tags.Count == 0
            ? string.Empty
            : string.Join(RegionsSeparator, tags.Where(t => !string.IsNullOrWhiteSpace(t)));

    public static IReadOnlyList<string> DeserializeTags(string? text) => SplitSeparated(text);

    private static IReadOnlyList<string> SplitSeparated(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(RegionsSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static TEnum ParseEnum<TEnum>(string? text, TEnum fallback) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed) ? parsed : fallback;

    private const string CreateJobsTableSql = """
        CREATE TABLE IF NOT EXISTS jobs (
            id TEXT PRIMARY KEY,
            source TEXT NOT NULL,
            external_id TEXT NOT NULL,
            title TEXT NOT NULL,
            company TEXT NOT NULL,
            url TEXT NOT NULL,
            description_text TEXT NULL,
            location_restriction TEXT NULL,
            is_remote INTEGER NOT NULL DEFAULT 0,
            remote_scope TEXT NULL,
            region TEXT NULL,
            seniority TEXT NULL,
            tags TEXT NULL,
            salary_min REAL NULL,
            salary_max REAL NULL,
            salary_currency TEXT NULL,
            salary_period TEXT NULL,
            employment_type TEXT NULL,
            published_at TEXT NULL,
            fetched_at TEXT NULL,
            updated_at TEXT NOT NULL
        );
        """;

    private const string UpsertSql = """
        INSERT INTO jobs (
            id, source, external_id, title, company, url, description_text, location_restriction,
            is_remote, remote_scope, region, seniority, tags,
            salary_min, salary_max, salary_currency, salary_period, employment_type,
            published_at, fetched_at, updated_at)
        VALUES (
            $id, $source, $external_id, $title, $company, $url, $description_text, $location_restriction,
            $is_remote, $remote_scope, $region, $seniority, $tags,
            $salary_min, $salary_max, $salary_currency, $salary_period, $employment_type,
            $published_at, $fetched_at, $updated_at)
        ON CONFLICT(id) DO UPDATE SET
            source = excluded.source,
            external_id = excluded.external_id,
            title = excluded.title,
            company = excluded.company,
            url = excluded.url,
            description_text = excluded.description_text,
            location_restriction = excluded.location_restriction,
            is_remote = excluded.is_remote,
            remote_scope = excluded.remote_scope,
            region = excluded.region,
            seniority = excluded.seniority,
            tags = excluded.tags,
            salary_min = excluded.salary_min,
            salary_max = excluded.salary_max,
            salary_currency = excluded.salary_currency,
            salary_period = excluded.salary_period,
            employment_type = excluded.employment_type,
            published_at = excluded.published_at,
            fetched_at = excluded.fetched_at,
            updated_at = excluded.updated_at;
        """;
}
