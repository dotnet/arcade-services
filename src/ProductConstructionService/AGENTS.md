# AGENTS.md — Product Construction Service (PCS)

Scope: `src/ProductConstructionService/`. Extends the root AGENTS.md. See `src/AGENTS.md` for the project map.

## Running locally
- Run the service via the Aspire AppHost: `dotnet run --project ProductConstructionService.AppHost`.
- Requires WSL containers (`wslc`); the AppHost selects it via `ASPIRE_CONTAINER_RUNTIME` in `appsettings.json`. Do not assume a plain `dotnet run` on the Api project is sufficient.

## Conventions
- The API uses Newtonsoft.Json with camelCase properties and camelCase string enums; dates are ISO-8601 UTC (`yyyy-MM-ddTHH:mm:ssZ`). Match this when adding contracts.
- API controllers live in `ProductConstructionService.Api/Api/`.

## Safety
- `test/ProductConstructionService.ScenarioTests` require a fully deployed service — never run them locally or in agent verification.
