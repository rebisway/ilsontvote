# Développement

[Retour au README](../README.fr.md) · English: [DEVELOPMENT.md](DEVELOPMENT.md)

## Technique

ASP.NET Core 10 Razor Pages · Dapper + Npgsql (tout l'accès aux données, SQL brut) · PostgreSQL · ASP.NET Identity (EF Core, authentification seulement, tables créées en SQL) · un importeur en console piloté par un planificateur (timer systemd, horaires réglés dans l'administration) · traduction automatique facultative, hors ligne ([docs/TRADUCTION.md](TRADUCTION.md)).

## Lancer en local

Prérequis : SDK .NET 10, PostgreSQL.

```bash
# 1. Base (adaptez nom et port) ; les migrations s'appliquent dans l'ordre
createdb ilsontvote
for f in db/*.sql; do psql -d ilsontvote -v ON_ERROR_STOP=1 -f "$f"; done

# 2. Réglages (jamais commités : appsettings.Development.json est ignoré par Git)
cp src/IlsOntVote.Web/appsettings.Development.example.json src/IlsOntVote.Web/appsettings.Development.json
cp src/IlsOntVote.Importer/appsettings.Development.example.json src/IlsOntVote.Importer/appsettings.Development.json
# à remplir : chaîne de connexion, e-mail et mot de passe administrateur (12 caractères au moins, avec un symbole)

# 3. Données françaises et européennes (long la première fois)
cd src/IlsOntVote.Importer
export DOTNET_ENVIRONMENT=Development
dotnet run -- an --legislature all
dotnet run -- senat
dotnet run -- textes
dotnet run -- ue            # incrémental ; --limit N pour essayer
dotnet run -- stats

# 4. Site
cd ../IlsOntVote.Web && dotnet run
```

Les autres pays ont leurs commandes d'import (liste des tâches dans `/Admin/Imports`) et s'activent avec [`deploy/activer-pays.sql`](../deploy/activer-pays.sql). Le Conseil des États suisse demande une clé d'API (`Parlament:ApiKey`).

## Déploiement

Ubuntu, proxy inverse nginx, services systemd. Les scripts sont dans [`deploy/`](../deploy/) ; la procédure est dans [DEPLOYMENT_SITE.fr.md](../DEPLOYMENT_SITE.fr.md). Les secrets ne vivent que dans `appsettings.Local.json` sur le serveur, jamais dans le dépôt.

## Règles du projet

- Tout changement de schéma est une **nouvelle migration numérotée** dans `db/` ; une migration appliquée n'est jamais réécrite.
- Un seul jeu de couleurs de vote partout (pour = bleu, contre = rouge, abstention = orange, non-votant = gris, absent = gris clair).
- Les textes d'interface sont en base (une clé, une ligne par langue), jamais dans le code.
- Les commentaires du code expliquent le *pourquoi*, en français.
- Les protections anti-robot ne sont jamais contournées.
