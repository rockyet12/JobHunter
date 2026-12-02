namespace JobHunter.Domain;

public sealed class CandidateProfile
{
    public required string Name { get; init; }
    public string Headline { get; init; } = "";
    public string Location { get; init; } = "";
    public string TimeZoneId { get; init; } = "America/Argentina/Buenos_Aires";
    public int UtcOffsetMinutes { get; init; } = -180;
    public int YearsExperience { get; init; }
    public IReadOnlyList<SkillGroup> SkillGroups { get; init; } = [];
    public IReadOnlyList<ProjectEvidence> Projects { get; init; } = [];
    public IReadOnlyList<string> PreferredTitles { get; init; } = [];
    public IReadOnlyList<AvailabilityWindow> Availability { get; init; } = [];
    public IReadOnlyList<string> Languages { get; init; } = [];

    public IEnumerable<string> AllSkills =>
        SkillGroups.SelectMany(g => g.Items).Distinct(StringComparer.OrdinalIgnoreCase);
}

public sealed record SkillGroup(string Title, IReadOnlyList<string> Items);

public sealed record ProjectEvidence(
    string Name,
    string Tagline,
    IReadOnlyList<string> Stack,
    IReadOnlyList<string> Highlights);

public sealed record AvailabilityWindow(string Label, string Value);
