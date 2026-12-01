--
-- Stammdaten für den DSFinV-K-Export (Kasseninhaber, Standort, Kasse, TSE).
-- Die Tabelle wird vom Webserver auch automatisch angelegt; dieses Skript dient
-- der manuellen Einrichtung bzw. Dokumentation.
--
CREATE TABLE IF NOT EXISTS public.fiskal_stammdaten (
	id                  integer PRIMARY KEY CHECK (id = 1),
	name                text NOT NULL DEFAULT '',
	strasse             text NOT NULL DEFAULT '',
	plz                 text NOT NULL DEFAULT '',
	ort                 text NOT NULL DEFAULT '',
	land                text NOT NULL DEFAULT 'DEU',
	steuernummer        text NOT NULL DEFAULT '',
	ustid               text NOT NULL DEFAULT '',
	loc_name            text NOT NULL DEFAULT '',
	loc_strasse         text NOT NULL DEFAULT '',
	loc_plz             text NOT NULL DEFAULT '',
	loc_ort             text NOT NULL DEFAULT '',
	loc_land            text NOT NULL DEFAULT 'DEU',
	loc_ustid           text NOT NULL DEFAULT '',
	kasse_brand         text NOT NULL DEFAULT '',
	kasse_modell        text NOT NULL DEFAULT '',
	kasse_seriennr      text NOT NULL DEFAULT '',
	kasse_sw_brand      text NOT NULL DEFAULT '',
	kasse_sw_version    text NOT NULL DEFAULT '',
	kasse_basiswaehrung text NOT NULL DEFAULT 'EUR',
	tse_serial          text NOT NULL DEFAULT '',
	tse_sig_algo        text NOT NULL DEFAULT '',
	tse_zeitformat      text NOT NULL DEFAULT 'unixTime',
	tse_pd_encoding     text NOT NULL DEFAULT 'UTF-8',
	tse_public_key      text NOT NULL DEFAULT '',
	tse_zertifikat_i    text NOT NULL DEFAULT '',
	tse_zertifikat_ii   text NOT NULL DEFAULT '',
	geaendert_am        timestamptz NOT NULL DEFAULT now(),
	geaendert_von       text NOT NULL DEFAULT ''
);
INSERT INTO public.fiskal_stammdaten (id) VALUES (1) ON CONFLICT (id) DO NOTHING;
