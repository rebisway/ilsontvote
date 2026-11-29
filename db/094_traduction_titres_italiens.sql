-- Traduction automatique des titres italiens vers l'anglais et le français. Le titre original reste dans « titre » ; l'anglais va dans « titre_en »,
-- le français dans la nouvelle colonne « titre_fr ». Mémoire des traductions : un titre n'est traduit qu'une fois par langue.

BEGIN;

ALTER TABLE scrutins ADD COLUMN IF NOT EXISTS titre_fr text;

CREATE TABLE IF NOT EXISTS traductions_titres_it (
    it         text        NOT NULL,
    langue     text        NOT NULL CHECK (langue IN ('en', 'fr')),
    texte      text        NOT NULL,
    modele     text        NOT NULL,
    traduit_le timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (it, langue)
);

-- Les imports italiens recopiaient le titre italien dans « titre_en » : ce n'est pas un titre anglais.
UPDATE scrutins SET titre_en = NULL, titre_en_auto = false WHERE chambre IN ('ITCAMERA', 'ITSENATE') AND titre_en = titre;

-- La traduction passe après les imports italiens (et avant les statistiques et l'export), pour traduire les votes du jour.
UPDATE import_taches SET ordre = GREATEST(ordre, (SELECT max(ordre) + 1 FROM import_taches WHERE code IN ('italie', 'italie_senat'))) WHERE code = 'traductions';

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$trad-auto-info-it$t$, $t$Titre traduit automatiquement de l’italien : seul le titre original fait foi.$t$, $t$Titre traduit automatiquement de l’italien : seul le titre original fait foi.$t$),
('en', $t$trad-auto-info-it$t$, $t$Title automatically translated from Italian: only the original title is authoritative.$t$, $t$Titre traduit automatiquement de l’italien : seul le titre original fait foi.$t$),
('de', $t$trad-auto-info-it$t$, $t$Titel automatisch aus dem Italienischen übersetzt: Maßgeblich ist nur der Originaltitel.$t$, $t$Titre traduit automatiquement de l’italien : seul le titre original fait foi.$t$),
('it', $t$trad-auto-info-it$t$, $t$Titolo tradotto automaticamente dall’italiano: fa fede solo il titolo originale.$t$, $t$Titre traduit automatiquement de l’italien : seul le titre original fait foi.$t$)
ON CONFLICT DO NOTHING;

COMMIT;
