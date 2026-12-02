using JobHunter.Domain;
using JobHunter.Infrastructure.Sources;

namespace JobHunter.Tests.Sources;

/// <summary>
/// Clasificador remoto / región / seniority. Sin red: sólo texto.
/// </summary>
public class RemoteClassifierTests
{
    // ---------------- IsRemote ----------------

    [Theory]
    [InlineData("Senior Backend Engineer", "Worldwide", "Fully remote, work from anywhere.")]
    [InlineData("Backend Engineer (Remoto)", "LATAM", "Teletrabajo 100%.")]
    [InlineData("Full Stack Developer", "Anywhere", "We are a distributed team.")]
    [InlineData("Frontend Developer", "Buenos Aires", "Work from home, flexible hours.")]
    public void MarksRemoteWhenPositiveKeyword(string title, string location, string description)
    {
        var verdict = RemoteClassifier.Classify(title, location, description, sourceSaysRemote: false);
        Assert.True(verdict.IsRemote);
    }

    [Theory]
    [InlineData("Full Stack Developer", "Berlin", "This position requires on-site attendance.")]
    [InlineData("Full Stack Developer", "Madrid", "Puesto presencial en oficina.")]
    [InlineData("Backend Engineer", "Berlin, Germany", "Remote-first hybrid environment, 2 days in office.")]
    [InlineData("Developer", "Ciudad de México", "Modalidad híbrida, 3 días en oficina.")]
    public void MarksOnSiteWhenNegativeKeyword(string title, string location, string description)
    {
        var verdict = RemoteClassifier.Classify(title, location, description, sourceSaysRemote: true);
        Assert.False(verdict.IsRemote);
    }

    [Fact]
    public void NegativeKeywordBeatsPositiveOne()
    {
        // "remote-first hybrid" no es 100% remoto: es el caso real de un aviso de Remotive.
        var verdict = RemoteClassifier.Classify(
            "Tech Lead Full-Stack Rails Engineer",
            "USA, Canada, USA timezones",
            "You'll work in a remote-first hybrid environment, which encourages in person collaboration.");
        Assert.False(verdict.IsRemote);
    }

    [Fact]
    public void OnSiteFacilityIsNotAWorkArrangement()
    {
        // "onsite gyms" es un beneficio (aviso real de Jobicy) y no descalifica un puesto remoto.
        var verdict = RemoteClassifier.Classify(
            "Senior Software Engineer",
            "Brazil",
            "Benefits include: Wellhub with access to onsite gyms and studios, plus remote or hybrid options.");
        Assert.True(verdict.IsRemote);
    }

    [Fact]
    public void HybridAsTechAdjectiveDoesNotKillRemote()
    {
        var verdict = RemoteClassifier.Classify(
            "Senior Data Engineer",
            "LATAM",
            "We work fully remote. Stack: Snowflake hybrid tables, streams and tasks.");
        Assert.True(verdict.IsRemote);
    }

    [Fact]
    public void SourceSaysRemoteBreaksTies()
    {
        // Un board 100% remoto no necesita repetir la palabra en cada aviso.
        Assert.True(RemoteClassifier.DetectIsRemote("Backend Developer", "Germany", "Great team.", true));
        Assert.False(RemoteClassifier.DetectIsRemote("Backend Developer", "Germany", "Great team.", false));
        Assert.False(RemoteClassifier.DetectIsRemote("Backend Developer", "Germany", "Great team."));
    }

    // ---------------- RemoteScope ----------------

    [Theory]
    [InlineData("Anywhere", RemoteScope.Worldwide)]
    [InlineData("Worldwide", RemoteScope.Worldwide)]
    [InlineData("Global", RemoteScope.Worldwide)]
    public void DetectsWorldwide(string location, RemoteScope expected) =>
        Assert.Equal(expected, RemoteClassifier.DetectScope("Software Engineer", location));

    [Theory]
    [InlineData("LATAM")]
    [InlineData("Latin America")]
    [InlineData("South America")]
    [InlineData("Argentina")]
    [InlineData("Brazil")]
    [InlineData("Brasil")]
    public void DetectsLatam(string location) =>
        Assert.Equal(RemoteScope.Latam, RemoteClassifier.DetectScope("Developer", location));

