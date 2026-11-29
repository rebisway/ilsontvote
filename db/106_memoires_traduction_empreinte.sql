-- Mémoires de traduction : un titre peut dépasser la taille maximale d'une entrée d'index (2 704 octets ; échec constaté sur un titre de 4 280 octets).
-- La clé porte désormais sur l'empreinte md5 du texte d'origine.

BEGIN;

ALTER TABLE traductions_titres DROP CONSTRAINT IF EXISTS traductions_titres_pkey;
CREATE UNIQUE INDEX IF NOT EXISTS ux_traductions_titres ON traductions_titres (md5(fr));
ALTER TABLE traductions_titres_fr DROP CONSTRAINT IF EXISTS traductions_titres_fr_pkey;
CREATE UNIQUE INDEX IF NOT EXISTS ux_traductions_titres_fr ON traductions_titres_fr (md5(en));
ALTER TABLE traductions_titres_it DROP CONSTRAINT IF EXISTS traductions_titres_it_pkey;
CREATE UNIQUE INDEX IF NOT EXISTS ux_traductions_titres_it ON traductions_titres_it (md5(it), langue);
ALTER TABLE traductions_titres_de DROP CONSTRAINT IF EXISTS traductions_titres_de_pkey;
CREATE UNIQUE INDEX IF NOT EXISTS ux_traductions_titres_de ON traductions_titres_de (md5(original), langue);
ALTER TABLE traductions_cc DROP CONSTRAINT IF EXISTS traductions_cc_pkey;
CREATE UNIQUE INDEX IF NOT EXISTS ux_traductions_cc ON traductions_cc (md5(original), langue);

COMMIT;
