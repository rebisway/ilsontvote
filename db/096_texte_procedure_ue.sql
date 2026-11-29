-- Votes du Parlement européen : lien vers la fiche de procédure (OEIL).

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$procedure-parlement-europeen$t$, $t$Procédure au Parlement européen (en anglais)$t$, $t$Procédure au Parlement européen (en anglais)$t$),
('en', $t$procedure-parlement-europeen$t$, $t$European Parliament procedure file$t$, $t$Procédure au Parlement européen (en anglais)$t$),
('de', $t$procedure-parlement-europeen$t$, $t$Verfahrensakte des Europäischen Parlaments (Englisch)$t$, $t$Procédure au Parlement européen (en anglais)$t$),
('it', $t$procedure-parlement-europeen$t$, $t$Scheda della procedura al Parlamento europeo (in inglese)$t$, $t$Procédure au Parlement européen (en anglais)$t$)
ON CONFLICT DO NOTHING;
