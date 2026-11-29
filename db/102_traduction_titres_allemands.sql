-- Traduction automatique des titres de votes vers l'allemand. « titre_de » reçoit la traduction, « titre_de_auto » la distingue d'un titre officiel.

BEGIN;

ALTER TABLE scrutins ADD COLUMN IF NOT EXISTS titre_de_auto boolean NOT NULL DEFAULT false;

CREATE TABLE IF NOT EXISTS traductions_titres_de (
    original   text        NOT NULL,
    langue     text        NOT NULL CHECK (langue IN ('fr', 'en', 'it')),
    texte      text        NOT NULL,
    modele     text        NOT NULL,
    traduit_le timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (original, langue)
);

INSERT INTO traductions (langue, cle, texte, source_fr) VALUES
('fr', $t$trad-auto-info-de$t$, $t$Titre traduit automatiquement : seul le titre original fait foi.$t$, $t$Titre traduit automatiquement : seul le titre original fait foi.$t$),
('en', $t$trad-auto-info-de$t$, $t$Automatically translated title: only the original is authoritative.$t$, $t$Titre traduit automatiquement : seul le titre original fait foi.$t$),
('de', $t$trad-auto-info-de$t$, $t$Automatisch übersetzter Titel: Maßgeblich ist nur das Original.$t$, $t$Titre traduit automatiquement : seul le titre original fait foi.$t$),
('it', $t$trad-auto-info-de$t$, $t$Titolo tradotto automaticamente: fa fede solo l’originale.$t$, $t$Titre traduit automatiquement : seul le titre original fait foi.$t$)
ON CONFLICT DO NOTHING;

COMMIT;
