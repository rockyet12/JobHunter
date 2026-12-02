using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>Rúbrica exacta: 40 skills + 20 título + 15 remoto/región + 10 seniority + 15 frescura.</summary>
public sealed class MatchScorerTests
{
    private static readonly CandidateProfile Profile = Build.Profile();

    [Fact]
    public void Score_SumsFiveRubricParts_ForAGoodRemoteMatch()
    {
        var scorer = Build.Scorer();
        var job = Build.Job(
            title: "Full Stack Developer",
            description: "C# .NET ASP.NET Core Minimal APIs EF Core JWT GraphQL REST React Next.js TypeScript " +
                         "Tailwind CSS Blazor Clean Architecture DDD SOLID xUnit Moq PostgreSQL MySQL SQLite " +
                         "Docker GitHub Actions Serilog FluentValidation Redis",
            regions: ["Worldwide"],
            seniority: SeniorityLevel.Mid,
            publishedAt: Build.Now.AddDays(-1));

        var score = scorer.Score(job, Profile);

        Assert.Equal(40, score.SkillPoints);
        Assert.Equal(20, score.TitlePoints);
        Assert.Equal(15, score.RemotePoints);
        Assert.Equal(8, score.SeniorityPoints);
        Assert.Equal(15, score.FreshnessPoints);
        Assert.Equal(98, score.Total);
        Assert.Equal(FitVerdict.StrongFit, score.Verdict);
        Assert.True(score.IsEligible);
    }

    [Fact]
    public void Score_CanReachFullOneHundred_WithJuniorAndFullMatch()
    {
        var scorer = Build.Scorer();
        var job = Build.Job(
            title: "Full Stack Developer",
            description: "C# .NET ASP.NET Core Minimal APIs EF Core JWT GraphQL REST React Next.js TypeScript " +
                         "Tailwind CSS Blazor Clean Architecture DDD SOLID xUnit Moq PostgreSQL MySQL SQLite " +
                         "Docker GitHub Actions Serilog FluentValidation Redis",
            regions: ["Worldwide"],
            seniority: SeniorityLevel.Junior,
            publishedAt: Build.Now.AddDays(-2));

        var score = scorer.Score(job, Profile);

        Assert.Equal(100, score.Total);
        Assert.Equal(FitVerdict.StrongFit, score.Verdict);
    }

    [Fact]
    public void Score_IsClampedBetweenZeroAndOneHundred()
    {
        var scorer = Build.Scorer();
        var job = Build.Job(
            title: "Full Stack Developer",
            description: "c# .net asp.net core minimal apis ef core jwt graphql rest react next.js typescript " +
                         "tailwind css blazor clean architecture ddd solid xunit moq postgresql mysql sqlite " +
                         "docker github actions serilog fluentvalidation redis",
            regions: ["Worldwide"],
            seniority: SeniorityLevel.Intern,
            publishedAt: Build.Now);

        var score = scorer.Score(job, Profile);

        Assert.InRange(score.Total, 0, 100);
        Assert.Equal(100, score.Total);
    }

    [Fact]
    public void Score_IsDeterministic_SameInputsSameNumbers()
    {
        var scorer = Build.Scorer();
        var job = Build.Job(
            title: "Backend .NET Developer",
            description: "C# ASP.NET Core EF Core PostgreSQL Docker",
            tags: ["dotnet", "remote"],
            regions: ["LATAM"],
            seniority: SeniorityLevel.Mid,
            publishedAt: Build.Now.AddDays(-20));

        var first = scorer.Score(job, Profile);
        var second = new MatchScorer(() => Build.Now).Score(job, Profile);

        Assert.Equal(first.Total, second.Total);
        Assert.Equal(first.SkillPoints, second.SkillPoints);
        Assert.Equal(first.TitlePoints, second.TitlePoints);
        Assert.Equal(first.RemotePoints, second.RemotePoints);
        Assert.Equal(first.SeniorityPoints, second.SeniorityPoints);
        Assert.Equal(first.FreshnessPoints, second.FreshnessPoints);
        Assert.Equal(first.MatchedSkills, second.MatchedSkills);
        Assert.Equal(first.MissingSkills, second.MissingSkills);
        Assert.Equal(first.Verdict, second.Verdict);
        Assert.Equal(first.IsEligible, second.IsEligible);
    }

