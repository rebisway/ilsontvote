-- Traductions automatiques des libellés du Conseil constitutionnel (objet, loi déférée, solution), clé = texte français.

BEGIN;

CREATE TABLE IF NOT EXISTS traductions_cc (
    original   text        NOT NULL,
    langue     text        NOT NULL CHECK (langue IN ('en', 'de')),
    texte      text        NOT NULL,
    modele     text        NOT NULL,
    traduit_le timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (original, langue)
);

COMMIT;
