using Npgsql;

namespace Bewirtung.Fiskal
{
    /// <summary>
    /// Stammdaten für den DSFinV-K-Export (Kasseninhaber, Standort, Kasse, TSE).
    /// Diese Angaben liegen nicht in den Bewegungsdaten und werden einmalig gepflegt.
    /// </summary>
    public class FiskalStammdaten
    {
        // Kasseninhaber (pa.csv / cashpointclosing.csv)
        public string Name { get; set; } = string.Empty;
        public string Strasse { get; set; } = string.Empty;
        public string Plz { get; set; } = string.Empty;
        public string Ort { get; set; } = string.Empty;
        public string Land { get; set; } = "DEU";
        public string SteuerNummer { get; set; } = string.Empty;
        public string UstId { get; set; } = string.Empty;

        // Standort (location.csv)
        public string LocName { get; set; } = string.Empty;
        public string LocStrasse { get; set; } = string.Empty;
        public string LocPlz { get; set; } = string.Empty;
        public string LocOrt { get; set; } = string.Empty;
        public string LocLand { get; set; } = "DEU";
        public string LocUstId { get; set; } = string.Empty;

        // Kasse (cashregister.csv)
        public string KasseBrand { get; set; } = string.Empty;
        public string KasseModell { get; set; } = string.Empty;
        public string KasseSerienNr { get; set; } = string.Empty;
        public string KasseSwBrand { get; set; } = string.Empty;
        public string KasseSwVersion { get; set; } = string.Empty;
        public string KasseBasisWaehrung { get; set; } = "EUR";

        // TSE (tse.csv)
        public string TseSerial { get; set; } = string.Empty;
        public string TseSigAlgo { get; set; } = string.Empty;
        public string TseZeitformat { get; set; } = "unixTime";
        public string TsePdEncoding { get; set; } = "UTF-8";
        public string TsePublicKey { get; set; } = string.Empty;
        public string TseZertifikatI { get; set; } = string.Empty;
        public string TseZertifikatII { get; set; } = string.Empty;

        public DateTime GeaendertAm { get; set; }
        public string GeaendertVon { get; set; } = string.Empty;

        /// <summary>Liefert die Bezeichnungen fehlender Pflichtangaben.</summary>
        public List<string> FehlendePflichtangaben()
        {
            var fehlt = new List<string>();
            void Pruefe(string wert, string name) { if (string.IsNullOrWhiteSpace(wert)) fehlt.Add(name); }
            Pruefe(Name, "Name Kasseninhaber");
            Pruefe(Strasse, "Straße Kasseninhaber");
            Pruefe(Plz, "PLZ Kasseninhaber");
            Pruefe(Ort, "Ort Kasseninhaber");
            if (string.IsNullOrWhiteSpace(SteuerNummer) && string.IsNullOrWhiteSpace(UstId))
                fehlt.Add("Steuernummer oder USt-IdNr.");
            Pruefe(LocName, "Standortname");
            Pruefe(KasseBrand, "Kassenhersteller");
            Pruefe(KasseModell, "Kassenmodell");
            Pruefe(KasseSerienNr, "Kassen-Seriennummer");
            Pruefe(KasseSwBrand, "Software-Hersteller");
            Pruefe(KasseSwVersion, "Software-Version");
            Pruefe(TseSerial, "TSE-Seriennummer");
            Pruefe(TseSigAlgo, "TSE-Signaturalgorithmus");
            Pruefe(TsePublicKey, "TSE-Public-Key");
            Pruefe(TseZertifikatI, "TSE-Zertifikat");
            return fehlt;
        }
    }

    /// <summary>Liest/schreibt die Stammdaten in der Tabelle fiskal_stammdaten (genau eine Zeile).</summary>
    public class FiskalStammdatenRepository
    {
        private readonly string _connectionString;
        private bool _tabelleGeprueft;

        private static readonly string[] Spalten =
        {
            "name", "strasse", "plz", "ort", "land", "steuernummer", "ustid",
            "loc_name", "loc_strasse", "loc_plz", "loc_ort", "loc_land", "loc_ustid",
            "kasse_brand", "kasse_modell", "kasse_seriennr", "kasse_sw_brand", "kasse_sw_version", "kasse_basiswaehrung",
            "tse_serial", "tse_sig_algo", "tse_zeitformat", "tse_pd_encoding", "tse_public_key",
            "tse_zertifikat_i", "tse_zertifikat_ii"
        };

