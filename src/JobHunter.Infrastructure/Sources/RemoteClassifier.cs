using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using JobHunter.Domain;

namespace JobHunter.Infrastructure.Sources;

/// <summary>Resultado de clasificar un aviso: todo lo que <see cref="JobPosting"/> necesita al respecto.</summary>
public sealed record RemoteVerdict(
    bool IsRemote,
    RemoteScope Scope,
    IReadOnlyList<string> Regions,
    SeniorityLevel Seniority)
{
    public static readonly RemoteVerdict Unknown = new(false, RemoteScope.Unknown, [], SeniorityLevel.Unknown);
}

/// <summary>
/// Clasificación remoto / región / seniority a partir del texto del aviso.
///
/// Reglas (deterministas, sin scoring difuso):
/// <list type="bullet">
/// <item>Marca negativa (<c>on-site</c>, <c>onsite</c>, <c>on site</c>, <c>hybrid</c>, <c>presencial</c>,
///       <c>en oficina</c>, <c>in office</c>) ⟹ <c>IsRemote=false</c>. La marca negativa gana siempre:
///       "remote-first hybrid" o "remote + 2 días en oficina" no son puestos 100% remotos.</item>
/// <item>Marca positiva (<c>remote</c>, <c>remoto</c>, <c>anywhere</c>, <c>distributed</c>,
///       <c>work from home</c>, <c>teletrabajo</c>) ⟹ <c>IsRemote=true</c>.</item>
/// <item><c>sourceSaysRemote</c> sólo decide cuando el texto no trae ninguna marca. Lo usan los boards
///       cuyo feed es exclusivamente remoto (Jobicy, RemoteOK, Remotive), donde no repetir la palabra
///       "remote" no significa que el puesto sea presencial.</item>
/// </list>
///
/// La región se busca primero en título+ubicación y sólo si allí no hay señal se cae a la descripción:
/// las descripciones nombran países de clientes/oficinas y ensuciarían la clasificación.
///
/// Excepción a lo anterior: el <b>requisito explícito de huso horario</b> ("must overlap 4 hours with
/// UTC+2", "CET working hours") se busca siempre, en título/ubicación y también en la descripción,
/// porque condiciona más que la lista de países que publica el board. Cuando aparece, el Scope es
/// <see cref="RemoteScope.GlobalTimezones"/> y "Anywhere/Worldwide" deja de usarse para el Scope (un
/// aviso que exige coincidir con un huso no está abierto a cualquier hora).
///
/// Los tokens cortos y ambiguos (US, UK, GB, EU, EST, CET, IST…) se validan en mayúsculas sobre el texto
/// original: en minúsculas "us" es un pronombre inglés, "ist" es el verbo ser en alemán y "eu" es "yo"
/// en portugués.
/// </summary>
public static class RemoteClassifier
{
    private const RegexOptions Opts =
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private const RegexOptions UpperOpts = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    // ---------------- remoto ----------------
    //
    // La detección trabaja a nivel de cláusula, no sobre el documento entero. Motivo: los avisos reales
    // mezclan la modalidad del puesto con beneficios ("onsite gyms"), etiquetas de LinkedIn ("#li-hybrid")
    // y rangos salariales ("onsite at our headquarters"). Un match global de "hybrid"/"onsite" sobre todo
    // el texto descarta puestos genuinamente remotos (se midió: 4 de 106 avisos de Jobicy).

    /// <summary>Marcas negativas inequívocas: no dependen de contexto.</summary>
    private static readonly Regex NegativeAlways = new(
        @"\bpresencial(es)?\b|\ben\s+oficina\b|\bin[\s-]?office\b" +
        @"|\b(no|not|non)[\s-]?remote\b|\bno\s+es\s+remot[oa]\b",
        Opts);

    /// <summary>"on-site"/"onsite"/"on site": declara modalidad salvo que siga un sustantivo de instalación.</summary>
    private static readonly Regex NegativeOnSite = new(@"\bon[\s-]?site\b|\bonsite\b", Opts);

    /// <summary>"hybrid": declara modalidad salvo que califique un sustantivo técnico ("hybrid tables").</summary>
    private static readonly Regex NegativeHybrid = new(@"\bhybrid\b", Opts);

