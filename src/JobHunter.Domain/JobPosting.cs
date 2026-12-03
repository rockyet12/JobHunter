namespace JobHunter.Domain;

public sealed class JobPosting
{
    public required string Id { get; init; }
    public required string Source { get; init; }
    public required string ExternalId { get; init; }
    public required string Title { get; init; }
    public required string Company { get; init; }
    public required string Url { get; init; }
    public string? DescriptionText { get; init; }
    public string? LocationRestriction { get; init; }
    public IReadOnlyList<string> Regions { get; init; } = [];
    public bool IsRemote { get; init; }
    public RemoteScope RemoteScope { get; init; } = RemoteScope.Unknown;
    public SeniorityLevel Seniority { get; init; } = SeniorityLevel.Unknown;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public decimal? SalaryMin { get; init; }
    public decimal? SalaryMax { get; init; }
    public string? SalaryCurrency { get; init; }
    public string? SalaryPeriod { get; init; }
    public string? EmploymentType { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public DateTimeOffset FetchedAt { get; init; }

    /// <summary>
    /// El <see cref="Url"/> lleva directo a la oferta del empleador (o a su ATS), no a la página del
    /// agregador. Varias bolsas (RemoteOK) esconden la oferta detrás de una suscripción; con esto la
    /// UI puede priorizar y marcar los avisos que se pueden abrir sin cuenta.
    /// </summary>
    public bool HasDirectEmployerLink { get; init; }

    public bool CoversRegion(string region) =>
        Regions.Count == 0
            ? RemoteScope is RemoteScope.Worldwide or RemoteScope.GlobalTimezones
            : Regions.Any(r => r.Equals(region, StringComparison.OrdinalIgnoreCase));

    public string SalaryDisplay
    {
        get
        {
            if (SalaryMax is null && SalaryMin is null) return "—";
            var currency = SalaryCurrency ?? "";
            var period = SalaryPeriod is null ? "" : $" / {SalaryPeriod}";
            var range = SalaryMin is null
                ? $"≤ {SalaryMax:N0}"
                : SalaryMax is null
                    ? $"{SalaryMin:N0}+"
                    : $"{SalaryMin:N0}–{SalaryMax:N0}";
            return $"{currency} {range}{period}".Trim();
        }
    }
}
