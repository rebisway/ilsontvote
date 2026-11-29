-- Mention des résolutions européennes raccourcie à « Résolution » (l'infobulle garde l'explication). Les corrections de l'administration sont conservées.

BEGIN;

UPDATE traductions SET texte = $t$Résolution$t$ WHERE cle = 'resolution-ue' AND langue = 'fr' AND texte = $t$Résolution, sans effet législatif$t$;
UPDATE traductions SET texte = $t$Resolution$t$ WHERE cle = 'resolution-ue' AND langue = 'en' AND texte = $t$Resolution, no legislative effect$t$;
UPDATE traductions SET texte = $t$Entschließung$t$ WHERE cle = 'resolution-ue' AND langue = 'de' AND texte = $t$Entschließung ohne Gesetzeswirkung$t$;
UPDATE traductions SET texte = $t$Risoluzione$t$ WHERE cle = 'resolution-ue' AND langue = 'it' AND texte = $t$Risoluzione senza effetto legislativo$t$;
-- La ligne française a changé : les autres langues s'y rattachent.
UPDATE traductions SET source_fr = $t$Résolution$t$ WHERE cle = 'resolution-ue' AND EXISTS (SELECT 1 FROM traductions WHERE cle = 'resolution-ue' AND langue = 'fr' AND texte = $t$Résolution$t$);

COMMIT;
