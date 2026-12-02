using JobHunter.Domain;
using JobHunter.Infrastructure.Sources;

namespace JobHunter.Tests.Sources;

/// <summary>Parser de Jobicy con fixture real (2026-12-02, recortado).</summary>
public class JobicySourceTests
{
    [Fact]
    public void ParsesEveryJobOfTheFeed()
    {
        var jobs = Fixture.ParseJobicy("jobicy-jobs.json");

        Assert.Equal(5, jobs.Count);
        Assert.All(jobs, job =>
        {
            Assert.Equal("Jobicy", job.Source);
            Assert.StartsWith("jobicy:", job.Id);
            Assert.False(string.IsNullOrWhiteSpace(job.Title));
        });
    }

    [Fact]
    public void AlwaysRemoteBecauseTheFeedIsRemoteOnly()
    {
        var jobs = Fixture.ParseJobicy("jobicy-jobs.json");
        Assert.All(jobs, job => Assert.True(job.IsRemote));
    }

    [Fact]
    public void MapsUsaGeoToAmericasAndUsa()
    {
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "165325");

        Assert.Equal("Staff Product Engineer, Client Marketing - US", job.Title);
        Assert.Equal("Luxury Presence", job.Company);
        Assert.Equal("USA", job.LocationRestriction);
        Assert.Equal(RemoteScope.Americas, job.RemoteScope);
        Assert.Contains("USA", job.Regions);
        Assert.Equal(SeniorityLevel.Staff, job.Seniority); // "Staff ..." gana sobre jobLevel "Senior"
    }

    [Fact]
    public void UsesSalariesWhenExposed()
    {
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "165325");

        Assert.Equal(220000m, job.SalaryMin);
        Assert.Equal(250000m, job.SalaryMax);
        Assert.Equal("USD", job.SalaryCurrency);
        Assert.Equal("yearly", job.SalaryPeriod);
    }

    [Fact]
    public void ZeroSalaryIsNullNotZero()
    {
        // No inventar salario: la API manda 0 cuando no publica el dato.
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "170002");
        Assert.Null(job.SalaryMin);
        Assert.Null(job.SalaryMax);
        Assert.Equal("—", job.SalaryDisplay);
    }

    [Fact]
    public void SplitsMultiCountryGeo()
    {
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "170001");

        Assert.Equal("LATAM,  Canada,  USA", job.LocationRestriction);
        Assert.Equal(RemoteScope.Latam, job.RemoteScope);
        Assert.Contains("LATAM", job.Regions);
        Assert.Contains("Canada", job.Regions);
        Assert.Contains("USA", job.Regions);
    }

    [Fact]
    public void AnywhereGeoIsWorldwide()
    {
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "170002");

        Assert.Equal(RemoteScope.Worldwide, job.RemoteScope);
        Assert.Contains("Worldwide", job.Regions);
        Assert.True(job.CoversRegion("LATAM"));
    }

    [Fact]
    public void MissingOptionalFieldsDoNotThrow()
    {
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "170003");

        Assert.Equal("Backend Developer", job.Title);
        Assert.Equal("—", job.Company);
        Assert.Null(job.DescriptionText);
        Assert.Equal("https://jobicy.com/jobs/170003", job.Url); // URL construida si falta
        Assert.Equal(job.FetchedAt, job.PublishedAt);
    }

    [Fact]
    public void ParsesIsoPubDate()
    {
        var job = Fixture.ParseJobicy("jobicy-jobs.json").Single(j => j.ExternalId == "165325");
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 14, 6, 45, TimeSpan.Zero), job.PublishedAt);
    }

    [Theory]
    [InlineData("LATAM,  Canada,  USA", 3)]
    [InlineData("Anywhere", 1)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void SplitGeoHandlesRealShapes(string? raw, int expected) =>
        Assert.Equal(expected, JobicySource.SplitGeo(raw).Count);

    [Fact]
    public void BuildUrlsIncludeGeoFilters()
    {
        var urls = JobicySource.BuildUrls().ToList();

        Assert.All(urls, u => Assert.StartsWith("https://jobicy.com/api/v2/remote-jobs?count=50", u));
        Assert.Contains(urls, u => u.Contains("industry=engineering") && !u.Contains("geo="));
        Assert.Contains(urls, u => u.Contains("geo=latam"));
        Assert.Contains(urls, u => u.Contains("geo=argentina"));
        Assert.Contains(urls, u => u.Contains("geo=brazil"));
    }

    [Fact]
    public void GarbagePayloadDoesNotThrow()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"jobs":[null,{"id":1},{}]}""");
        Assert.Empty(new JobicySource(Fixture.Options()).Parse(doc.RootElement));
    }
}
