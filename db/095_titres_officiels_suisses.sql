-- Suisse : titres officiels des votes en allemand et en italien (publiés par la source). Le titre français reste dans « titre ».

BEGIN;

ALTER TABLE scrutins ADD COLUMN IF NOT EXISTS titre_de text, ADD COLUMN IF NOT EXISTS titre_it text;

-- L'import recopiait le titre français comme « titre anglais » : ce n'en est pas un.
UPDATE scrutins SET titre_en = NULL, titre_en_auto = false WHERE chambre IN ('CHNR', 'CHSR') AND titre_en = titre;

COMMIT;
