# JobHunter — reglas para agentes

Buscador de empleos **solo remotos** para el perfil de Roque J. Rivas (Full Stack .NET + React).

## Arquitectura fija
- `src/JobHunter.Domain` — entidades (YA ESCRITAS, NO MODIFICAR sin coordinación)
- `src/JobHunter.Application` — contratos (YA ESCRITOS) + casos de uso
- `src/JobHunter.Infrastructure` — implementaciones (fuentes HTTP, SQLite, perfil, scoring)
- `src/JobHunter.Web` — Minimal API + UI en wwwroot
- `tools/` — extractor de perfil desde ~/portfolio, generador de reportes

## Contratos congelados (no cambies firmas, agrega si necesitás)
- `IJobSource`, `IProfileProvider`, `IMatchScorer`, `IJobStore`, `IReportWriter`
- `JobPosting`, `CandidateProfile`, `MatchScore`, `ScoredJob`, `SearchReport`

## Reglas de producto
1. SOLO trabajos remotos. Se descarta lo on-site/híbrido.
2. Elegible = remoto Y región cubierta (Worldwide, LATAM, Americas, GlobalTimezones, Argentina/Brasil).
3. Nunca inventar datos: si falta salario o fecha, queda vacío.
4. Reportes en español.
5. Sin atribución de IA en commits.

## Verificación obligatoria antes de reportar
- `dotnet build` del proyecto que tocaste, sin warnings nuevos.
- `dotnet test` del proyecto de test asignado.
