using JobHunter.Domain;
using JobHunter.Infrastructure.Sources;

namespace JobHunter.Tests.Sources;

/// <summary>
/// Parser de Remotive con fixture real (respuesta de 2026-12-02, recortada).
/// </summary>
public class RemotiveSourceTests
{
    [Fact]
    public void ParsesEveryJobOfTheFeed()
    {
        var jobs = Fixture.ParseRemotive("remotive-jobs.json");

        Assert.Equal(5, jobs.Count);
        Assert.All(jobs, job =>
        {
            Assert.Equal("Remotive", job.Source);
            Assert.False(string.IsNullOrWhiteSpace(job.Id));
            Assert.False(string.IsNullOrWhiteSpace(job.ExternalId));
            Assert.False(string.IsNullOrWhiteSpace(job.Title));
            Assert.False(string.IsNullOrWhiteSpace(job.Company));
            Assert.StartsWith("https://", job.Url);
        });
    }

    [Fact]
    public void BuildsStableLowercaseIdForDeduplication()
    {
        var first = Fixture.ParseRemotive("remotive-jobs.json");
        var second = Fixture.ParseRemotive("remotive-jobs.json");

        Assert.Equal(first[0].Id, second[0].Id);
        Assert.Equal("remotive:2091165", first[0].Id);
        Assert.Equal(first[0].Id, first[0].Id.ToLowerInvariant());
    }

    [Fact]
    public void MapsRequiredFieldsFromRealPayload()
    {
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "2091165");

        Assert.Equal("Full-Stack Developer", job.Title);
        Assert.Equal("Fluence International, Inc.", job.Company);
        Assert.Equal("remotive:2091165", job.Id);
        Assert.Equal("https://remotive.com/remote-jobs/software-development/full-stack-developer-2091165", job.Url);
        Assert.Equal("contract", job.EmploymentType);
        Assert.Contains("react", job.Tags);
    }

    [Fact]
    public void ClassifiesFromCandidateRequiredLocationAndDescription()
    {
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "2091165");

        Assert.True(job.IsRemote);
        Assert.Equal(RemoteScope.Worldwide, job.RemoteScope);
        Assert.Contains("Worldwide", job.Regions);
        Assert.Contains("LATAM", job.Regions);
        Assert.Contains("fullstack", job.Tags);
    }

    [Fact]
    public void ParsesIsoPublicationDate()
    {
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "2091165");

        Assert.Equal(new DateTimeOffset(2026, 11, 29, 18, 56, 57, TimeSpan.Zero), job.PublishedAt);
    }

    [Fact]
    public void ParsesSalaryRangeFromFreeText()
    {
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "2091165");

        Assert.Equal(3500m, job.SalaryMin);
        Assert.Equal(5000m, job.SalaryMax);
        Assert.Equal("USD", job.SalaryCurrency);
        Assert.Equal("monthly", job.SalaryPeriod);
    }

    [Fact]
    public void EmptySalaryStringStaysNull()
    {
        // No inventar salario: Remotive devuelve "" cuando no lo publica.
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "999001");
        Assert.Null(job.SalaryMin);
        Assert.Null(job.SalaryMax);
    }

    [Fact]
    public void MissingDescriptionAndLocationDoNotThrow()
    {
        // 999002 no trae descripción ni ubicación: las dos quedan en null y el alcance en Unknown.
        // El parser no inventa "Worldwide"; sólo lo copia cuando la fuente lo declara (999001).
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "999002");

        Assert.Null(job.DescriptionText);
        Assert.Null(job.LocationRestriction);
        Assert.Equal(RemoteScope.Unknown, job.RemoteScope);
        Assert.Empty(job.Regions);
        Assert.True(job.IsRemote); // feed sólo remoto

        var declared = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "999001");
        Assert.Equal("Worldwide", declared.LocationRestriction);
        Assert.Equal(RemoteScope.Worldwide, declared.RemoteScope);
    }

    [Fact]
    public void MissingOptionalFieldsFallBackSafely()
    {
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "999002");

        Assert.Equal("Junior React Developer", job.Title);
        Assert.Equal("—", job.Company);                       // company_name null
        Assert.StartsWith("https://remotive.com/", job.Url);   // url ausente ⇒ URL construida
        Assert.Equal(job.FetchedAt, job.PublishedAt);          // sin fecha ⇒ FetchedAt (no se inventa)
        Assert.Empty(job.Tags);
        Assert.Equal(SeniorityLevel.Junior, job.Seniority);
    }

    [Theory]
    // Los literales van con sufijo d: el parámetro es double? y xUnit no convierte int → double?.
    [InlineData("$3.5k–$5k/month", 3500d, 5000d)]
    [InlineData("$57K - $67K", 57000d, 67000d)]
    [InlineData("120,000 - 150,000 USD", 120000d, 150000d)]
    [InlineData("", null, null)]
    [InlineData("Competitive", null, null)]
    public void ParseSalaryHandlesRealFormats(string raw, double? min, double? max)
    {
        var (parsedMin, parsedMax) = RemotiveSource.ParseSalary(raw);
        Assert.Equal(min is null ? null : (decimal)min.Value, parsedMin);
        Assert.Equal(max is null ? null : (decimal)max.Value, parsedMax);
    }

    [Theory]
    [InlineData("$57K - $67K", "USD")]
    [InlineData("€40k/year", "EUR")]
    [InlineData("£50,000", "GBP")]
    [InlineData("", null)]
    public void GuessesSalaryCurrency(string raw, string? expected) =>
        Assert.Equal(expected, RemotiveSource.GuessSalaryCurrency(raw));

    [Theory]
    [InlineData("$50/hour", "hourly")]
    [InlineData("$3.5k–$5k/month", "monthly")]
    [InlineData("€90k/year", "yearly")]
    [InlineData("", null)]
    public void GuessesSalaryPeriod(string raw, string? expected) =>
        Assert.Equal(expected, RemotiveSource.GuessSalaryPeriod(raw));

    [Fact]
    public void HtmlDescriptionBecomesPlainText()
    {
        var job = Fixture.ParseRemotive("remotive-jobs.json").Single(j => j.ExternalId == "2091165");

        Assert.NotNull(job.DescriptionText);
        Assert.DoesNotContain("<p", job.DescriptionText);
    }

    [Fact]
    public void EmptyPayloadYieldsNoJobs()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"job-count":0,"jobs":[]}""");
        Assert.Empty(new RemotiveSource(Fixture.Options()).Parse(doc.RootElement));
    }

    [Fact]
    public void GarbagePayloadDoesNotThrow()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"jobs":[null,42,"x",{},{"title":"no id"}]}""");
        Assert.Empty(new RemotiveSource(Fixture.Options()).Parse(doc.RootElement));

        using var noJobs = System.Text.Json.JsonDocument.Parse("""{"unexpected":true}""");
        Assert.Empty(new RemotiveSource(Fixture.Options()).Parse(noJobs.RootElement));
    }
}
