-- Décisions du Conseil constitutionnel sur des lois (DC et QPC), jeu CONSTIT de la DILA, et leur page.

BEGIN;

CREATE TABLE IF NOT EXISTS decisions_cc (
    id            text PRIMARY KEY,                                   -- identifiant DILA (CONSTEXT…)
    nature        text NOT NULL CHECK (nature IN ('DC', 'QPC')),
    numero        text NOT NULL,                                      -- ex. 2026-912, sans le suffixe
    date_decision date NOT NULL,
    titre         text,
    solution      text,
    url           text NOT NULL,                                      -- page officielle du Conseil
    loi_titre     text,                                               -- DC : loi déférée
    disposition   text                                                -- QPC : extrait de la décision
);
CREATE INDEX IF NOT EXISTS ix_decisions_cc_date ON decisions_cc (date_decision DESC);

INSERT INTO import_taches (code, libelle, description, ordre, ponctuelle, pays) VALUES
    ('conseil_constitutionnel', 'Conseil constitutionnel : décisions DC et QPC',
     'Jeu CONSTIT de la DILA (Licence Ouverte) : archive globale puis mises à jour ; applique corrections et retraits.', 45, false, 'FR')
ON CONFLICT (code) DO NOTHING;

INSERT INTO import_planning (tache, jours, heure, cree_par)
SELECT 'conseil_constitutionnel', ARRAY[1,2,3,4,5,6,7]::smallint[], '04:30', 'migration'
 WHERE NOT EXISTS (SELECT 1 FROM import_planning WHERE tache = 'conseil_constitutionnel');

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$cc-titre$t$, $t$Conseil constitutionnel$t$, $t$Conseil constitutionnel$t$),
('en', $t$cc-titre$t$, $t$Constitutional Council$t$, $t$Conseil constitutionnel$t$),
('de', $t$cc-titre$t$, $t$Verfassungsrat$t$, $t$Conseil constitutionnel$t$),
('it', $t$cc-titre$t$, $t$Consiglio costituzionale$t$, $t$Conseil constitutionnel$t$),
('fr', $t$cc-chapo$t$, $t$Décisions sur les lois : avant promulgation (DC) et sur des lois en vigueur (QPC).$t$, $t$Décisions sur les lois : avant promulgation (DC) et sur des lois en vigueur (QPC).$t$),
('en', $t$cc-chapo$t$, $t$Decisions on laws: before promulgation (DC) and on laws in force (QPC).$t$, $t$Décisions sur les lois : avant promulgation (DC) et sur des lois en vigueur (QPC).$t$),
('de', $t$cc-chapo$t$, $t$Entscheidungen über Gesetze: vor der Verkündung (DC) und über geltende Gesetze (QPC).$t$, $t$Décisions sur les lois : avant promulgation (DC) et sur des lois en vigueur (QPC).$t$),
('it', $t$cc-chapo$t$, $t$Decisioni sulle leggi: prima della promulgazione (DC) e su leggi in vigore (QPC).$t$, $t$Décisions sur les lois : avant promulgation (DC) et sur des lois en vigueur (QPC).$t$),
('fr', $t$cc-numero$t$, $t$Numéro$t$, $t$Numéro$t$),
('en', $t$cc-numero$t$, $t$Number$t$, $t$Numéro$t$),
('de', $t$cc-numero$t$, $t$Nummer$t$, $t$Numéro$t$),
('it', $t$cc-numero$t$, $t$Numero$t$, $t$Numéro$t$),
('fr', $t$cc-type$t$, $t$Type$t$, $t$Type$t$),
('en', $t$cc-type$t$, $t$Type$t$, $t$Type$t$),
('de', $t$cc-type$t$, $t$Art$t$, $t$Type$t$),
('it', $t$cc-type$t$, $t$Tipo$t$, $t$Type$t$),
('fr', $t$cc-objet$t$, $t$Objet$t$, $t$Objet$t$),
('en', $t$cc-objet$t$, $t$Subject$t$, $t$Objet$t$),
('de', $t$cc-objet$t$, $t$Gegenstand$t$, $t$Objet$t$),
('it', $t$cc-objet$t$, $t$Oggetto$t$, $t$Objet$t$),
('fr', $t$cc-loi$t$, $t$Loi déférée$t$, $t$Loi déférée$t$),
('en', $t$cc-loi$t$, $t$Referred law$t$, $t$Loi déférée$t$),
('de', $t$cc-loi$t$, $t$Vorgelegtes Gesetz$t$, $t$Loi déférée$t$),
('it', $t$cc-loi$t$, $t$Legge deferita$t$, $t$Loi déférée$t$),
('fr', $t$cc-disposition$t$, $t$Disposition contestée (extrait)$t$, $t$Disposition contestée (extrait)$t$),
('en', $t$cc-disposition$t$, $t$Challenged provision (excerpt)$t$, $t$Disposition contestée (extrait)$t$),
('de', $t$cc-disposition$t$, $t$Angefochtene Bestimmung (Auszug)$t$, $t$Disposition contestée (extrait)$t$),
('it', $t$cc-disposition$t$, $t$Disposizione contestata (estratto)$t$, $t$Disposition contestée (extrait)$t$),
('fr', $t$cc-solution$t$, $t$Solution$t$, $t$Solution$t$),
('en', $t$cc-solution$t$, $t$Outcome$t$, $t$Solution$t$),
('de', $t$cc-solution$t$, $t$Ergebnis$t$, $t$Solution$t$),
('it', $t$cc-solution$t$, $t$Esito$t$, $t$Solution$t$),
('fr', $t$cc-chercher$t$, $t$Chercher (numéro, objet, article…)$t$, $t$Chercher (numéro, objet, article…)$t$),
('en', $t$cc-chercher$t$, $t$Search (number, subject, article…)$t$, $t$Chercher (numéro, objet, article…)$t$),
('de', $t$cc-chercher$t$, $t$Suchen (Nummer, Gegenstand, Artikel …)$t$, $t$Chercher (numéro, objet, article…)$t$),
('it', $t$cc-chercher$t$, $t$Cerca (numero, oggetto, articolo…)$t$, $t$Chercher (numéro, objet, article…)$t$),
('fr', $t$cc-tous-types$t$, $t$DC et QPC$t$, $t$DC et QPC$t$),
('en', $t$cc-tous-types$t$, $t$DC and QPC$t$, $t$DC et QPC$t$),
('de', $t$cc-tous-types$t$, $t$DC und QPC$t$, $t$DC et QPC$t$),
('it', $t$cc-tous-types$t$, $t$DC e QPC$t$, $t$DC et QPC$t$),
('fr', $t$cc-toutes-solutions$t$, $t$Toutes les solutions$t$, $t$Toutes les solutions$t$),
('en', $t$cc-toutes-solutions$t$, $t$All outcomes$t$, $t$Toutes les solutions$t$),
('de', $t$cc-toutes-solutions$t$, $t$Alle Ergebnisse$t$, $t$Toutes les solutions$t$),
('it', $t$cc-toutes-solutions$t$, $t$Tutti gli esiti$t$, $t$Toutes les solutions$t$),
('fr', $t$cc-decisions-sg$t$, $t$décision$t$, $t$décision$t$),
('en', $t$cc-decisions-sg$t$, $t$decision$t$, $t$décision$t$),
('de', $t$cc-decisions-sg$t$, $t$Entscheidung$t$, $t$décision$t$),
('it', $t$cc-decisions-sg$t$, $t$decisione$t$, $t$décision$t$),
('fr', $t$cc-decisions-pl$t$, $t$décisions$t$, $t$décisions$t$),
('en', $t$cc-decisions-pl$t$, $t$decisions$t$, $t$décisions$t$),
('de', $t$cc-decisions-pl$t$, $t$Entscheidungen$t$, $t$décisions$t$),
('it', $t$cc-decisions-pl$t$, $t$decisioni$t$, $t$décisions$t$),
('fr', $t$cc-aucune$t$, $t$Aucune décision.$t$, $t$Aucune décision.$t$),
('en', $t$cc-aucune$t$, $t$No decision.$t$, $t$Aucune décision.$t$),
('de', $t$cc-aucune$t$, $t$Keine Entscheidung.$t$, $t$Aucune décision.$t$),
('it', $t$cc-aucune$t$, $t$Nessuna decisione.$t$, $t$Aucune décision.$t$),
('fr', $t$cc-sans-titre$t$, $t$Sans titre$t$, $t$Sans titre$t$),
('en', $t$cc-sans-titre$t$, $t$No title$t$, $t$Sans titre$t$),
('de', $t$cc-sans-titre$t$, $t$Ohne Titel$t$, $t$Sans titre$t$),
('it', $t$cc-sans-titre$t$, $t$Senza titolo$t$, $t$Sans titre$t$),
('fr', $t$cc-sans-titre-aide$t$, $t$La source ne publie pas de titre.$t$, $t$La source ne publie pas de titre.$t$),
('en', $t$cc-sans-titre-aide$t$, $t$The source publishes no title.$t$, $t$La source ne publie pas de titre.$t$),
('de', $t$cc-sans-titre-aide$t$, $t$Die Quelle veröffentlicht keinen Titel.$t$, $t$La source ne publie pas de titre.$t$),
('it', $t$cc-sans-titre-aide$t$, $t$La fonte non pubblica un titolo.$t$, $t$La source ne publie pas de titre.$t$),
('fr', $t$cc-extrait-aide$t$, $t$Extrait de la décision : disposition contestée.$t$, $t$Extrait de la décision : disposition contestée.$t$),
('en', $t$cc-extrait-aide$t$, $t$Excerpt from the decision: challenged provision.$t$, $t$Extrait de la décision : disposition contestée.$t$),
('de', $t$cc-extrait-aide$t$, $t$Auszug aus der Entscheidung: angefochtene Bestimmung.$t$, $t$Extrait de la décision : disposition contestée.$t$),
('it', $t$cc-extrait-aide$t$, $t$Estratto della decisione: disposizione contestata.$t$, $t$Extrait de la décision : disposition contestée.$t$),
('fr', $t$cc-fiche-loi$t$, $t$Fiche de la loi$t$, $t$Fiche de la loi$t$),
('en', $t$cc-fiche-loi$t$, $t$Law page$t$, $t$Fiche de la loi$t$),
('de', $t$cc-fiche-loi$t$, $t$Zum Gesetz$t$, $t$Fiche de la loi$t$),
('it', $t$cc-fiche-loi$t$, $t$Scheda della legge$t$, $t$Fiche de la loi$t$),
('fr', $t$cc-source$t$, $t$Source : <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">jeu CONSTIT</a> (DILA, Licence Ouverte). Titres et solutions tels que publiés.$t$, $t$Source : <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">jeu CONSTIT</a> (DILA, Licence Ouverte). Titres et solutions tels que publiés.$t$),
('en', $t$cc-source$t$, $t$Source: <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">CONSTIT dataset</a> (DILA, Open Licence). Titles and outcomes as published, in French.$t$, $t$Source : <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">jeu CONSTIT</a> (DILA, Licence Ouverte). Titres et solutions tels que publiés.$t$),
('de', $t$cc-source$t$, $t$Quelle: <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">Datensatz CONSTIT</a> (DILA, Offene Lizenz). Titel und Ergebnisse wie veröffentlicht, auf Französisch.$t$, $t$Source : <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">jeu CONSTIT</a> (DILA, Licence Ouverte). Titres et solutions tels que publiés.$t$),
('it', $t$cc-source$t$, $t$Fonte: <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">insieme CONSTIT</a> (DILA, Licenza aperta). Titoli ed esiti come pubblicati, in francese.$t$, $t$Source : <a href="https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/">jeu CONSTIT</a> (DILA, Licence Ouverte). Titres et solutions tels que publiés.$t$)
ON CONFLICT DO NOTHING;

COMMIT;
