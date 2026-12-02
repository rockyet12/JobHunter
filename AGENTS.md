# JobHunter — reglas para agentes

Buscador de empleos **solo remotos** para el perfil de Roque J. Rivas (Full Stack .NET + React).

## Arquitectura fija
- `src/JobHunter.Domain` — entidades (YA ESCRITAS, NO MODIFICAR sin coordinación)
- `src/JobHunter.Application` — contratos (YA ESCRITOS) + casos de uso
- `src/JobHunter.Infrastructure` — implementaciones (fuentes HTTP, SQLite, perfil, scoring)
- `src/JobHunter.Web` — Minimal API + UI en wwwroot
- `tools/` — extractor de perfil desde ~/portfolio, generador de reportes

## Contratos congelados (no cambies firmas, agrega si necesitás)
- `IJobSource`, `IProfileProvider`, `IMatchScorer`, `IJobStore`, `IReportWriter`, `IProfileEnricher`
- `JobPosting`, `CandidateProfile`, `MatchScore`, `ScoredJob`, `SearchReport`
- `GitHubSnapshot`, `LinkedInSnapshot`, `RepositoryEvidence` (evidencia externa del perfil)

## Evidencia externa (GitHub / LinkedIn)
- `tools/github.mjs` → `data/github.json` con la foto pública de GitHub (`GitHubSnapshot`).
- `tools/linkedin.mjs` → `data/linkedin.json` desde un export local del candidato (`LinkedInSnapshot`).
  Nunca se scrapea LinkedIn: sólo se lee el export oficial.
- Los `IProfileEnricher` (`GitHubEnricher`, `LinkedInEnricher`) fusionan esas fotos al perfil al
  puntuar. Si el archivo no existe o está roto, el perfil queda intacto: la búsqueda nunca se cae.

## Reglas de producto
1. SOLO trabajos remotos. Se descarta lo on-site/híbrido.
2. Elegible = remoto Y región cubierta (Worldwide, LATAM, Americas, GlobalTimezones, Argentina/Brasil).
3. Nunca inventar datos: si falta salario o fecha, queda vacío.
4. Reportes en español.
5. Sin atribución de IA en commits.

## Verificación obligatoria antes de reportar
- `dotnet build` del proyecto que tocaste, sin warnings nuevos.
- `dotnet test` del proyecto de test asignado.

## Contrato de coordinación (obligatorio)

### Registro DI (cada agente expone SOLO su extensión)
- `Infrastructure/Sources/SourcesRegistration.cs` → `AddJobSources(this IServiceCollection, JobSourceOptions)` — Agente A
- `Infrastructure/Core/CoreRegistration.cs` → `AddJobHunterCore(this IServiceCollection, IConfiguration)` — Agente B
  (registra IProfileProvider, IMatchScorer, IJobStore, IReportWriter, SearchRunner + SearchOptions)
- `Web/Program.cs` llama ambas y `MapJobHunterEndpoints()`. — Agente C

### Endpoints (Agente C los implementa; A y B no tocan Web)
- `GET /api/health` → `{ status, sources: string[] }`
- `GET /api/profile` → `CandidateProfile`
- `GET /api/search?minScore=45&maxResults=40` → `SearchReport`
- `GET /api/jobs?limit=50` → `JobPosting[]` desde IJobStore
- `GET /api/report?format=md|html|json&minScore=45` → archivo en `data/reports/` + URL de descarga
- `POST /api/report` igual, devuelve `{ file, url }`

### Rutas de datos (Agente B implementa `RepoPaths`)
- Env `JOBHUNTER_DATA_DIR`; si no, subir directorios hasta encontrar `JobHunter.slnx` y usar `<root>/data`.

### Clasificación remoto/región (Agente A la produce en cada JobPosting)
- `IsRemote=false` si el texto dice on-site/hybrid/oficina presencial.
- `RemoteScope`: Worldwide («anywhere», «global», «worldwide»), GlobalTimezones, Latam, Americas, Europe, Apac, CountrySpecific.
- `Regions`: palabras canónicas — `Worldwide`, `LATAM`, `Americas`, `Europe`, `APAC`, `Argentina`, `Brazil`, etc.

### Rubrica de scoring (Agente B)
- Total 0–100: skills 40, título/rol 20, remoto+región 15, seniority 10, frescura 15.
- `IsEligible` = IsRemote && (cubre Worldwide | LATAM | Americas | Argentina | Brazil).
- Verdict: ≥80 StrongFit, ≥60 GoodFit, ≥45 Stretch, resto Skip.
- Nunca inventar salario ni fecha: usar null/“—”.