    /// <summary>Etiquetas de LinkedIn (#li-remote, #li-hybrid, #li-onsite): no son declaraciones de modalidad.</summary>
    private static readonly Regex LinkedInTag = new(@"#\s?li[\s-]?[a-z]+", Opts);

    /// <summary>
    /// Instalaciones del edificio y visitas a terceros: "onsite gym", "on-site customer observation" son
    /// beneficios o viajes, no la modalidad del puesto.
    /// </summary>
    private static readonly Regex FacilityAfterMatch = new(
        @"\G\s+(?:gym|gyms|gymnasiums?|fitness|studios?|parking|cafeterias?|caf[eé]s?|canteens?|kitchens?|" +
        @"restaurants?|childcare|child[\s-]?care|daycare|clinics?|nurses?|wellness|massage|meals?|lunches?|" +
        @"showers?|amenities|facilit(?:y|ies)|salons?|barbers?|pharmac(?:y|ies)|doctors?|" +
        @"customers?|clients?|prospects?|partners?|vendors?|suppliers?|visits?|meetings?|events?)\b",
        Opts);

    /// <summary>Sustantivos técnicos que pueden acompañar a "hybrid" sin hablar de modalidad laboral.</summary>
    private static readonly Regex TechNounAfterMatch = new(
        @"\G\s+(?:tables?|cloud|cloud[\s-]?native|search|data|databases?|storage|apps?|applications?|mobile|" +
        @"rendering|encryption|cache|caching|architectures?|clusters?|infrastructure|query|queries|index(?:es)?|" +
        @"analytics|transactional|workloads?|deployments?|flavou?rs?)\b",
        Opts);

    /// <summary>
    /// Enumeración de flexibilidad: "remote or hybrid", "hybrid and remote options". Habla de dos opciones
    /// disponibles, con lo cual el puesto admite trabajo remoto. Se distingue de "remote-first hybrid
    /// environment", donde "hybrid" califica al puesto y no hay alternativa.
    /// </summary>
    private static readonly Regex FlexibleEnumeration = new(
        @"\bremote(ly)?\b[^.;!?]{0,40}?\b(or|and|&|/)\b[^.;!?]{0,40}?\b(hybrid|on[\s-]?site|onsite|office)\b" +
        @"|\b(hybrid|on[\s-]?site|onsite)\b[^.;!?]{0,40}?\b(or|and|&|/)\b[^.;!?]{0,40}?\bremote\b",
        Opts);

    /// <summary>"distributed" cuenta como remoto salvo cuando describe sistemas distribuidos.</summary>
    private static readonly Regex PositiveRemote = new(
        @"\bremote(ly)?\b|\bremot[oa]s?\b|\banywhere\b|\bteletrabajo\b|\bwfh\b|\btelecommut\w*\b" +
        @"|\bwork\s+from\s+(home|anywhere)\b" +
        @"|\bdistributed\b(?!\s+(systems?|architectures?|computing|databases?|storage|cache|queues?|" +
        @"tracing|transactions?|ledgers?|consensus|services?|applications?|processing|workloads?|" +
        @"infrastructure|locking|state|replicas?)\b)",
        Opts);

    /// <summary>Corte de cláusulas: fin de oración, punto y coma, viñetas y saltos de línea.</summary>
    private static readonly Regex ClauseSeparator = new(@"[.;!?•·|\r\n]+|\s-\s", Opts);

    // ---------------- seniority ----------------
    // Orden = especificación: el primer match gana ("Senior Staff Engineer" ⇒ Senior, porque el título
    // dice senior explícitamente).

    // "entry-level" se mapea a Junior y no a Intern: en el mercado es un puesto full-time para quien no
    // tiene experiencia previa (recién recibido), mientras que Intern/pasante es un programa de estudios
    // con fecha de fin. Los boards (Jobicy, Himalayas) usan "Entry-level" justamente en ese sentido.
    private static readonly (Regex Pattern, SeniorityLevel Level)[] SeniorityRules =
    [
        (new Regex(@"\bintern(ship)?s?\b|\btrainee\b|\bpasante\b|\bpracticante\b|\bapprentice\b", Opts), SeniorityLevel.Intern),
        (new Regex(@"\bentry[\s-]?level\b|\bjunior\b|\bjr\b", Opts), SeniorityLevel.Junior),
        (new Regex(@"\bsenior\b|\bsr\b", Opts), SeniorityLevel.Senior),
        (new Regex(@"\bstaff\b|\bprincipal\b", Opts), SeniorityLevel.Staff),
        (new Regex(@"\blead\b|\bleader\b|\bhead\b|\bmanager\b|\bdirector\b|\bvp\b|\bchief\b|\barchitect\b", Opts), SeniorityLevel.Lead)
    ];

