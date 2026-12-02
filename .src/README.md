# Ils ont voté

**Who voted what?** Every recorded vote of every elected member, shown as a hemicycle: one dot per member (for, against, abstention, absent).

Live site: <https://www.ilsontvote.org> · Version française : [README.fr.md](README.fr.md)

<p align="center">
  <img src="docs/images/accueil-en.jpg" alt="Home page: the latest votes, one dot per elected member" width="32%">
  <img src="docs/images/scrutin-en.jpg" alt="A vote page: the hemicycle coloured by vote, with the political group arcs and the breakdown by group" width="32%">
  <img src="docs/images/usa-en.jpg" alt="United States home page: the latest House roll-call votes, one dot per representative" width="32%">
</p>

## Features

- **Hemicycle per vote**: one dot per member, coloured by vote or by group (facing benches for the UK).
- **Several parliaments**: France, European Parliament, United Kingdom, United States, Italy, Ireland, Switzerland, Canada. A country appears once it is imported and enabled.
- **Texts**: French laws from vote to Official Journal, Constitutional Council decisions, UK bills, petitions (France, UK, Canada), Swiss popular votes.
- **Members**: voting history and participation.
- **"Absent" means absent**: no reason is shown, the site does not judge.
- **Doubt is visible**: missing, incomplete and computed data are flagged; known anomalies have a public page.
- **Languages**: French, English, German, Italian. Vote titles use the official version when it exists; otherwise machine translations are labelled and the original stays available.
- Sortable lists, CSV/JSON export, responsive layout, nightly open-data files (`/donnees`), admin area.

Only **recorded votes** give each member's vote; show-of-hands and voice votes have no individual record, and the site says so.

## MCP server

AI assistants can query the data (read-only, no key) at `https://www.ilsontvote.org/mcp`. See [docs/MCP.md](docs/MCP.md).

## Data sources

| Parliament | Source |
|---|---|
| France | [Assemblée nationale](https://data.assemblee-nationale.fr/), [Sénat](https://data.senat.fr/), [Constitutional Council decisions](https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/) (DILA), data.gouv.fr (petitions) |
| European Parliament | [HowTheyVote.eu](https://howtheyvote.eu/) (independent project, [ODbL](https://opendatacommons.org/licenses/odbl/1-0/)); official titles from the Parliament's open data portal |
| United Kingdom | UK Parliament APIs (votes, members, bills) and petition.parliament.uk |
| United States | Office of the Clerk (House); [Voteview](https://voteview.com/) (Senate, citation requested) |
| Italy | dati.camera.it (CC BY-SA 4.0), dati.senato.it (CC BY 3.0) |
| Ireland | Houses of the Oireachtas API (CC BY 4.0) |
| Switzerland | Parliamentary Services; [Swissvotes](https://swissvotes.ch/) (popular votes, CC BY 4.0) |
| Canada | House of Commons and Senate websites (non-commercial permission) |

Data belongs to its publishers and keeps their terms, which differ: some require share-alike or exclude commercial use. Check them before reusing; the site lists them for each country (legal notice and data pages).

## Development

ASP.NET Core 10 and PostgreSQL. To run the project locally and read its rules: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md). Deployment (in French): [DEPLOYMENT_SITE.fr.md](DEPLOYMENT_SITE.fr.md).

## Contributing

Issues and pull requests are welcome, especially data-quality reports (with a link to the official source) and new data sources.

## Licence

[GNU GPL v3.0](LICENSE) for the code. Data keeps its publishers' licences (see above).
