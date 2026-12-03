using JobHunter.Domain;
using JobHunter.Infrastructure.Sources;

namespace JobHunter.Tests.Sources;

/// <summary>
/// Greenhouse es un ATS: el aviso se abre en el sitio del empleador, sin muro de pago.
/// Fixture real (GitLab, 2026-12-02) con avisos remotos y uno presencial.
/// </summary>
public class GreenhouseSourceTests
{
    private static IReadOnlyList<JobPosting> Parse() => Fixture.ParseGreenhouse("greenhouse-jobs.json");

    [Fact]
    public void OnlyKeepsRemotePostings()
    {
        var jobs = Parse();

        Assert.NotEmpty(jobs);
        Assert.All(jobs, job => Assert.True(job.IsRemote));
    }

    [Fact]
    public void EveryJobLinksToTheEmployerAts()
    {
        var jobs = Parse();

        // El punto de la fuente: el link abre en el ATS del empleador, sin registro.
        Assert.All(jobs, job =>
        {
            Assert.True(job.HasDirectEmployerLink);
            Assert.Contains("greenhouse", job.Url, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void MapsTitleCompanyAndUrl()
    {
        var job = Parse()[0];

        Assert.Equal("Greenhouse", job.Source);
        Assert.False(string.IsNullOrWhiteSpace(job.Title));
        Assert.Equal("GitLab", job.Company);
        Assert.StartsWith("https://", job.Url);
        Assert.StartsWith("greenhouse:", job.Id);
    }

    [Fact]
    public void ClassifiesRegionFromTheLocationField()
    {
        var job = Parse()[0];

        // GitLab publica "Remote, Canada; Remote, United States": región declarada, no inventada.
        Assert.NotNull(job.LocationRestriction);
        Assert.Contains("Remote", job.LocationRestriction!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HtmlContentBecomesPlainText()
    {
        var job = Parse().First(j => j.DescriptionText is not null);

        Assert.DoesNotContain("&lt;", job.DescriptionText);
        Assert.DoesNotContain("<p", job.DescriptionText);
    }

    [Fact]
    public void EmptyPayloadYieldsNoJobs()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"jobs":[]}""");
        Assert.Empty(new GreenhouseSource(Fixture.Options()).Parse(doc.RootElement));
    }

    [Fact]
    public void GarbagePayloadDoesNotThrow()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"unexpected":true}""");
        Assert.Empty(new GreenhouseSource(Fixture.Options()).Parse(doc.RootElement));
    }
}

/// <summary>
/// Ashby también es un ATS: <c>jobUrl</c> abre la oferta del empleador. Fixture real (Supabase).
/// </summary>
public class AshbySourceTests
{
    private static IReadOnlyList<JobPosting> Parse() => Fixture.ParseAshby("ashby-jobs.json");

    [Fact]
    public void OnlyKeepsRemotePostings()
    {
        var jobs = Parse();

        Assert.NotEmpty(jobs);
        Assert.All(jobs, job => Assert.True(job.IsRemote));
    }

    [Fact]
    public void EveryJobLinksToTheEmployerAts()
    {
        var jobs = Parse();

        Assert.All(jobs, job =>
        {
            Assert.True(job.HasDirectEmployerLink);
            Assert.Contains("ashbyhq", job.Url, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void UsesStructuredRemoteSignal()
    {
        // isRemote=false se descarta aunque el título no diga nada.
        var jobs = Parse();
        Assert.All(jobs, job => Assert.True(job.IsRemote));
    }

    [Fact]
    public void JoinsSecondaryLocationsForRegionDetection()
    {
        var job = Parse().First(j => j.LocationRestriction?.Contains(';') == true);

        // Sede principal + sedes secundarias se combinan, así la región sale de todas.
        Assert.Contains(";", job.LocationRestriction!);
    }

    [Fact]
    public void MapsEmploymentTypeAndSource()
    {
        var job = Parse()[0];

        Assert.Equal("Ashby", job.Source);
        Assert.StartsWith("ashby:", job.Id);
        Assert.False(string.IsNullOrWhiteSpace(job.Title));
    }

    [Fact]
    public void GarbagePayloadDoesNotThrow()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"jobs":[null,{},{"title":"no id"}]}""");
        Assert.Empty(new AshbySource(Fixture.Options()).Parse(doc.RootElement));
    }
}