    [Fact]
    public void Skills_LargeProfileStillReachesStrongFit_WhenTheAdAsksForTheCoreStack()
    {
        // Regresión: con un perfil de 72 skills (el caso real), normalizar contra el peso total
        // dejaba el techo en ~10/40 y ningún aviso podía ser "Encaje fuerte". Un aviso que pide
        // el stack central del perfil tiene que llegar a los 40 puntos de skills.
        var skills = Enumerable.Range(0, 60)
            .Select(i => $"Franwork{i}")
            .Concat(["C#", ".NET", "ASP.NET Core", "EF Core", "REST", "React", "Next.js", "TypeScript",
                     "Tailwind CSS", "Blazor", "Clean Architecture", "xUnit"])
            .ToArray();
        Assert.Equal(72, skills.Length);

        var profile = Build.Profile(("Todo", skills));
        var job = Build.Job(
            title: "Full Stack Developer",
            description: "C# .NET ASP.NET Core Minimal APIs EF Core JWT REST React Next.js TypeScript " +
                         "Tailwind CSS Blazor Clean Architecture DDD SOLID xUnit Moq PostgreSQL SQLite " +
                         "Docker GitHub Actions Redis",
            regions: ["Worldwide"],
            seniority: SeniorityLevel.Mid,
            publishedAt: Build.Now.AddDays(-1));

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        // Casi todo el presupuesto de skills cubierto: el aviso pide el stack central del perfil.
        Assert.InRange(score.SkillPoints, 36, 40);
        Assert.True(score.Total >= 80, $"Un match del stack central debe ser StrongFit, fue {score.Total}.");
        Assert.Equal(FitVerdict.StrongFit, score.Verdict);
    }

    [Fact]
    public void Skills_FewMatchesAgainstABigProfile_StayProportionalAndLow()
    {
        // El otro extremo: un aviso que menciona 2 skills del perfil no puede puntuar alto
        // sólo por el tamaño del perfil.
        var profile = Build.Profile(("Todo", Build.DefaultSkillGroups.SelectMany(g => g.Items).ToArray()));
        var job = Build.Job(title: "Rol sin relación", description: "Buscamos C# y Docker.");

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        Assert.InRange(score.SkillPoints, 1, 10);
    }

    // ---------------------------------------------------------------- skills (40)

    [Fact]
    public void Skills_AreProportionalToProfileWeight()
    {
        // Tres skills simples: C# y React encontradas, PostgreSQL no → 2/3 de 40 = 26,67 → 27.
        var profile = Build.Profile(("Core", ["C#", "React 19", "PostgreSQL"]));
        var job = Build.Job(title: "Sin rol claro", description: "Buscamos c# y react para el equipo");

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        Assert.Equal(27, score.SkillPoints);
        Assert.Equal(["C#", "React 19"], score.MatchedSkills);
        Assert.Equal(["PostgreSQL"], score.MissingSkills);
    }

    [Fact]
    public void Skills_NormalizeVersionsAndSynonyms()
    {
        var profile = Build.Profile((".NET", [".NET 9 / 10", "C#", "React 19", "Next.js 16"]));
        var job = Build.Job(
            title: "Programador",
            description: "Trabajamos con dotnet y csharp, React y Next.js en el frontend.");

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        Assert.Equal(40, score.SkillPoints);
        Assert.Equal(4, score.MatchedSkills.Count);
        Assert.Empty(score.MissingSkills);
    }

    [Fact]
    public void Skills_MissingListIsLimitedToEight()
    {
        var many = Enumerable.Range(0, 20).Select(i => $"Skill{i}").ToArray();
        var profile = Build.Profile(("Muchas", many));
        var job = Build.Job(title: "Sin rol", description: "Nada relevante");

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        Assert.Equal(0, score.SkillPoints);
        Assert.Equal(MatchScorer.MaxMissingSkills, score.MissingSkills.Count);
    }

