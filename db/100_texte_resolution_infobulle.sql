-- Infobulle de la mention « Résolution » réduite à la réserve sur la donnée (déduite). Les corrections de l'administration sont conservées.

BEGIN;

UPDATE traductions SET texte = $t$Déduit du type de procédure (RSP, INI, INL).$t$ WHERE cle = 'resolution-ue-aide' AND langue = 'fr' AND texte LIKE $t$Prise de position du Parlement%$t$;
UPDATE traductions SET texte = $t$Deduced from the procedure type (RSP, INI, INL).$t$ WHERE cle = 'resolution-ue-aide' AND langue = 'en' AND texte LIKE $t$A position taken by%$t$;
UPDATE traductions SET texte = $t$Aus der Verfahrensart abgeleitet (RSP, INI, INL).$t$ WHERE cle = 'resolution-ue-aide' AND langue = 'de' AND texte LIKE $t$Stellungnahme des%$t$;
UPDATE traductions SET texte = $t$Dedotto dal tipo di procedura (RSP, INI, INL).$t$ WHERE cle = 'resolution-ue-aide' AND langue = 'it' AND texte LIKE $t$Presa di posizione%$t$;
-- La ligne française a changé : les autres langues s'y rattachent.
UPDATE traductions SET source_fr = (SELECT texte FROM traductions WHERE cle = 'resolution-ue-aide' AND langue = 'fr') WHERE cle = 'resolution-ue-aide';

COMMIT;
