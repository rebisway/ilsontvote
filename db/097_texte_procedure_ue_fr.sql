-- La fiche de procédure s'ouvre en français pour un lecteur français : le libellé français ne dit plus « en anglais ».

BEGIN;

UPDATE traductions SET texte = $t$Procédure au Parlement européen$t$ WHERE cle = 'procedure-parlement-europeen' AND langue = 'fr' AND texte = $t$Procédure au Parlement européen (en anglais)$t$;
-- La ligne française a changé : les autres langues s'y rattachent.
UPDATE traductions SET source_fr = (SELECT texte FROM traductions WHERE cle = 'procedure-parlement-europeen' AND langue = 'fr') WHERE cle = 'procedure-parlement-europeen';

COMMIT;