    [Fact]
    public void Skills_DoNotCountSubstringsOfOtherWords()
    {
        // "REST" no debe matchear dentro de "interest" ni "C#" dentro de "abc".
        var profile = Build.Profile(("Core", ["REST"]));
        var job = Build.Job(title: "Sin rol", description: "We have a strong interest in abc things");

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        Assert.Equal(0, score.SkillPoints);
        Assert.Empty(score.MatchedSkills);
    }

    [Fact]
    public void Skills_SoftSkillsMissing_AreNotReported()
    {
        var profile = Build.Profile(
            ("Backend", ["C#"]),
            ("Habilidades blandas", ["Atención al detalle", "Trabajo en equipo"]));
        var job = Build.Job(title: "Sin rol", description: "Usamos C# todos los días");

        var score = new MatchScorer(() => Build.Now).Score(job, profile);

        Assert.Equal(40, score.SkillPoints);
        Assert.Empty(score.MissingSkills);
    }

    // ---------------------------------------------------------------- título/rol (20)

    [Theory]
    [InlineData("Full Stack Developer", 20)]
    [InlineData("Desarrollador Full Stack", 20)]
    [InlineData(".NET Developer", 20)]
    [InlineData("Senior React Developer", 20)]
    [InlineData("Backend Engineer", 12)]
    [InlineData("Software Engineer (remote)", 20)]
    [InlineData("Fullstack Developer", 20)]
    [InlineData("Marketing Manager", 0)]
    [InlineData("Diseñador gráfico", 0)]
    public void Title_GivesTwentyForFullRoleTwelveForPartialZeroOtherwise(string title, int expected)
    {
        var job = Build.Job(title: title, description: "Sin skills del perfil");

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(expected, score.TitlePoints);
    }

    // ---------------------------------------------------------------- remoto + región (15)

    [Theory]
    [InlineData(true, new[] { "Worldwide" }, 15)]
    [InlineData(true, new[] { "LATAM" }, 15)]
    [InlineData(true, new[] { "Americas" }, 15)]
    [InlineData(true, new[] { "Argentina" }, 15)]
    [InlineData(true, new[] { "Brazil" }, 15)]
    [InlineData(true, new[] { "Europe" }, 8)]
    [InlineData(true, new string[0], 15)] // sin regiones + scope Worldwide
    [InlineData(false, new[] { "Worldwide" }, 0)]
    public void Remote_GivesEightPlusSevenPlusThreeCappedAtFifteen(bool isRemote, string[] regions, int expected)
    {
        var job = Build.Job(
            title: "Sin rol",
            description: "Sin skills",
            regions: regions,
            isRemote: isRemote,
            scope: isRemote ? RemoteScope.Worldwide : RemoteScope.Unknown);

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(expected, score.RemotePoints);
    }

    [Fact]
    public void Remote_EuropeOnlyScopeWithoutRegions_GivesOnlyEight()
    {
        var job = Build.Job(
            title: "Sin rol",
            description: "Sin skills",
            regions: [],
            isRemote: true,
            scope: RemoteScope.Europe);

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(8, score.RemotePoints);
        Assert.False(score.IsEligible);
    }

    // ---------------------------------------------------------------- seniority (10)

    [Theory]
    [InlineData(SeniorityLevel.Intern, 10)]
    [InlineData(SeniorityLevel.Junior, 10)]
    [InlineData(SeniorityLevel.Mid, 8)]
    [InlineData(SeniorityLevel.Senior, 4)]
    [InlineData(SeniorityLevel.Staff, 2)]
    [InlineData(SeniorityLevel.Lead, 2)]
    [InlineData(SeniorityLevel.Unknown, 5)]
    public void Seniority_RewardsJuniorAndMid(SeniorityLevel seniority, int expected)
    {
        var job = Build.Job(title: "Sin rol", description: "Sin skills", seniority: seniority);

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(expected, score.SeniorityPoints);
    }