    private static readonly Regex MidLevelSignal = new(@"\bmid[\s-]?level\b|\bintermediate\b", Opts);

    // ---------------- regiones ----------------

    /// <summary>
    /// Regla de región. <paramref name="Pattern"/> se evalúa sobre el texto normalizado (minúsculas, sin
    /// acentos); <paramref name="UpperAbbrev"/> sobre el texto original exigiendo mayúsculas.
    /// <c>Precedence</c> decide el <see cref="RemoteScope"/> (menor gana) y <c>CanonicalOrder</c> ordena
    /// <c>Regions</c> según la lista canónica de AGENTS.md.
    /// </summary>
    private sealed record RegionRule(
        string Canonical,
        RemoteScope Scope,
        int Precedence,
        int CanonicalOrder,
        Regex? Pattern = null,
        Regex? UpperAbbrev = null);

    private static Regex Upper(string alternation) =>
        new($@"(?<![A-Za-z0-9])(?:{alternation})(?![A-Za-z0-9])", UpperOpts);

    /// <summary>Husos horarios estadounidenses: implican Americas además de GlobalTimezones.</summary>
    private const string UsTimeZoneAbbrev = @"EST|EDT|PST|PDT|CST|CDT|MST|MDT";

    /// <summary>Abreviaturas de huso que sólo se aceptan en mayúsculas (en minúsculas son otra palabra).</summary>
    private const string TimeZoneAbbrev =
        @"UTC|GMT|CET|CEST|WET|WEST|EET|EEST|BST|AEST|ACST|AWST|JST|KST|SGT|HKT|NZST|NZDT|IST|" + UsTimeZoneAbbrev;

    /// <summary>
    /// Señal de huso en el texto ("timezones", "UTC", "overlap", "GMT"). Por precedencia le gana a
    /// Europe/APAC/país y pierde con Worldwide/LATAM/Americas. Además existe el camino del
    /// <b>requisito explícito</b> (<see cref="TimezoneOverlapRequirement"/> y
    /// <see cref="TimezoneAbbrevRequirement"/>), que sí puede imponerse sobre Worldwide, Europa o un
    /// país: "CET working hours" es una condición del puesto, no una mención al pasar.
    /// </summary>
    private static readonly RegionRule GlobalTimezonesRule = new(
        "GlobalTimezones", RemoteScope.GlobalTimezones, 4, 5,
        new Regex(@"\btime\s?zones?\b|\btimezones?\b|\boverlap\w*\b|\butc\b|\bgmt\b|\bany\s+time\s?zone\b" +
                  @"|\bworking\s+hours\s+overlap\b", Opts),
        Upper(TimeZoneAbbrev + @"|\+0?[0-9](:[0-9]{2})?|-0?[0-9](:[0-9]{2})?"));

    /// <summary>
    /// Requisito explícito de huso horario. Tres formas, todas con contexto:
    /// <list type="bullet">
    /// <item>"overlap" junto a una magnitud de tiempo: "must overlap 4 hours", "working hours overlap".</item>
    /// <item>"any time zone".</item>
    /// <item>Huso concreto junto a "working/business/core hours" o a "overlap": "CET working hours",
    ///       "must overlap CET".</item>
    /// </list>
    /// Queda afuera la mención suelta ("we log timestamps in UTC", "you will overlap with the team"):
    /// eso no condiciona el horario del puesto y no debe pisar la región que sí declara el aviso.
    /// </summary>
    private static readonly Regex TimezoneOverlapRequirement = new(
        @"\boverlap\w*\b[^.;!?]{0,30}?\b(?:hours?|hrs?|time\s?zones?|timezones?)\b" +
        @"|\b(?:hours?|hrs?|time\s?zones?|timezones?)\b[^.;!?]{0,30}?\boverlap\w*\b" +
        @"|\bany\s+time\s?zones?\b", Opts);

