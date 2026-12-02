# Development

[Back to the README](../README.md) · Français : [DEVELOPMENT.fr.md](DEVELOPMENT.fr.md)

## Stack

ASP.NET Core 10 Razor Pages · Dapper + Npgsql (all data access, plain SQL) · PostgreSQL · ASP.NET Identity (EF Core, authentication only, tables created by SQL) · a console importer driven by a scheduler (systemd timer, schedule set in the admin area) · optional offline machine translation ([docs/TRADUCTION.md](TRADUCTION.md), French).

## Run locally

Requirements: .NET 10 SDK, PostgreSQL.

```bash
# 1. Database (adapt names/port to your setup); migrations run in order
createdb ilsontvote
for f in db/*.sql; do psql -d ilsontvote -v ON_ERROR_STOP=1 -f "$f"; done

# 2. Settings (never commit them: appsettings.Development.json is git-ignored)
cp src/IlsOntVote.Web/appsettings.Development.example.json src/IlsOntVote.Web/appsettings.Development.json
cp src/IlsOntVote.Importer/appsettings.Development.example.json src/IlsOntVote.Importer/appsettings.Development.json
# edit both: connection string, admin e-mail and password (12+ characters, with a symbol)

# 3. Import French and European data (long the first time)
cd src/IlsOntVote.Importer
export DOTNET_ENVIRONMENT=Development
dotnet run -- an --legislature all
dotnet run -- senat
dotnet run -- textes
dotnet run -- ue            # incremental; --limit N to test
dotnet run -- stats

# 4. Website
cd ../IlsOntVote.Web && dotnet run
```

Other countries have their own import commands (see the task list in `/Admin/Imports`) and are enabled with [`deploy/activer-pays.sql`](../deploy/activer-pays.sql). The Swiss Council of States needs an API key (`Parlament:ApiKey`).

## Deployment

Ubuntu, nginx reverse proxy, systemd services. Scripts are in [`deploy/`](../deploy/); the procedure (in French) is in [DEPLOYMENT_SITE.fr.md](../DEPLOYMENT_SITE.fr.md). Secrets live only in `appsettings.Local.json` on the server, never in the repository.

## Project rules

- Any schema change is a **new numbered migration** in `db/`; an applied migration is never rewritten.
- One colour set for votes everywhere (for = blue, against = red, abstention = orange, non-voting = grey, absent = light grey).
- Interface texts live in the database (one key, one row per language), never in the code.
- Code comments explain the *why*, in French.
- Anti-bot protections are never circumvented.
