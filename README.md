# JobHunter

Buscador de empleos **100% remotos** que lee el portfolio real de [Roque J. Rivas](https://rockyet12.github.io/portfolio/), consulta varias bolsas de trabajo remotas, puntúa cada oferta de 0 a 100 contra su perfil y entrega un reporte accionable para postularse.

Sólo se consideran puestos remotos cuya región cubra LATAM, Americas, Worldwide o Argentina/Brasil. Lo on-site e híbrido se descarta.

## Arquitectura

```
src/
  JobHunter.Domain          entidades: JobPosting, CandidateProfile, MatchScore, SearchReport
  JobHunter.Application     contratos (IJobSource, IProfileProvider, IMatchScorer, IJobStore,
                            IReportWriter) + caso de uso SearchRunner
  JobHunter.Infrastructure  fuentes HTTP remotas, clasificador remoto/región, perfil,
                            scoring, SQLite, reportes MD/HTML/JSON
  JobHunter.Web             Minimal API + SPA estática en wwwroot
tools/                      extractor del perfil desde ~/portfolio, utilidades
tests/                      tests por área (Sources, Scoring, Web)
data/                       profile.json, jobs.db y reports/ (ignorados por git)
```

## Fuentes de empleo

| Fuente | Filtro remoto |
| --- | --- |
| [Remotive](https://remotive.com) | `candidate_required_location` + texto |
| [Jobicy](https://jobicy.com) | sólo remotos, filtro por geo |
| [Arbeitnow](https://www.arbeitnow.com) | `remote == true` |
| [Himalayas](https://himalayas.app) | `locationRestrictions`, `timezoneRestrictions` |
| [Remote OK](https://remoteok.com) | sólo remotos |

## Cómo correrlo

```bash
# 1. extraer el perfil real desde ~/portfolio
node tools/profile.mjs

# 2. arrancar la API + interfaz
dotnet run --project src/JobHunter.Web
```

Abrí http://localhost:5000.

Endpoints: `GET /api/health`, `GET /api/profile`, `GET /api/search?minScore=45&maxResults=40`,
`GET /api/jobs?limit=50`, `GET /api/report?format=md|html|json`, `POST /api/report`.

## Scoring (0–100)

| Dimensión | Puntos |
| --- | --- |
| Skills del perfil | 40 |
| Título / rol | 20 |
| Remoto + región | 15 |
| Seniority | 10 |
| Frescura del aviso | 15 |

Veredicto: ≥80 **StrongFit**, ≥60 **GoodFit**, ≥45 **Stretch**, resto Skip. Nada se inventa:
si el aviso no declara salario o fecha, el reporte muestra `—`.

## Tests

```bash
dotnet test tests/JobHunter.Tests.Sources
dotnet test tests/JobHunter.Tests.Scoring
dotnet test tests/JobHunter.Tests.Web
```

## Datos

La carpeta de datos se resuelve con `JOBHUNTER_DATA_DIR` o, por defecto, `<raíz del repo>/data`.