    /// <summary>Huso concreto junto a "overlap" o a "... hours": "must overlap CET", "CET working hours".</summary>
    private static readonly Regex TimezoneAbbrevRequirement = new(
        $@"(?<![A-Za-z0-9])(?:{TimeZoneAbbrev})(?![A-Za-z0-9])[^.;!?]{{0,40}}?" +
        @"\b(?:overlap\w*|(?:working|business|core|office)\s+hours)\b" +
        $@"|\b(?:overlap\w*|(?:working|business|core|office)\s+hours)\b[^.;!?]{{0,40}}?" +
        $@"(?<![A-Za-z0-9])(?:{TimeZoneAbbrev})(?![A-Za-z0-9])",
        UpperOpts);

    private static readonly RegionRule[] RegionRules =
    [
        new("Worldwide", RemoteScope.Worldwide, 1, 0,
            new Regex(@"\banywhere\b|\bworld[\s-]?wide\b|\bglobal(ly)?\b|\ball\s+locations\b|\bany\s+location\b" +
                      @"|\ball\s+countries\b|\binternational\b", Opts)),

        new("LATAM", RemoteScope.Latam, 2, 1,
            new Regex(@"\blatam\b|\blatin[\s-]?america\w*\b|\bsouth[\s-]?america\w*\b|\bargentina\w*\b" +
                      @"|\bbrasil\b|\bbrazil\w*\b|\bchile\w*\b|\bcolombia\w*\b|\bmexico\b|\bperu\w*\b|\buruguay\w*\b", Opts)),

        new("Americas", RemoteScope.Americas, 3, 2,
            new Regex(@"\bamericas?\b|\bnorth[\s-]?america\w*\b|\bsouth[\s-]?america\w*\b|\busa\b|\bu\.s\.a?\.?\b" +
                      @"|\bunited[\s-]?states\b|\bcanada\b|\bus[\s-]?(only|based|remote|time)\b", Opts),
            Upper(@"US|USA|U\.S\.A?|" + UsTimeZoneAbbrev)),

        new("Europe", RemoteScope.Europe, 5, 3,
            new Regex(@"\beurope(an)?\b|\bemea\b|\beuropean[\s-]union\b", Opts),
            Upper(@"EU")),

        new("APAC", RemoteScope.Apac, 6, 4,
            new Regex(@"\bapac\b|\basia(n)?\b|\baustralia(n)?\b|\bindia(n)?\b|\bsingapore\b|\bnew[\s-]zealand\b" +
                      @"|\bphilippines\b|\bvietnam\b|\bjapan(ese)?\b|\bkorea(n)?\b|\bhong\s?kong\b|\bindonesia(n)?\b", Opts)),

        GlobalTimezonesRule,

        new("Argentina", RemoteScope.CountrySpecific, 7, 6, new Regex(@"\bargentina\w*\b", Opts)),
        new("Brazil", RemoteScope.CountrySpecific, 7, 7, new Regex(@"\bbrasil\b|\bbrazil\w*\b", Opts)),
        new("Mexico", RemoteScope.CountrySpecific, 7, 8, new Regex(@"\bmexico\b|\bmexican\w*\b", Opts)),
        new("Chile", RemoteScope.CountrySpecific, 7, 9, new Regex(@"\bchile\w*\b", Opts)),
        new("Colombia", RemoteScope.CountrySpecific, 7, 10, new Regex(@"\bcolombia\w*\b", Opts)),
        new("Peru", RemoteScope.CountrySpecific, 7, 11, new Regex(@"\bperu\w*\b", Opts)),
        new("Uruguay", RemoteScope.CountrySpecific, 7, 12, new Regex(@"\buruguay\w*\b", Opts)),

        new("USA", RemoteScope.CountrySpecific, 7, 13,
            new Regex(@"\busa\b|\bu\.s\.a?\.?\b|\bunited[\s-]?states\b|\bus[\s-]?(only|based|remote|time)\b", Opts),
            Upper(@"US|USA|U\.S\.A?")),

        new("Canada", RemoteScope.CountrySpecific, 7, 14, new Regex(@"\bcanada\b|\bcanadian\b", Opts)),

        new("United Kingdom", RemoteScope.CountrySpecific, 7, 15,
            new Regex(@"\bunited[\s-]?kingdom\b|\bengland\b|\bgreat[\s-]britain\b|\buk[\s-]?(only|based|remote|time)\b", Opts),
            Upper(@"UK|U\.K\.?|GB")),

        new("Germany", RemoteScope.CountrySpecific, 7, 16,
            new Regex(@"\bgerman(y|s)?\b|\bdeutschland\b|\balemania\b", Opts)),

        new("Spain", RemoteScope.CountrySpecific, 7, 17,
            new Regex(@"\bspain\b|\bespana\b|\bespanol\b", Opts)),

        new("India", RemoteScope.CountrySpecific, 7, 18, new Regex(@"\bindia\b|\bindian\b", Opts)),
        new("Australia", RemoteScope.CountrySpecific, 7, 19, new Regex(@"\baustralia\b|\baustralian\b", Opts))
    ];