    [Theory]
    [InlineData("Americas")]
    [InlineData("North America")]
    [InlineData("USA")]
    [InlineData("United States")]
    [InlineData("Canada")]
    [InlineData("US Only")]
    public void DetectsAmericas(string location) =>
        Assert.Equal(RemoteScope.Americas, RemoteClassifier.DetectScope("Developer", location));

    [Fact]
    public void DetectsGlobalTimezones()
    {
        Assert.Equal(RemoteScope.GlobalTimezones,
            RemoteClassifier.DetectScope("Developer", "Anywhere", "Must overlap 4 hours with UTC+2."));
        Assert.Equal(RemoteScope.GlobalTimezones,
            RemoteClassifier.DetectScope("Developer", "Europe, EMEA, Germany", "CET working hours."));
    }

    [Theory]
    [InlineData("Europe")]
    [InlineData("EMEA")]
    public void DetectsEurope(string location) =>
        Assert.Equal(RemoteScope.Europe, RemoteClassifier.DetectScope("Developer", location));

    [Theory]
    [InlineData("APAC")]
    [InlineData("Asia")]
    [InlineData("Australia")]
    [InlineData("India")]
    [InlineData("Singapore")]
    public void DetectsApac(string location) =>
        Assert.Equal(RemoteScope.Apac, RemoteClassifier.DetectScope("Developer", location));

    [Fact]
    public void DetectsCountrySpecificWhenOnlyOneCountryNamed()
    {
        Assert.Equal(RemoteScope.CountrySpecific, RemoteClassifier.DetectScope("Developer", "Germany"));
        Assert.Equal(RemoteScope.CountrySpecific, RemoteClassifier.DetectScope("Developer", "Spain"));
        Assert.Equal(RemoteScope.CountrySpecific, RemoteClassifier.DetectScope("Developer", "UK Only"));
    }

    [Fact]
    public void UnknownWhenNoRegionSignal()
    {
        var verdict = RemoteClassifier.Classify("Software Engineer", "Remote", "Join our team.");
        Assert.Equal(RemoteScope.Unknown, verdict.Scope);
        Assert.Empty(verdict.Regions);
    }

    [Fact]
    public void WorldwideCoversAllRegions()
    {
        // Un aviso worldwide tiene que pasar CoversRegion("LATAM").
        var verdict = RemoteClassifier.Classify("Senior Developer", "Worldwide", "Remote.");
        Assert.Equal(RemoteScope.Worldwide, verdict.Scope);
        Assert.Contains("Worldwide", verdict.Regions);
        Assert.Contains("LATAM", verdict.Regions);

        var job = Build("w-1", verdict);
        Assert.True(job.CoversRegion("Worldwide"));
        Assert.True(job.CoversRegion("LATAM"));
    }

    // ---------------- Regions (lista canónica) ----------------

    [Fact]
    public void RegionsUseCanonicalTitleCase()
    {
        var verdict = RemoteClassifier.Classify(
            "Full Stack Developer",
            "Americas, LATAM, Canada, USA timezones",
            "Remote role.");
        // Título Case exacto, según la lista canónica del proyecto.
        Assert.Contains("LATAM", verdict.Regions);
        Assert.Contains("Americas", verdict.Regions);
        Assert.Contains("Canada", verdict.Regions);
        Assert.Contains("USA", verdict.Regions);
        Assert.All(verdict.Regions, r => Assert.Equal(r.Trim(), r));
    }

