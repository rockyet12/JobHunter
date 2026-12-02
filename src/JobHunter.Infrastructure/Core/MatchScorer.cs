using System.Text;
using System.Text.RegularExpressions;
using JobHunter.Application;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Core;

/// <summary>
/// Scorer determinístico. La rúbrica suma 100 puntos repartidos así:
/// <list type="bullet">
///   <item><b>Skills 40</b>: cada skill del perfil (normalizada) que aparece en title+tags+description.
///   El peso de cada coincidencia se normaliza contra el peso total del perfil, así que acertar
///   todas las skills daría 40.</item>
///   <item><b>Título/rol 20</b>: 20 si el aviso nombra un rol del perfil completo, 12 si comparte
///   alguna palabra clave de rol, 0 si no.</item>
///   <item><b>Remoto+región 15</b>: 8 por ser remoto, +7 si cubre Worldwide/LATAM/Americas/Argentina/Brazil,
///   +3 extra si es Worldwide (tope 15).</item>
///   <item><b>Seniority 10</b>: 10 Junior/Intern, 8 Mid, 4 Senior, 2 Staff/Lead, 5 desconocido
///   (el perfil busca su primera oportunidad, así que se premia junior/mid).</item>
///   <item><b>Frescura 15</b>: ≤7 días 15, ≤14 12, ≤30 8, ≤60 4, más viejo 0; fecha futura, ausente o
///   inválida también 0.</item>
/// </list>
/// <c>IsEligible</c> = remoto y región cubierta. Veredicto: ≥80 StrongFit, ≥60 GoodFit, ≥45 Stretch, resto Skip.
/// Mismas entradas (con el mismo reloj) ⇒ mismo número.
/// </summary>
public sealed class MatchScorer : IMatchScorer
{
    /// <summary>
    /// Peso de skills que se considera "match completo" para los 40 puntos.
    ///
    /// El denominador no puede ser el peso de TODO el perfil: un perfil real tiene decenas de
    /// skills (el de Roque, 72), y ningún aviso las menciona todas. Normalizar contra ese total
    /// dejaba el techo práctico en ~10/40 y volvía inalcanzable el veredicto «Encaje fuerte».
    /// Un aviso remoto típico pide entre 8 y 15 tecnologías, así que se satura ahí: matchear ese
    /// bloque ya vale los 40 puntos, y por debajo el puntaje sigue siendo proporcional.
    /// </summary>
    public const double SkillMatchBudget = 15d;

    /// <summary>Tope de skills faltantes que se reportan, para que el reporte no se vuelva un muro.</summary>
    public const int MaxMissingSkills = 8;

    private const int SkillMax = 40;
    private const int TitleMax = 20;
    private const int RemoteMax = 15;

    private static readonly Regex MultiSpace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// Sufijo de versión al final de una skill ("19" en "React 19", "9 / 10" en ".NET 9 / 10").
    /// Exige un espacio previo para no comerse nombres como "Skill0".
    /// </summary>
    private static readonly Regex TrailingVersion = new(
        @"\s+v?\d+(?:\.\d+)?(?:\s*[/,+&-]\s*\d+(?:\.\d+)?)*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Palabras clave genéricas de rol: sirven para el match parcial (12 puntos).</summary>
    private static readonly string[] RoleKeywords =
    [
        "full stack", "fullstack", "full-stack", "developer", "desarrollador", "development",
        "backend", "back end", "back-end", "frontend", "software", "engineer", "engineer",
        ".net", "c#", "react", "dotnet", "programmer", "programador"
    ];

    private readonly Func<DateTimeOffset> _clock;

    /// <param name="clock">Reloj inyectable para que la frescura sea reproducible en tests.</param>
    public MatchScorer(Func<DateTimeOffset>? clock = null)
        => _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public MatchScore Score(JobPosting job, CandidateProfile profile)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(profile);

        var haystack = NormalizeText(
            string.Concat(
                job.Title, " ",
                job.Tags.Count > 0 ? string.Join(' ', job.Tags) : string.Empty, " ",
                job.DescriptionText ?? string.Empty));

        var skills = EvaluateSkills(haystack, profile);
        var titlePoints = EvaluateTitle(job.Title, profile);
        var remotePoints = EvaluateRemote(job);
        var seniorityPoints = EvaluateSeniority(job.Seniority);
        var freshnessPoints = EvaluateFreshness(job.PublishedAt);

        var total = Math.Clamp(
            skills.Points + titlePoints + remotePoints + seniorityPoints + freshnessPoints, 0, 100);

        return new MatchScore(
            Total: total,
            SkillPoints: skills.Points,
            TitlePoints: titlePoints,
            RemotePoints: remotePoints,
            SeniorityPoints: seniorityPoints,
            FreshnessPoints: freshnessPoints,
            MatchedSkills: skills.Matched,
            MissingSkills: skills.Missing,
            Verdict: VerdictFor(total),
            IsEligible: IsEligible(job));
    }