    /// <summary>
    /// Países concretos fuera de la lista canónica: no generan entrada en <c>Regions</c> (la lista es
    /// cerrada) pero sí fijan <see cref="RemoteScope.CountrySpecific"/>.
    /// </summary>
    private static readonly Regex OtherCountry = new(
        @"\bfrance\b|\bfrench[\s-]office\b|\bnetherlands\b|\bpoland\b|\bportugal\b|\bireland\b|\bitaly\b" +
        @"|\buae\b|\bunited[\s-]arab[\s-]emirates\b|\bsaudi\b|\bisrael\b|\bswitzerland\b|\bsweden\b" +
        @"|\bnorway\b|\bdenmark\b|\bfinland\b|\bbelgium\b|\baustria\b|\bczech\b|\bromania\b|\bgreece\b" +
        @"|\bturkey\b|\bsouth[\s-]africa\b|\bnew[\s-]zealand\b|\bphilippines\b|\bmalaysia\b|\bthailand\b" +
        @"|\bargentinian\b|\bcolombian\b|\bchilean\b|\bperuvian\b|\buruguayan\b|\bvenezuela\b|\becuador\b" +
        @"|\bguatemala\b|\bcosta[\s-]rica\b|\bpanama\b|\bbolivia\b|\bparaguay\b|\bcuba\b|\bdominican\b" +
        @"|\bcroatia\b|\bserbia\b|\bbulgaria\b|\bhungary\b|\bslovakia\b|\bslovenia\b|\bukraine\b|\brussia\b" +
        @"|\bkazakhstan\b|\bgeorgia\b|\barmenia\b|\bazerbaijan\b|\bchina\b|\bchinese\b|\btaiwan\b|\bkorea\b",
        Opts);

    /// <summary>Un aviso "Worldwide" está abierto en todas las regiones: se refleja la cobertura derivada.</summary>
    private static readonly string[] WorldwideCoverage = ["Worldwide", "LATAM", "Americas", "Europe", "APAC"];

    // ---------------- API pública ----------------

    /// <summary>
    /// Clasifica un aviso. <paramref name="sourceSaysRemote"/> lo aportan los boards cuyo feed es
    /// exclusivamente remoto, para no perder avisos cuyo texto no repite la palabra "remote".
    /// <paramref name="extraRegions"/> permite sumar señales que el board ya estructuró (p. ej. <c>jobGeo</c>).
    /// </summary>
    public static RemoteVerdict Classify(
        string? title,
        string? location = null,
        string? description = null,
        string? jobLevel = null,
        bool? sourceSaysRemote = null,
        IEnumerable<string>? extraRegions = null)
    {
        var isRemote = DetectIsRemote(title, location, description, sourceSaysRemote);
        var (scope, regions) = DetectScopeAndRegions(title, location, description, extraRegions);
        var seniority = DetectSeniority(title, jobLevel);
        return new RemoteVerdict(isRemote, scope, regions, seniority);
    }

    /// <summary>¿Es remoto? La marca negativa gana; sin marcas decide <paramref name="sourceSaysRemote"/>.</summary>
    public static bool DetectIsRemote(
        string? title,
        string? location = null,
        string? description = null,
        bool? sourceSaysRemote = null)
    {
        // Basta el comienzo de la descripción: la modalidad se declara en el encabezado del aviso.
        var text = Normalize(JsonSafe.Join(" ", title, location, Truncate(description, 8000)));

        if (HasNegativeSignal(text)) return false;
        if (PositiveRemote.IsMatch(text)) return true;

        return sourceSaysRemote ?? false;
    }

