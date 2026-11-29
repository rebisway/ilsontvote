-- /lois : date d’adoption des textes votés non promulgués, et tri par cette date.

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$loi-adoptee-le$t$, $t$adopté le {0}$t$, $t$adopté le {0}$t$),
('en', $t$loi-adoptee-le$t$, $t$passed on {0}$t$, $t$adopté le {0}$t$),
('de', $t$loi-adoptee-le$t$, $t$angenommen am {0}$t$, $t$adopté le {0}$t$),
('it', $t$loi-adoptee-le$t$, $t$approvata il {0}$t$, $t$adopté le {0}$t$),
('fr', $t$trier-adoption$t$, $t$Trier : date d’adoption$t$, $t$Trier : date d’adoption$t$),
('en', $t$trier-adoption$t$, $t$Sort: date passed$t$, $t$Trier : date d’adoption$t$),
('de', $t$trier-adoption$t$, $t$Sortieren: Annahmedatum$t$, $t$Trier : date d’adoption$t$),
('it', $t$trier-adoption$t$, $t$Ordina: data di approvazione$t$, $t$Trier : date d’adoption$t$),
('fr', $t$adoption-court$t$, $t$adoption$t$, $t$adoption$t$),
('en', $t$adoption-court$t$, $t$passed$t$, $t$adoption$t$),
('de', $t$adoption-court$t$, $t$Annahme$t$, $t$adoption$t$),
('it', $t$adoption-court$t$, $t$approvazione$t$, $t$adoption$t$)
ON CONFLICT DO NOTHING;
