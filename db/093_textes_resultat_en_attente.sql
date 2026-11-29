-- Parlement européen : résultat pas encore indiqué par la source, revérifié à chaque import.

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$resultat-en-attente$t$, $t$Résultat en attente$t$, $t$Résultat en attente$t$),
('en', $t$resultat-en-attente$t$, $t$Result pending$t$, $t$Résultat en attente$t$),
('de', $t$resultat-en-attente$t$, $t$Ergebnis ausstehend$t$, $t$Résultat en attente$t$),
('it', $t$resultat-en-attente$t$, $t$Esito in attesa$t$, $t$Résultat en attente$t$),
('fr', $t$resultat-en-attente-aide$t$, $t$La source n’a pas encore indiqué le résultat de ce vote : le site le revérifie à chaque import et ne le devine pas.$t$, $t$La source n’a pas encore indiqué le résultat de ce vote : le site le revérifie à chaque import et ne le devine pas.$t$),
('en', $t$resultat-en-attente-aide$t$, $t$The source has not yet given the result of this vote: the site checks it again at each import and does not guess it.$t$, $t$La source n’a pas encore indiqué le résultat de ce vote : le site le revérifie à chaque import et ne le devine pas.$t$),
('de', $t$resultat-en-attente-aide$t$, $t$Die Quelle hat das Ergebnis noch nicht angegeben: Die Website prüft es bei jedem Import erneut und errät es nicht.$t$, $t$La source n’a pas encore indiqué le résultat de ce vote : le site le revérifie à chaque import et ne le devine pas.$t$),
('it', $t$resultat-en-attente-aide$t$, $t$La fonte non ha ancora indicato l’esito: il sito lo ricontrolla a ogni importazione e non lo ipotizza.$t$, $t$La source n’a pas encore indiqué le résultat de ce vote : le site le revérifie à chaque import et ne le devine pas.$t$)
ON CONFLICT DO NOTHING;
