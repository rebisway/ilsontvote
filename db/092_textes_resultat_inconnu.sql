-- Résultat d'un scrutin absent : affiché comme tel (auparavant « Rejeté » à tort).

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$resultat-inconnu$t$, $t$Résultat non publié$t$, $t$Résultat non publié$t$),
('en', $t$resultat-inconnu$t$, $t$Result not published$t$, $t$Résultat non publié$t$),
('de', $t$resultat-inconnu$t$, $t$Ergebnis nicht veröffentlicht$t$, $t$Résultat non publié$t$),
('it', $t$resultat-inconnu$t$, $t$Esito non pubblicato$t$, $t$Résultat non publié$t$),
('fr', $t$resultat-inconnu-aide$t$, $t$La source n’a pas (ou pas encore) publié de résultat pour ce vote : le site ne le devine pas.$t$, $t$La source n’a pas (ou pas encore) publié de résultat pour ce vote : le site ne le devine pas.$t$),
('en', $t$resultat-inconnu-aide$t$, $t$The source has not (or not yet) published a result for this vote: the site does not guess it.$t$, $t$La source n’a pas (ou pas encore) publié de résultat pour ce vote : le site ne le devine pas.$t$),
('de', $t$resultat-inconnu-aide$t$, $t$Die Quelle hat (noch) kein Ergebnis zu dieser Abstimmung veröffentlicht: Die Website errät es nicht.$t$, $t$La source n’a pas (ou pas encore) publié de résultat pour ce vote : le site ne le devine pas.$t$),
('it', $t$resultat-inconnu-aide$t$, $t$La fonte non ha (ancora) pubblicato l’esito di questa votazione: il sito non lo ipotizza.$t$, $t$La source n’a pas (ou pas encore) publié de résultat pour ce vote : le site ne le devine pas.$t$)
ON CONFLICT DO NOTHING;