    // ---------------------------------------------------------------- elegibilidad y veredicto

    /// <summary>Remoto y con la región cubierta: Worldwide, LATAM, Americas, Argentina o Brazil.</summary>
    public static bool IsEligible(JobPosting job) =>
        job.IsRemote && CoversAnyTargetRegion(job);

    private static bool CoversAnyTargetRegion(JobPosting job) =>
        job.CoversRegion("Worldwide")
        || job.CoversRegion("LATAM")
        || job.CoversRegion("Americas")
        || job.CoversRegion("Argentina")
        || job.CoversRegion("Brazil");

    /// <summary>Veredicto por puntaje: ≥80 StrongFit, ≥60 GoodFit, ≥45 Stretch, resto Skip.</summary>
    public static FitVerdict VerdictFor(int total) => total switch
    {
        >= 80 => FitVerdict.StrongFit,
        >= 60 => FitVerdict.GoodFit,
        >= 45 => FitVerdict.Stretch,
        _ => FitVerdict.Skip
    };

    // ---------------------------------------------------------------- skills (40)

    private readonly record struct SkillEvaluation(int Points, IReadOnlyList<string> Matched, IReadOnlyList<string> Missing);

    private static SkillEvaluation EvaluateSkills(string haystack, CandidateProfile profile)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var matched = new List<string>();
        var missing = new List<(string Label, double Weight, int Order)>();
        double matchedWeight = 0;
        double totalWeight = 0;
        var order = 0;

        foreach (var group in profile.SkillGroups)
        {
            // Las habilidades blandas no se puntúan: no aparecen en las búsquedas técnicas y
            // ensuciarían el denominador (el tope de 40 puntos debe seguir siendo alcanzable).
            if (IsSoftSkillGroup(group.Title)) continue;

            foreach (var rawSkill in group.Items)
            {
                var display = rawSkill?.Trim() ?? string.Empty;
                if (display.Length == 0) continue;

                var canonical = Canonicalize(display);
                if (canonical.Length == 0) continue;
                if (!seen.Add(canonical)) continue;

                var weight = SkillWeight(canonical);
                totalWeight += weight;

                if (ContainsSkill(haystack, canonical))
                {
                    matchedWeight += weight;
                    matched.Add(display);
                }
                else
                {
                    missing.Add((display, weight, order));
                }

                order++;
            }
        }

        // El denominador es el peso total del perfil, pero saturado en el presupuesto de match:
        // así un perfil con 72 skills no exige que el aviso nombre las 72 para llegar a 40.
        var budget = Math.Min(totalWeight, SkillMatchBudget);
        var points = budget <= 0
            ? 0
            : (int)Math.Round(SkillMax * (Math.Min(matchedWeight, budget) / budget), MidpointRounding.AwayFromZero);

        points = Math.Clamp(points, 0, SkillMax);