    [Fact]
    public void RegionsAreDeduplicated()
    {
        var regions = RemoteClassifier.DetectRegions("Developer", "Argentina, LATAM, Argentina");
        Assert.Equal(regions.Count, regions.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void MultiCountryLatamKeepsEveryCanonicalCountry()
    {
        var regions = RemoteClassifier.DetectRegions("Developer", "Argentina, Uruguay, Chile");
        Assert.Contains("Argentina", regions);
        Assert.Contains("Uruguay", regions);
        Assert.Contains("Chile", regions);
        Assert.Contains("LATAM", regions);
    }

    // ---------------- Seniority ----------------

    [Theory]
    [InlineData("Intern Software Engineer", SeniorityLevel.Intern)]
    [InlineData("Pasante de Desarrollo", SeniorityLevel.Intern)]
    [InlineData("Junior Backend Developer", SeniorityLevel.Junior)]
    [InlineData("Jr. React Developer", SeniorityLevel.Junior)]
    [InlineData("Senior Full Stack .NET Developer", SeniorityLevel.Senior)]
    [InlineData("Sr. Backend Engineer", SeniorityLevel.Senior)]
    [InlineData("Staff Software Engineer", SeniorityLevel.Staff)]
    [InlineData("Principal Engineer", SeniorityLevel.Staff)]
    [InlineData("Tech Lead", SeniorityLevel.Lead)]
    [InlineData("Engineering Manager", SeniorityLevel.Lead)]
    [InlineData("Head of Platform", SeniorityLevel.Lead)]
    [InlineData("Director of Engineering", SeniorityLevel.Lead)]
    public void DetectsSeniorityFromTitle(string title, SeniorityLevel expected) =>
        Assert.Equal(expected, RemoteClassifier.DetectSeniority(title));

    [Fact]
    public void SeniorityFallsBackToJobLevel()
    {
        Assert.Equal(SeniorityLevel.Senior, RemoteClassifier.DetectSeniority("Software Engineer", "Senior"));
        Assert.Equal(SeniorityLevel.Mid, RemoteClassifier.DetectSeniority("Software Engineer", "Mid-level"));
        // "Entry-level" es un puesto full-time para recién recibidos, no un programa de pasantía:
        // los boards lo usan con ese sentido y por eso cae en Junior.
        Assert.Equal(SeniorityLevel.Junior, RemoteClassifier.DetectSeniority("Software Engineer", "Entry-level"));
    }

    [Fact]
    public void SeniorityIsUnknownWithoutSignals()
    {
        Assert.Equal(SeniorityLevel.Unknown, RemoteClassifier.DetectSeniority("Full Stack Developer"));
        Assert.Equal(SeniorityLevel.Unknown, RemoteClassifier.DetectSeniority(null));
    }

    [Fact]
    public void TitleWinsOverJobLevel()
    {
        Assert.Equal(SeniorityLevel.Senior, RemoteClassifier.DetectSeniority("Senior Developer", "Lead"));
    }

    // ---------------- HTML → texto ----------------

    [Fact]
    public void ToPlainTextStripsTagsAndEntities()
    {
        var html = "<p>Hello <strong>world</strong></p><script>evil()</script><p>caf&eacute; &#38; tea</p>";
        var text = RemoteClassifier.ToPlainText(html);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("evil()", text);
        Assert.Contains("Hello", text);
        Assert.Contains("world", text);
        Assert.Contains("café", text);
        Assert.Contains("&", text);
    }

    [Fact]
    public void ToPlainTextHandlesNullAndEmpty()
    {
        Assert.Equal("", RemoteClassifier.ToPlainText(null));
        Assert.Equal("", RemoteClassifier.ToPlainText("   "));
    }

    [Fact]
    public void NormalizeRemovesAccentsAndCase()
    {
        Assert.Equal("peru mexico", RemoteClassifier.Normalize("  Perú   MÉXICO "));
    }

    // ---------------- Uso de CoversRegion del Domain ----------------

    [Fact]
    public void CountrySpecificJobDoesNotCoverLatamUnlessListed()
    {
        var verdict = RemoteClassifier.Classify("Developer", "Germany", "Remote role.");
        var job = Build("de-1", verdict);

        Assert.Equal(RemoteScope.CountrySpecific, verdict.Scope);
        Assert.True(job.CoversRegion("Germany"));
        Assert.False(job.CoversRegion("LATAM"));
    }

    [Fact]
    public void LatamJobCoversLatamAndArgentina()
    {
        var verdict = RemoteClassifier.Classify("Senor Full Stack Developer", "Argentina", "Remoto.");
        var job = Build("ar-1", verdict);

        Assert.True(job.CoversRegion("LATAM"));
        Assert.True(job.CoversRegion("Argentina"));
        Assert.False(job.CoversRegion("Europe"));
    }

    internal static JobPosting Build(string externalId, RemoteVerdict verdict) => new()
    {
        Id = $"test:{externalId}",
        Source = "Test",
        ExternalId = externalId,
        Title = "Test",
        Company = "Test",
        Url = "https://example.invalid/" + externalId,
        IsRemote = verdict.IsRemote,
        RemoteScope = verdict.Scope,
        Regions = verdict.Regions,
        Seniority = verdict.Seniority,
        FetchedAt = DateTimeOffset.UnixEpoch,
        PublishedAt = DateTimeOffset.UnixEpoch
    };
}
