using JobHunter.Application;
using JobHunter.Domain;
using JobHunter.Infrastructure.Core;

namespace JobHunter.Tests.Scoring;

/// <summary>
/// <see cref="EnrichedProfileProvider"/> es el único punto donde se fusiona la evidencia externa:
/// /api/profile, /api/health y la búsqueda ven el mismo perfil enriquecido. Un enricher caído no
/// puede romper la carga.
/// </summary>
public sealed class EnrichedProfileProviderTests
{
    private sealed class FixedProfile(CandidateProfile? profile) : IProfileProvider
    {
        public string Describe() => "en memoria";

        public Task<CandidateProfile?> LoadAsync(CancellationToken ct = default) => Task.FromResult(profile);
    }

    private sealed class Enricher(string name, Func<CandidateProfile, CandidateProfile> transform, bool throws = false)
        : IProfileEnricher
    {
        public string Name => name;

        public Task<CandidateProfile> EnrichAsync(CandidateProfile profile, CancellationToken ct = default) =>
            throws
                ? throw new InvalidOperationException($"{name} caído")
                : Task.FromResult(transform(profile));
    }

    private static CandidateProfile WithHeadline(CandidateProfile profile, string headline) => new()
    {
        Name = profile.Name,
        Headline = headline,
        Location = profile.Location,
        TimeZoneId = profile.TimeZoneId,
        UtcOffsetMinutes = profile.UtcOffsetMinutes,
        YearsExperience = profile.YearsExperience,
        SkillGroups = profile.SkillGroups,
        Projects = profile.Projects,
        PreferredTitles = profile.PreferredTitles,
        Availability = profile.Availability,
        Languages = profile.Languages,
        GitHub = profile.GitHub,
        LinkedIn = profile.LinkedIn
    };

    [Fact]
    public async Task Load_AppliesEnrichersInOrder()
    {
        var order = new List<string>();
        var provider = new EnrichedProfileProvider(
            new FixedProfile(Build.Profile()),
            [
                new Enricher("primero", p => { order.Add("primero"); return p; }),
                new Enricher("segundo", p => { order.Add("segundo"); return p; })
            ]);

        await provider.LoadAsync();

        Assert.Equal(["primero", "segundo"], order);
    }

    [Fact]
    public async Task Load_ReturnsEnrichedProfile()
    {
        var provider = new EnrichedProfileProvider(
            new FixedProfile(Build.Profile()),
            [new Enricher("perfil", p => WithHeadline(p, "Full Stack .NET + React"))]);

        var profile = await provider.LoadAsync();

        Assert.NotNull(profile);
        Assert.Equal("Full Stack .NET + React", profile!.Headline);
    }

    [Fact]
    public async Task Load_AFailingEnricherDoesNotBreakLoading()
    {
        var provider = new EnrichedProfileProvider(
            new FixedProfile(Build.Profile()),
            [
                new Enricher("caído", p => p, throws: true),
                new Enricher("sano", p => WithHeadline(p, "sigue vivo"))
            ]);

        var profile = await provider.LoadAsync();

        Assert.NotNull(profile);
        Assert.Equal("sigue vivo", profile!.Headline);
    }

    [Fact]
    public async Task Load_WithoutProfileStaysNullAndSkipsEnrichers()
    {
        var called = false;
        var provider = new EnrichedProfileProvider(
            new FixedProfile(null),
            [new Enricher("perfil", p => { called = true; return p; })]);

        Assert.Null(await provider.LoadAsync());
        Assert.False(called);
    }

    [Fact]
    public async Task Load_WithoutEnrichersReturnsTheBaseProfileUnchanged()
    {
        var baseProfile = Build.Profile();
        var provider = new EnrichedProfileProvider(new FixedProfile(baseProfile), []);

        Assert.Same(baseProfile, await provider.LoadAsync());
    }
}
