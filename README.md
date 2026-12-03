# JobHunter

Buscador de empleos **100% remotos** que lee el portfolio real de [Roque J. Rivas](https://rockyet12.github.io/portfolio/), consulta varias bolsas de trabajo remotas, puntúa cada oferta de 0 a 100 contra su perfil y entrega un reporte accionable para postularse.

Sólo se consideran puestos remotos cuya región cubra LATAM, Americas, Worldwide o Argentina/Brasil. Lo on-site e híbrido se descarta.

**Radar público:** https://rockyet12.github.io/JobHunter/ — se regenera solo todos los días.

## Radar diario (GitHub Pages)

`.github/workflows/radar.yml` corre todos los días a las 10:00 UTC y en cada push a `main`:
levanta la evidencia de GitHub, genera el sitio con `tools/JobHunter.Radar` y lo publica en Pages.
No necesita servidor ni hosting de terceros.

Para generarlo a mano:

```bash
dotnet run --project tools/JobHunter.Radar -- --min-score=45 --max-results=60
# queda en site/index.html
```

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

| Fuente | Tipo | Link al empleador |
| --- | --- | --- |
| [Greenhouse](https://boards-api.greenhouse.io) | ATS de empresas (GitLab, Twilio, Stripe…) | **directo**, sin registro |
| [Ashby](https://api.ashbyhq.com) | ATS de empresas (Supabase, Linear, Notion…) | **directo**, sin registro |
| [Himalayas](https://himalayas.app) | agregador | `applicationLink` (suele ser el ATS) |
| [Remotive](https://remotive.com) | agregador | vía remotive.com |
| [Jobicy](https://jobicy.com) | agregador | vía jobicy.com |
| [Arbeitnow](https://www.arbeitnow.com) | agregador | vía arbeitnow.com |
| [Remote OK](https://remoteok.com) | agregador | vía remoteok.com, **detrás de suscripción** |

Las fuentes ATS existen porque los agregadores mandan a su propia página, y RemoteOK además la
esconde tras un muro premium. Cada aviso lleva `HasDirectEmployerLink`; el radar ordena primero los
de acceso directo y marca el resto como «Vía agregador».

## Cómo correrlo

```bash
# 1. extraer el perfil real desde ~/portfolio
node tools/profile.mjs

# 2. sumar evidencia externa (opcional pero recomendado)
node tools/github.mjs                 # data/github.json desde la API pública de GitHub
node tools/linkedin.mjs               # data/linkedin.json desde un export local del perfil

# 3. arrancar la API + interfaz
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

Los 40 puntos de skills se saturan con un presupuesto de match de ~15 skills con peso: un aviso
remoto realista pide ese bloque, no las 72 tecnologías del perfil. Sin esa saturación el techo
quedaba en ~10/40 y ningún aviso podía llegar a «Encaje fuerte».

Veredicto: ≥80 **StrongFit**, ≥60 **GoodFit**, ≥45 **Stretch**, resto Skip. Nada se inventa:
si el aviso no declara salario o fecha, el reporte muestra `—`.

Una misma vacante publicada en dos bolsas se muestra una sola vez (se queda la mejor puntuada).

## Tests

```bash
dotnet test tests/JobHunter.Tests.Sources
dotnet test tests/JobHunter.Tests.Scoring
dotnet test tests/JobHunter.Tests.Web
```

## Datos

La carpeta de datos se resuelve con `JOBHUNTER_DATA_DIR` o, por defecto, `<raíz del repo>/data`.

| Archivo | Origen | Uso |
| --- | --- | --- |
| `data/profile.json` | `tools/profile.mjs` desde `~/portfolio` | perfil base del scoring |
| `data/github.json` | `tools/github.mjs` (API pública) | actividad real: repos, lenguajes, estrellas |
| `data/linkedin.json` | `tools/linkedin.mjs` desde el export oficial | headline, skills y puestos declarados |
| `data/jobs.db` | SQLite interno | avisos persistidos |
| `data/reports/` | API `/api/report` | reportes generados |

GitHub y LinkedIn son **evidencia opcional**: si el archivo falta o está roto, el enricher devuelve
el perfil intacto y la búsqueda sigue funcionando. LinkedIn nunca se scrapea: se lee el export
oficial en `data/linkedin-export/` (`Settings > Data privacy > Get a copy of your data`).