        var topMissing = missing
            .OrderByDescending(m => m.Weight)
            .ThenBy(m => m.Order)
            .Take(MaxMissingSkills)
            .Select(m => m.Label)
            .ToList();

        return new SkillEvaluation(points, matched, topMissing);
    }

    /// <summary>Peso de una skill: las compuestas (dos o más tokens) pesan 1.5, las simples 1.0.</summary>
    private static double SkillWeight(string canonical) =>
        CountTokens(canonical) > 1 ? 1.5 : 1.0;

    private static bool IsSoftSkillGroup(string title) =>
        title.Contains("blanda", StringComparison.OrdinalIgnoreCase)
        || title.Contains("soft skill", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Forma canónica de una skill: minúsculas, sin versión al final ("react 19" → "react",
    /// ".net 9 / 10" → ".net"), sin espacios repetidos y con "csharp"/"c sharp" unificados en "c#".
    /// </summary>
    public static string Canonicalize(string skill)
    {
        if (string.IsNullOrWhiteSpace(skill)) return string.Empty;

        var text = MultiSpace.Replace(skill.Trim().ToLowerInvariant(), " ");
        text = text.Replace("c sharp", "c#").Replace("csharp", "c#");
        text = TrailingVersion.Replace(text, string.Empty).Trim();
        return MultiSpace.Replace(text, " ");
    }

    /// <summary>
    /// ¿El texto normalizado contiene la skill canónica? Compara carácter por carácter respetando
    /// límites de palabra, así "REST" no matchea dentro de "interest" y ".net" no matchea dentro de
    /// "asp.net". Los separadores internos (espacio, punto, guion, barra) son flexibles.
    /// </summary>
    public static bool ContainsSkill(string normalizedHaystack, string canonical)
    {
        if (normalizedHaystack.Length == 0 || canonical.Length == 0) return false;

        var pattern = new StringBuilder("(?<![a-z0-9])");
        var previousWasSeparator = false;

        foreach (var ch in canonical)
        {
            if (ch is ' ' or '.' or '-' or '_' or '/' or '\t' or ',')
            {
                previousWasSeparator = true;
                continue;
            }

            if (previousWasSeparator)
            {
                pattern.Append("[\\s._/,-]*");
                previousWasSeparator = false;
            }

            pattern.Append(Regex.Escape(ch.ToString()));
        }

        pattern.Append("(?![a-z0-9])");

        return Regex.IsMatch(normalizedHaystack, pattern.ToString(), RegexOptions.CultureInvariant);
    }

    /// <summary>Cantidad de bloques alfanuméricos: "react" → 1, "clean architecture" → 2, ".net" → 1.</summary>
    private static int CountTokens(string canonical)
    {
        var tokens = 0;
        var inside = false;

        foreach (var ch in canonical)
        {
            var isTokenChar = char.IsLetterOrDigit(ch) || ch is '#' or '+';
            if (isTokenChar && !inside)
            {
                tokens++;
                inside = true;
            }
            else if (!isTokenChar)
            {
                inside = false;
            }
        }

        return tokens;
    }

    // ---------------------------------------------------------------- título/rol (20)

    private static int EvaluateTitle(string jobTitle, CandidateProfile profile)
    {
        if (string.IsNullOrWhiteSpace(jobTitle)) return 0;

        var title = NormalizeText(jobTitle);

        foreach (var candidate in StrongRolePhrases(profile))
        {
            if (candidate.Length == 0) continue;
            if (ContainsSkill(title, candidate))
                return TitleMax;
        }

        foreach (var keyword in RoleKeywords)
        {
            var canonical = NormalizeText(keyword);
            if (canonical.Length == 0) continue;
            if (ContainsSkill(title, canonical))
                return 12;
        }

        return 0;
    }

    /// <summary>
    /// Frases de rol completo (match exacto, 20 puntos): los títulos preferidos del perfil más las
    /// combinaciones inequívocas de "full stack / .NET / software engineer" con "developer/engineer".
    /// Lo que queda fuera de esta lista se evalúa con <see cref="RoleKeywords"/> (parcial, 12 puntos).
    /// </summary>
    private static IEnumerable<string> StrongRolePhrases(CandidateProfile profile)
    {
        foreach (var title in profile.PreferredTitles)
        {
            var preferred = Canonicalize(NormalizeText(title));
            if (preferred.Length > 0) yield return preferred;
        }

        string[] combos =
        [
            "full stack developer", "full stack engineer",
            "fullstack developer", "fullstack engineer",
            "desarrollador full stack", "desarrollador fullstack",
            ".net developer", ".net engineer", "desarrollador .net",
            "software engineer", "software development engineer"
        ];

        foreach (var combo in combos)
        {
            var canonical = Canonicalize(NormalizeText(combo));
            if (canonical.Length > 0) yield return canonical;
        }
    }

    // ---------------------------------------------------------------- remoto y región (15)

    private static int EvaluateRemote(JobPosting job)
    {
        if (!job.IsRemote) return 0;

        var points = 8;
        if (CoversAnyTargetRegion(job)) points += 7;
        if (job.CoversRegion("Worldwide")) points += 3;

        return Math.Min(points, RemoteMax);
    }

    // ---------------------------------------------------------------- seniority (10)

    private static int EvaluateSeniority(SeniorityLevel seniority) => seniority switch
    {
        SeniorityLevel.Intern => 10,
        SeniorityLevel.Junior => 10,
        SeniorityLevel.Mid => 8,
        SeniorityLevel.Senior => 4,
        SeniorityLevel.Staff => 2,
        SeniorityLevel.Lead => 2,
        _ => 5
    };

    // ---------------------------------------------------------------- frescura (15)

    private int EvaluateFreshness(DateTimeOffset publishedAt)
    {
        if (publishedAt == default) return 0;

        var days = (_clock() - publishedAt).TotalDays;
        if (double.IsNaN(days) || double.IsInfinity(days)) return 0;
        if (days < 0) return 0;   // fecha futura: no se inventa nada, se descarta el punto
        if (days <= 7) return 15;
        if (days <= 14) return 12;
        if (days <= 30) return 8;
        if (days <= 60) return 4;
        return 0;
    }

    // ---------------------------------------------------------------- normalización de texto

    private static readonly Regex CSsharpPattern = new(@"c\s*sharp", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DotNetPattern = new(@"dot\s*net", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NextJsPattern = new(@"next\s*\.?\s*js", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ReactJsPattern = new(@"react\s*\.\s*js", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NodeJsPattern = new(@"node\s*\.?\s*js", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PostgresPattern = new(@"\bpostgres\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AspNetPattern = new(@"asp\s*\.?\s*net", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KubernetesPattern = new(@"k8s", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Normaliza un texto para comparar: minúsculas, sinónimos unificados
    /// ("csharp"/"c sharp" → "c#", "dotnet" → ".net", "next js" → "next.js", "postgres" → "postgresql")
    /// y espacios colapsados. Nunca lanza: cualquier entrada rara se degrada a texto plano.
    /// </summary>
    public static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var normalized = text.ToLowerInvariant();
        normalized = CSsharpPattern.Replace(normalized, "c#");
        normalized = DotNetPattern.Replace(normalized, ".net");
        normalized = NextJsPattern.Replace(normalized, "next.js");
        normalized = NodeJsPattern.Replace(normalized, "node.js");
        normalized = ReactJsPattern.Replace(normalized, "react");
        normalized = AspNetPattern.Replace(normalized, "asp.net");
        normalized = PostgresPattern.Replace(normalized, "postgresql");
        normalized = KubernetesPattern.Replace(normalized, "kubernetes");
        normalized = MultiSpace.Replace(normalized, " ");
        return normalized.Trim();
    }
}
