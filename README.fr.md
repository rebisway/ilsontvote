# Ils ont voté

**Qui a voté quoi ?** Le vote de chaque élu à chaque scrutin public, en hémicycle : un point par élu (pour, contre, abstention, absent).

Site : <https://www.ilsontvote.org> · English version: [README.md](README.md)

<p align="center">
  <img src="docs/images/accueil.jpg" alt="Page d'accueil : les derniers votes, un point par élu" width="49%">
  <img src="docs/images/scrutin.jpg" alt="Page d'un scrutin : l'hémicycle coloré par vote, avec les arcs des groupes et le détail par groupe" width="49%">
</p>

## Fonctionnalités

- **Un hémicycle par vote** : un point par élu, coloré par vote ou par groupe (bancs face à face pour le Royaume-Uni).
- **Plusieurs parlements** : France, Parlement européen, Royaume-Uni, États-Unis, Italie, Irlande, Suisse, Canada. Un pays apparaît une fois importé et activé.
- **Textes** : lois françaises du vote au Journal officiel, décisions du Conseil constitutionnel, projets de loi britanniques, pétitions (France, Royaume-Uni, Canada), votations suisses.
- **Élus** : historique de vote et participation.
- **« Absent » veut dire absent** : aucune raison affichée, le site ne juge pas.
- **Le doute se voit** : données manquantes, incomplètes ou calculées sont signalées ; les anomalies connues ont leur page publique.
- **Langues** : français, anglais, allemand, italien. Les titres de votes sont officiels quand ils existent ; sinon la traduction automatique est signalée et l'original reste accessible.
- Listes triables, export CSV/JSON, affichage adapté au téléphone, données ouvertes régénérées chaque nuit (`/donnees`), espace d'administration.

Seuls les **scrutins publics** enregistrent le vote de chaque élu ; les votes à main levée ou à la voix n'ont pas de détail nominatif, et le site le dit.

## Serveur MCP

Les assistants IA peuvent interroger les données (lecture seule, sans clé) sur `https://www.ilsontvote.org/mcp`. Voir [docs/MCP.fr.md](docs/MCP.fr.md).

## Sources de données

| Parlement | Source |
|---|---|
| France | [Assemblée nationale](https://data.assemblee-nationale.fr/), [Sénat](https://data.senat.fr/), [décisions du Conseil constitutionnel](https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/) (DILA), data.gouv.fr (pétitions) |
| Parlement européen | [HowTheyVote.eu](https://howtheyvote.eu/) (projet indépendant, [ODbL](https://opendatacommons.org/licenses/odbl/1-0/)) ; titres officiels du portail open data du Parlement |
| Royaume-Uni | API du Parlement britannique (votes, élus, projets de loi) et petition.parliament.uk |
| États-Unis | Greffe de la Chambre des représentants ; [Voteview](https://voteview.com/) (Sénat, citation demandée) |
| Italie | dati.camera.it (CC BY-SA 4.0), dati.senato.it (CC BY 3.0) |
| Irlande | API des Houses of the Oireachtas (CC BY 4.0) |
| Suisse | Services du Parlement ; [Swissvotes](https://swissvotes.ch/) (votations, CC BY 4.0) |
| Canada | Sites de la Chambre des communes et du Sénat (permission non commerciale) |

Les données appartiennent à leurs producteurs et gardent leurs conditions, qui diffèrent : certaines imposent le partage à l'identique ou excluent l'usage commercial. Vérifiez-les avant de les réutiliser ; le site les indique pays par pays (mentions légales et page des données).

## Développement

ASP.NET Core 10 et PostgreSQL. Pour lancer le projet en local et connaître ses règles : [docs/DEVELOPMENT.fr.md](docs/DEVELOPMENT.fr.md). Mise en production : [DEPLOYMENT_SITE.fr.md](DEPLOYMENT_SITE.fr.md).

## Contribuer

Les signalements et les demandes de fusion sont bienvenus, surtout sur la qualité des données (avec un lien vers la source officielle) et les nouvelles sources.

## Licence

[GNU GPL v3.0](LICENSE) pour le code. Les données gardent les licences de leurs producteurs (voir plus haut).
