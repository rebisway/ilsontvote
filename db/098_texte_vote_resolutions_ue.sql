-- Parlement européen : référence du document voté (lien vers le texte dans la langue du lecteur) et mention « résolution ».

BEGIN;

ALTER TABLE scrutins ADD COLUMN IF NOT EXISTS document_ref text;

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$texte-vote-ue$t$, $t$Texte voté$t$, $t$Texte voté$t$),
('en', $t$texte-vote-ue$t$, $t$Text voted on$t$, $t$Texte voté$t$),
('de', $t$texte-vote-ue$t$, $t$Abgestimmter Text$t$, $t$Texte voté$t$),
('it', $t$texte-vote-ue$t$, $t$Testo votato$t$, $t$Texte voté$t$),
('fr', $t$resolution-ue$t$, $t$Résolution, sans effet législatif$t$, $t$Résolution, sans effet législatif$t$),
('en', $t$resolution-ue$t$, $t$Resolution, no legislative effect$t$, $t$Résolution, sans effet législatif$t$),
('de', $t$resolution-ue$t$, $t$Entschließung ohne Gesetzeswirkung$t$, $t$Résolution, sans effet législatif$t$),
('it', $t$resolution-ue$t$, $t$Risoluzione senza effetto legislativo$t$, $t$Résolution, sans effet législatif$t$),
('fr', $t$resolution-ue-aide$t$, $t$Prise de position du Parlement européen : elle ne crée pas de loi. Mention déduite du type de procédure (RSP, INI, INL).$t$, $t$Prise de position du Parlement européen : elle ne crée pas de loi. Mention déduite du type de procédure (RSP, INI, INL).$t$),
('en', $t$resolution-ue-aide$t$, $t$A position taken by the European Parliament: it does not make law. Deduced from the procedure type (RSP, INI, INL).$t$, $t$Prise de position du Parlement européen : elle ne crée pas de loi. Mention déduite du type de procédure (RSP, INI, INL).$t$),
('de', $t$resolution-ue-aide$t$, $t$Stellungnahme des Europäischen Parlaments: Sie schafft kein Gesetz. Aus der Verfahrensart abgeleitet (RSP, INI, INL).$t$, $t$Prise de position du Parlement européen : elle ne crée pas de loi. Mention déduite du type de procédure (RSP, INI, INL).$t$),
('it', $t$resolution-ue-aide$t$, $t$Presa di posizione del Parlamento europeo: non crea una legge. Dedotto dal tipo di procedura (RSP, INI, INL).$t$, $t$Prise de position du Parlement européen : elle ne crée pas de loi. Mention déduite du type de procédure (RSP, INI, INL).$t$),
('fr', $t$resolution-ue-filtre$t$, $t$Résolutions$t$, $t$Résolutions$t$),
('en', $t$resolution-ue-filtre$t$, $t$Resolutions$t$, $t$Résolutions$t$),
('de', $t$resolution-ue-filtre$t$, $t$Entschließungen$t$, $t$Résolutions$t$),
('it', $t$resolution-ue-filtre$t$, $t$Risoluzioni$t$, $t$Résolutions$t$),
('fr', $t$resolution-ue-avec$t$, $t$Avec les résolutions$t$, $t$Avec les résolutions$t$),
('en', $t$resolution-ue-avec$t$, $t$With resolutions$t$, $t$Avec les résolutions$t$),
('de', $t$resolution-ue-avec$t$, $t$Mit Entschließungen$t$, $t$Avec les résolutions$t$),
('it', $t$resolution-ue-avec$t$, $t$Con le risoluzioni$t$, $t$Avec les résolutions$t$),
('fr', $t$resolution-ue-sans$t$, $t$Sans les résolutions$t$, $t$Sans les résolutions$t$),
('en', $t$resolution-ue-sans$t$, $t$Without resolutions$t$, $t$Sans les résolutions$t$),
('de', $t$resolution-ue-sans$t$, $t$Ohne Entschließungen$t$, $t$Sans les résolutions$t$),
('it', $t$resolution-ue-sans$t$, $t$Senza le risoluzioni$t$, $t$Sans les résolutions$t$)
ON CONFLICT DO NOTHING;

COMMIT;