    // ---------------------------------------------------------------- frescura (15)

    [Theory]
    [InlineData(0, 15)]
    [InlineData(7, 15)]
    [InlineData(8, 12)]
    [InlineData(14, 12)]
    [InlineData(15, 8)]
    [InlineData(30, 8)]
    [InlineData(31, 4)]
    [InlineData(60, 4)]
    [InlineData(61, 0)]
    [InlineData(400, 0)]
    public void Freshness_BucketsByAgeInDays(int daysOld, int expected)
    {
        var job = Build.Job(
            title: "Sin rol",
            description: "Sin skills",
            publishedAt: Build.Now.AddDays(-daysOld));

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(expected, score.FreshnessPoints);
    }

    [Fact]
    public void Freshness_FutureDate_GivesZeroWithoutThrowing()
    {
        var job = Build.Job(title: "Sin rol", description: "Sin skills", publishedAt: Build.Now.AddDays(30));

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(0, score.FreshnessPoints);
    }

    [Fact]
    public void Freshness_DefaultDate_GivesZeroWithoutThrowing()
    {
        var job = Build.JobWithoutDate(title: "Sin rol", description: "Sin skills");

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(default, job.PublishedAt);
        Assert.Equal(0, score.FreshnessPoints);
    }

    // ---------------------------------------------------------------- elegibilidad y veredicto

    [Theory]
    [InlineData(true, new[] { "Worldwide" }, true)]
    [InlineData(true, new[] { "LATAM" }, true)]
    [InlineData(true, new[] { "Americas" }, true)]
    [InlineData(true, new[] { "Argentina" }, true)]
    [InlineData(true, new[] { "Brazil" }, true)]
    [InlineData(true, new[] { "Europe" }, false)]
    [InlineData(true, new[] { "APAC" }, false)]
    [InlineData(false, new[] { "Worldwide" }, false)]
    public void Eligibility_RequiresRemoteAndCoveredRegion(bool isRemote, string[] regions, bool expected)
    {
        var job = Build.Job(title: "Sin rol", description: "Sin skills", regions: regions, isRemote: isRemote);

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(expected, score.IsEligible);
    }

    [Theory]
    [InlineData(0, FitVerdict.Skip)]
    [InlineData(44, FitVerdict.Skip)]
    [InlineData(45, FitVerdict.Stretch)]
    [InlineData(59, FitVerdict.Stretch)]
    [InlineData(60, FitVerdict.GoodFit)]
    [InlineData(79, FitVerdict.GoodFit)]
    [InlineData(80, FitVerdict.StrongFit)]
    [InlineData(100, FitVerdict.StrongFit)]
    public void Verdict_FollowsThresholds(int total, FitVerdict expected)
    {
        Assert.Equal(expected, MatchScorer.VerdictFor(total));
    }

    [Fact]
    public void Scoring_DoesNotInventSalaryOrDates()
    {
        var job = Build.JobWithoutDate(title: "Sin rol", description: "Sin skills");

        var score = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Null(job.SalaryMin);
        Assert.Null(job.SalaryMax);
        Assert.Equal("—", job.SalaryDisplay);
        Assert.Equal(0, score.FreshnessPoints);
    }

    [Fact]
    public void Score_DoesNotMutateTheJob()
    {
        var job = Build.Job(title: "Full Stack Developer", description: "C# React", regions: ["Worldwide"]);
        var before = (job.Id, job.Title, job.IsRemote, job.Regions.Count, job.PublishedAt);

        _ = new MatchScorer(() => Build.Now).Score(job, Build.Profile());

        Assert.Equal(before, (job.Id, job.Title, job.IsRemote, job.Regions.Count, job.PublishedAt));
    }

    [Fact]
    public void Score_NullArguments_AreRejected()
    {
        var scorer = new MatchScorer(() => Build.Now);

        Assert.Throws<ArgumentNullException>(() => scorer.Score(null!, Build.Profile()));
        Assert.Throws<ArgumentNullException>(() => scorer.Score(Build.Job(), null!));
    }
}
