namespace JobHunter.Radar;

/// <summary>
/// Argumentos del radar. Todos tienen un valor por defecto sensato para que
/// <c>dotnet run --project tools/JobHunter.Radar</c> funcione sin parámetros.
/// </summary>
public sealed class RadarOptions
{
    /// <summary>Carpeta de datos de entrada (perfil y evidencia). Por defecto, <c>data/</c> del repo.</summary>
    public string? DataDirectory { get; private set; }

    /// <summary>Carpeta de salida del sitio. Por defecto, <c>site/</c>.</summary>
    public string OutputDirectory { get; private set; } = "site";

    public int MinScore { get; private set; } = 45;

    public int MaxResults { get; private set; } = 60;

    /// <summary>Desactiva una fuente por nombre (<c>--sin=RemoteOK</c>).</summary>
    public HashSet<string> DisabledSources { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool ShowHelp { get; private set; }

    public const string Usage = """
        JobHunter Radar — corre la búsqueda remota y genera un sitio estático.

        Uso:
          dotnet run --project tools/JobHunter.Radar -- [opciones]

        Opciones:
          --data-dir=<ruta>     carpeta con profile.json / github.json / linkedin.json (default: <repo>/data)
          --out=<ruta>          carpeta de salida del sitio (default: site)
          --min-score=<0-100>   puntaje mínimo para publicar un aviso (default: 45)
          --max-results=<n>     cantidad máxima de avisos en el sitio (default: 60)
          --sin=<Fuente>        desactiva una fuente; se puede repetir (Remotive, Jobicy, Arbeitnow, Himalayas, RemoteOK)
          -h, --help            muestra esta ayuda
        """;

    public static RadarOptions Parse(string[] args)
    {
        var options = new RadarOptions();

        foreach (var arg in args)
        {
            if (arg is "-h" or "--help")
            {
                options.ShowHelp = true;
                continue;
            }

            if (!arg.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Argumento desconocido: {arg}");

            var separator = arg.IndexOf('=');
            var name = separator < 0 ? arg[2..] : arg[2..separator];
            var value = separator < 0 ? string.Empty : arg[(separator + 1)..];

            switch (name.ToLowerInvariant())
            {
                case "data-dir":
                    options.DataDirectory = Require(value, name);
                    break;

                case "out":
                    options.OutputDirectory = Require(value, name);
                    break;

                case "min-score":
                    options.MinScore = Math.Clamp(ParseInt(value, name), 0, 100);
                    break;

                case "max-results":
                    options.MaxResults = Math.Clamp(ParseInt(value, name), 1, 500);
                    break;

                case "sin":
                    options.DisabledSources.Add(Require(value, name));
                    break;

                default:
                    throw new ArgumentException($"Opción desconocida: --{name}");
            }
        }

        return options;
    }

    private static string Require(string value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException($"La opción --{name} necesita un valor (usá --{name}=<valor>).")
            : value.Trim();

    private static int ParseInt(string value, string name) =>
        int.TryParse(value, out var parsed)
            ? parsed
            : throw new ArgumentException($"La opción --{name} espera un número, no «{value}».");
}