    /// <summary>
    /// ¿Hay una marca negativa real? Se evalúa cláusula por cláusula:
    /// <list type="number">
    /// <item>Las marcas inequívocas (<c>presencial</c>, <c>en oficina</c>, <c>in office</c>, <c>non-remote</c>)
    ///       cuentan en cualquier parte.</item>
    /// <item><c>on-site</c>/<c>onsite</c> no cuenta si califica una instalación ("onsite gyms").</item>
    /// <item><c>hybrid</c> no cuenta si califica un sustantivo técnico ("hybrid tables") ni si aparece en una
    ///       enumeración de flexibilidad ("remote or hybrid", "hybrid and remote options"), que implica que
    ///       el remoto es una opción válida.</item>
    /// </list>
    /// Una cláusula que enumera flexibilidad no puede, ella sola, descalificar el aviso.
    /// </summary>
    private static bool HasNegativeSignal(string normalizedText)
    {
        var text = normalizedText;
        if (LinkedInTag.IsMatch(text)) text = LinkedInTag.Replace(text, " ");

        if (NegativeAlways.IsMatch(text)) return true;

        var clauses = ClauseSeparator.Split(text);
        foreach (var clause in clauses)
        {
            if (string.IsNullOrWhiteSpace(clause)) continue;
            if (FlexibleEnumeration.IsMatch(clause)) continue; // "remote or hybrid" ⇒ admite remoto

            foreach (Match match in NegativeOnSite.Matches(clause))
                if (!FacilityAfterMatch.IsMatch(clause, match.Index + match.Length))
                    return true;

            foreach (Match match in NegativeHybrid.Matches(clause))
                if (!TechNounAfterMatch.IsMatch(clause, match.Index + match.Length))
                    return true;
        }

        return false;
    }

    /// <summary>Atajo para un blob de texto ya armado.</summary>
    public static bool IsRemoteText(string? text) => DetectIsRemote(text, null, null, null);

    /// <summary>Regiones canónicas detectadas, sin duplicados y en el orden de la lista canónica.</summary>
    public static IReadOnlyList<string> DetectRegions(
        string? title,
        string? location = null,
        string? description = null,
        IEnumerable<string>? extraRegions = null) =>
        DetectScopeAndRegions(title, location, description, extraRegions).Regions;

    public static RemoteScope DetectScope(
        string? title,
        string? location = null,
        string? description = null,
        IEnumerable<string>? extraRegions = null) =>
        DetectScopeAndRegions(title, location, description, extraRegions).Scope;

    /// <summary>
    /// Seniority: primero el título, después el <paramref name="jobLevel"/> del board. Sin señales queda
    /// <see cref="SeniorityLevel.Unknown"/> (no se asume "mid" por defecto).
    /// </summary>
    public static SeniorityLevel DetectSeniority(string? title, string? jobLevel = null)
    {
        var primary = Normalize(title);
        foreach (var (pattern, level) in SeniorityRules)
            if (pattern.IsMatch(primary))
                return level;

        var secondary = Normalize(jobLevel);
        if (secondary.Length == 0) return SeniorityLevel.Unknown;

        foreach (var (pattern, level) in SeniorityRules)
            if (pattern.IsMatch(secondary))
                return level;

        return MidLevelSignal.IsMatch(secondary) ? SeniorityLevel.Mid : SeniorityLevel.Unknown;
    }