        public FiskalStammdatenRepository(string connectionString)
        {
            _connectionString = connectionString;
        }

        public async Task<FiskalStammdaten> LadenAsync(CancellationToken abbruch = default)
        {
            await using var con = await OeffneAsync(abbruch).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                $"SELECT {string.Join(", ", Spalten)}, geaendert_am, geaendert_von FROM public.fiskal_stammdaten WHERE id = 1", con);
            await using var r = await cmd.ExecuteReaderAsync(abbruch).ConfigureAwait(false);
            var s = new FiskalStammdaten();
            if (!await r.ReadAsync(abbruch).ConfigureAwait(false))
                return s;

            string T(int i) => r.IsDBNull(i) ? string.Empty : r.GetString(i);
            s.Name = T(0); s.Strasse = T(1); s.Plz = T(2); s.Ort = T(3); s.Land = T(4);
            s.SteuerNummer = T(5); s.UstId = T(6);
            s.LocName = T(7); s.LocStrasse = T(8); s.LocPlz = T(9); s.LocOrt = T(10); s.LocLand = T(11); s.LocUstId = T(12);
            s.KasseBrand = T(13); s.KasseModell = T(14); s.KasseSerienNr = T(15); s.KasseSwBrand = T(16);
            s.KasseSwVersion = T(17); s.KasseBasisWaehrung = T(18);
            s.TseSerial = T(19); s.TseSigAlgo = T(20); s.TseZeitformat = T(21); s.TsePdEncoding = T(22);
            s.TsePublicKey = T(23); s.TseZertifikatI = T(24); s.TseZertifikatII = T(25);
            s.GeaendertAm = r.GetDateTime(26);
            s.GeaendertVon = T(27);
            return s;
        }

        /// <summary>Synchrone Variante für den Export.</summary>
        public FiskalStammdaten Laden() => LadenAsync().GetAwaiter().GetResult();

        public async Task SpeichernAsync(FiskalStammdaten s, string geaendertVon, CancellationToken abbruch = default)
        {
            var werte = new[]
            {
                s.Name, s.Strasse, s.Plz, s.Ort, s.Land, s.SteuerNummer, s.UstId,
                s.LocName, s.LocStrasse, s.LocPlz, s.LocOrt, s.LocLand, s.LocUstId,
                s.KasseBrand, s.KasseModell, s.KasseSerienNr, s.KasseSwBrand, s.KasseSwVersion, s.KasseBasisWaehrung,
                s.TseSerial, s.TseSigAlgo, s.TseZeitformat, s.TsePdEncoding, s.TsePublicKey,
                s.TseZertifikatI, s.TseZertifikatII
            };

            await using var con = await OeffneAsync(abbruch).ConfigureAwait(false);
            var setzen = string.Join(", ", Spalten.Select(sp => $"{sp} = @{sp}"));
            await using var cmd = new NpgsqlCommand(
                $"UPDATE public.fiskal_stammdaten SET {setzen}, geaendert_am = now(), geaendert_von = @von WHERE id = 1", con);
            for (var i = 0; i < Spalten.Length; i++)
                cmd.Parameters.AddWithValue(Spalten[i], (werte[i] ?? string.Empty).Trim());
            cmd.Parameters.AddWithValue("von", geaendertVon);
            await cmd.ExecuteNonQueryAsync(abbruch).ConfigureAwait(false);
        }

        private async Task<NpgsqlConnection> OeffneAsync(CancellationToken abbruch)
        {
            var con = new NpgsqlConnection(_connectionString);
            await con.OpenAsync(abbruch).ConfigureAwait(false);
            if (!_tabelleGeprueft)
            {
                await using var cmd = new NpgsqlCommand(Schema, con);
                await cmd.ExecuteNonQueryAsync(abbruch).ConfigureAwait(false);
                _tabelleGeprueft = true;
            }
            return con;
        }

        public const string Schema = """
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
            """;
    }
}
