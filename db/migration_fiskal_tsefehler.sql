--
-- Ergänzt fiskal_beleg um den TSE-Fehlertext.
-- Belege mit fehlgeschlagener Signatur werden mit status = 2 (Abgebrochen,
-- nicht signiert) und ohne Eintrag in fiskal_signatur gespeichert.
--
ALTER TABLE public.fiskal_beleg ADD COLUMN IF NOT EXISTS tsefehler text;