    /// <summary>HTML → texto plano sin librerías externas (saca script/style, tags y decodifica entidades).</summary>
    public static string ToPlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        // Se decodifica antes y después de quitar tags: hay HTML con tags escapados.
        var text = ScriptOrStyleBlock.Replace(html, " ");
        text = WebUtility.HtmlDecode(text);
        text = HtmlTag.Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        return WhitespaceRun.Replace(text, " ").Trim();
    }

    /// <summary>Minúsculas, sin acentos, con guiones/espacios normalizados y espacios colapsados.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;

            builder.Append(ch switch
            {
                '\u00a0' or '\u2007' or '\u202f' or '\u2009' => ' ',
                '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2212' => '-',
                '\u2018' or '\u2019' or '\u02bc' => '\'',
                '\u201c' or '\u201d' => '"',
                _ => char.ToLowerInvariant(ch)
            });
        }

        return WhitespaceRun.Replace(builder.ToString(), " ").Trim();
    }

    // ---------------- implementación ----------------

    private static (RemoteScope Scope, IReadOnlyList<string> Regions) DetectScopeAndRegions(
        string? title,
        string? location,
        string? description,
        IEnumerable<string>? extraRegions)
    {
        var fromBoard = (extraRegions ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).ToArray();
        var headline = JsonSafe.Join(" ", title, location);

        // Paso 1: título + ubicación (señal confiable). Paso 2: descripción, sólo como respaldo.
        var hits = MatchRules(headline);
        var normalizedHeadline = Normalize(headline);
        var fallback = hits.Count == 0 ? Truncate(description, 6000) : null;
        if (fallback is not null) hits = MatchRules(fallback);
        if (hits.Count == 0 && fromBoard.Length > 0) hits = MatchRules(string.Join(" ", fromBoard));

        // El requisito de huso se evalúa sobre el aviso completo, no sólo como respaldo: un "Anywhere" o
        // una lista de países en el encabezado no contradicen un "must overlap CET" en la descripción.
        var timezoneRequirement = HasTimezoneRequirement(headline, description, fromBoard);
        if (timezoneRequirement && hits.TrueForAll(rule => rule.Canonical != "GlobalTimezones"))
            hits.Add(GlobalTimezonesRule);

        if (hits.Count == 0)
        {
            var genericCountryScope = OtherCountry.IsMatch(normalizedHeadline) ||
                                      (fallback is not null && OtherCountry.IsMatch(Normalize(fallback)))
                ? RemoteScope.CountrySpecific
                : RemoteScope.Unknown;

            return (genericCountryScope, []);
        }

        // Con requisito de huso, el alcance es GlobalTimezones: el aviso no está abierto a cualquier
        // hora, aunque el board liste "Anywhere", Europa o un país. La excepción son LATAM y Americas:
        // son las restricciones geográficas que definen elegibilidad para el perfil, así que si el aviso
        // las declara, la geografía manda sobre el horario.
        var hardGeography = hits.Any(rule => rule.Scope is RemoteScope.Latam or RemoteScope.Americas);
        var scope = timezoneRequirement && !hardGeography
            ? RemoteScope.GlobalTimezones
            : hits
                .OrderBy(rule => rule.Precedence)
                .ThenBy(rule => rule.CanonicalOrder)
                .First()
                .Scope;

        // "GlobalTimezones" no es una región de la lista canónica: vive en el Scope. Si se colara en
        // Regions, CoversRegion("LATAM") daría false para un aviso de husos, que es justo lo contrario.
        var ordered = hits
            .Where(rule => rule.Canonical != "GlobalTimezones")
            .DistinctBy(rule => rule.Canonical)
            .OrderBy(rule => rule.CanonicalOrder)
            .ToList();

        var regions = ordered.Any(rule => rule.Canonical == "Worldwide")
            ? WorldwideCoverage.ToList()
            : ordered.Select(rule => rule.Canonical).ToList();

        return (scope, regions);
    }

    /// <summary>
    /// ¿El aviso exige coincidir con un huso horario? Vale el texto completo (encabezado, descripción y
    /// lo que haya estructurado el board). Un listado de países que dice "European timezones" no alcanza:
    /// hace falta un requisito de solapamiento o un huso concreto junto a la jornada laboral.
    /// </summary>
    private static bool HasTimezoneRequirement(
        string headline,
        string? description,
        IReadOnlyList<string> fromBoard)
    {
        var text = JsonSafe.Join(" ", headline, Truncate(description, 6000), string.Join(" ", fromBoard));
        if (text.Length == 0) return false;

        return TimezoneOverlapRequirement.IsMatch(Normalize(text)) || TimezoneAbbrevRequirement.IsMatch(text);
    }

    private static List<RegionRule> MatchRules(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return [];

        var normalized = Normalize(rawText);
        var hits = new List<RegionRule>();

        foreach (var rule in RegionRules)
        {
            var matched = (rule.Pattern is not null && rule.Pattern.IsMatch(normalized))
                          || (rule.UpperAbbrev is not null && rule.UpperAbbrev.IsMatch(rawText));

            if (matched) hits.Add(rule);
        }

        return hits;
    }

    private static string Truncate(string? text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : (text.Length <= max ? text : text[..max]);

    private static readonly Regex ScriptOrStyleBlock = new(
        @"<(script|style)\b[^>]*>.*?</\1\s*>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex HtmlTag = new(@"<[^>]{0,400}>", RegexOptions.Compiled);

    private static readonly Regex WhitespaceRun = new(@"\s+", RegexOptions.Compiled);
}
