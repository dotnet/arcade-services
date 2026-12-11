# AGENTS.md — `src/` project map

Scope: `src/`. Extends the root AGENTS.md. A brief orientation of what lives where; much dependency-flow work spans several of these projects.

## DARC CLI — `Microsoft.DotNet.Darc/`
- `Darc` — the DARC command-line tool (verbs = Operations + CommandLineOptions pairs).
- `DarcLib` — the core dependency-flow library (VMR / codeflow, git operations, version files) shared by DARC and PCS.

## Maestro libraries — `Maestro/`
(Former Maestro service; now shared libraries consumed by PCS.)
- `Maestro.Data` — EF Core data layer and the Build Asset Registry (BAR) `DbContext` + migrations.
- `Maestro.DataProviders` — BAR data-access implementations (SQL BAR client, remote/token factories).
- `Maestro.MergePolicies` / `Maestro.MergePolicyEvaluation` — merge policy definitions and their evaluation logic/models.
- `Microsoft.DotNet.Maestro.Tasks` — MSBuild tasks used by builds to publish build/asset metadata to the BAR.

## Shared libraries from dotnet-eng-box — `Microsoft.DotNet.Box.*`
Not in this tree. They live in dotnet-eng-box `/shared` and are also used by Build Insights. Projects reference them with `BoxSharedReference` items (see `eng/BoxSharedReferences.targets`): project references inside dotnet-eng-box, NuGet packages (versions in `eng/Version.Details.xml`) in the home repo. Change them in dotnet-eng-box.
- `Microsoft.DotNet.Box.Common` — shared utilities (git URL helpers, caching, logging, telemetry, version constants).
- `Microsoft.DotNet.Box.ServiceDefaults` — shared host/service wiring (database, Key Vault, data protection, Redis cache/locks, feature flags, service defaults).
- `Microsoft.DotNet.Box.WorkItems` — background work-item and reminder infrastructure.
- `Microsoft.DotNet.Box.Cli.Core` — operation/options base types for the CLI tools.

## Product Construction Service — `ProductConstructionService/`
See `ProductConstructionService/AGENTS.md` for run/convention details.
- `ProductConstructionService.Api` — main service host (ASP.NET Core API + background workers, Dockerized).
- `ProductConstructionService.AppHost` — .NET Aspire orchestration for running the service locally.
- `ProductConstructionService.DependencyFlow` — core dependency-flow logic: subscription triggering, PR updaters/targets, merge policy evaluation.
- `ProductConstructionService.SubscriptionTriggerer` — job that triggers subscriptions on a schedule.
- `ProductConstructionService.FeedCleaner` — job that cleans up stale package feeds.
- `ProductConstructionService.BarViz` — Blazor web UI for visualizing the Build Asset Registry.
- `Microsoft.DotNet.ProductConstructionService.Client` — generated client for the PCS API; regenerate when API contracts change.
