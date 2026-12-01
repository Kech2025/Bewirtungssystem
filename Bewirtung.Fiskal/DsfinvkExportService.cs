using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Bewirtung.Fiskal
{
	/// <summary>
	/// Erzeugt den DSFinV-K-Export (Version 2.x) als ZIP: Einzelaufzeichnungen,
	/// Stammdaten, Kassenabschlussdaten sowie index.xml (GDPdU-Beschreibungsstandard).
	///
	/// Gliederung: Jeder Kalendertag je Kasse bildet einen Kassenabschluss
	/// (Z_KASSE_ID, Z_ERSTELLUNG, Z_NR). Die Z_NR wird fortlaufend je Kasse über
	/// alle Tage mit Belegen vergeben und ist dadurch bei jedem Export identisch.
	///
	/// Belege mit fehlgeschlagener TSE-Signatur (Status Abgebrochen) werden
	/// vollständig exportiert; in transactions_tse.csv sind die Signaturfelder leer
	/// und der Ausfallgrund steht in TSE_TA_FEHLER.
	/// </summary>
	public class DsfinvkExportService
	{
		private const string TaxonomieVersion = "2.3";
		private const string DtdDatei = "gdpdu-01-09-2004.dtd";
		private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

		private readonly FiskalRepository _repository;
		private readonly FiskalStammdatenRepository _stammdatenRepository;

		public DsfinvkExportService(FiskalRepository repository, FiskalStammdatenRepository stammdatenRepository)
		{
			_repository = repository;
			_stammdatenRepository = stammdatenRepository;
		}

		/// <summary>Liefert die fehlenden Pflicht-Stammdaten (leer = vollständig).</summary>
		public List<string> PruefeStammdaten() => _stammdatenRepository.Laden().FehlendePflichtangaben();

		/// <summary>
		/// Baut das Export-ZIP für den Zeitraum [von, bis) (bis exklusiv) und liefert
		/// die ZIP-Bytes zurück.
		/// </summary>
		public byte[] ErstelleExportZip(DateTime vonInklusive, DateTime bisExklusive, string? kasseId = null)
		{
			var stamm = _stammdatenRepository.Laden();
			var belege = _repository.GetBelegeMitDetails(vonInklusive, bisExklusive, kasseId);
			var tageJeKasse = _repository.GetBelegTageJeKasse(bisExklusive);
			var abschluesse = BildeAbschluesse(belege, tageJeKasse);

			var tabellen = BaueTabellen(abschluesse, belege, stamm);

			using var speicher = new MemoryStream();
			using (var archiv = new ZipArchive(speicher, ZipArchiveMode.Create, leaveOpen: true))
			{
				foreach (var t in tabellen)
				{
					SchreibeEintrag(archiv, t.Datei, t.AlsCsv());
				}
				SchreibeEintrag(archiv, "index.xml", BaueIndexXml(tabellen, vonInklusive, bisExklusive));

				var dtd = Path.Combine(AppContext.BaseDirectory, DtdDatei);
				if (File.Exists(dtd))
				{
					SchreibeEintrag(archiv, DtdDatei, File.ReadAllText(dtd));
				}

				var hinweise = new List<string>();
				var fehlend = stamm.FehlendePflichtangaben();
				if (fehlend.Count > 0)
					hinweise.Add("Fehlende Stammdaten: " + string.Join(", ", fehlend));
				if (!File.Exists(dtd))
					hinweise.Add($"Die Datei {DtdDatei} (BMF) lag nicht vor und muss beigefügt werden.");
				var ohneSignatur = belege.Count(b => b.Signatur is null);
				if (ohneSignatur > 0)
					hinweise.Add($"{ohneSignatur} Beleg(e) ohne TSE-Signatur (TSE-Ausfall, siehe TSE_TA_FEHLER).");
				if (hinweise.Count > 0)
					SchreibeEintrag(archiv, "HINWEIS.txt", string.Join("\r\n", hinweise));
			}

			return speicher.ToArray();
		}

		/// <summary>
		/// Erzeugt das Export-ZIP für den Zeitraum [von, bis) und speichert es als Datei
		/// in das angegebene Zielverzeichnis (z. B. ein am Server eingehängter USB-Stick).
		/// Liefert den vollständigen Pfad der geschriebenen Datei zurück.
		/// </summary>
		public string SpeichereExportZip(string zielVerzeichnis, DateTime vonInklusive, DateTime bisExklusive, string? kasseId = null)
		{
			if (string.IsNullOrWhiteSpace(zielVerzeichnis))
			{
				throw new ArgumentException("Es ist kein Zielverzeichnis konfiguriert.", nameof(zielVerzeichnis));
			}

			if (!Directory.Exists(zielVerzeichnis))
			{
				throw new DirectoryNotFoundException(
					$"Das Zielverzeichnis \"{zielVerzeichnis}\" wurde nicht gefunden. " +
					"Ist der USB-Stick eingesteckt und korrekt eingehängt?");
			}

			var bytes = ErstelleExportZip(vonInklusive, bisExklusive, kasseId);

			var dateiname = $"dsfinvk_export_{vonInklusive:yyyyMMdd}_{bisExklusive.AddDays(-1):yyyyMMdd}_{DateTime.Now:HHmmss}.zip";
			var zielPfad = Path.Combine(zielVerzeichnis, dateiname);

			File.WriteAllBytes(zielPfad, bytes);

			return zielPfad;
		}

		// ------------------------------------------------------------------
		// Kassenabschlüsse
		// ------------------------------------------------------------------

		private sealed class Abschluss
		{
			public string KasseId = string.Empty;
			public DateTime Tag;
			public long ZNr;
			public DateTime Erstellung;
			public List<FiskalBeleg> Belege = new();
		}

		private static List<Abschluss> BildeAbschluesse(List<FiskalBeleg> belege, Dictionary<string, List<DateTime>> tageJeKasse)
		{
			var liste = new List<Abschluss>();
			foreach (var gruppe in belege.GroupBy(b => (b.KasseId, Tag: b.StartZeitpunkt.Date)).OrderBy(g => g.Key.KasseId).ThenBy(g => g.Key.Tag))
			{
				var zNr = tageJeKasse.TryGetValue(gruppe.Key.KasseId, out var tage)
					? tage.IndexOf(gruppe.Key.Tag) + 1
					: 0;
				var sortiert = gruppe.OrderBy(b => b.BelegNummer).ToList();
				liste.Add(new Abschluss
				{
					KasseId = gruppe.Key.KasseId,
					Tag = gruppe.Key.Tag,
					ZNr = zNr,
					Erstellung = sortiert.Max(b => b.EndZeitpunkt == DateTime.MinValue ? b.StartZeitpunkt : b.EndZeitpunkt),
					Belege = sortiert
				});
			}
			return liste;
		}

		// ------------------------------------------------------------------
		// Tabellen
		// ------------------------------------------------------------------

		private enum Typ { Text, Ganzzahl, Betrag, Menge, Datum, DatumZeit }

		private sealed class Tabelle
		{
			public string Datei = string.Empty;
			public string Name = string.Empty;
			public string Beschreibung = string.Empty;
			public (string Name, Typ Typ)[] Spalten = Array.Empty<(string, Typ)>();
			public int AnzahlSchluessel = 3;
			public List<object?[]> Zeilen = new();

			public string AlsCsv()
			{
				var sb = new StringBuilder();
				sb.Append(string.Join(";", Spalten.Select(s => s.Name))).Append("\r\n");
				foreach (var z in Zeilen)
				{
					for (var i = 0; i < Spalten.Length; i++)
					{
						if (i > 0) sb.Append(';');
						sb.Append(Formatiere(i < z.Length ? z[i] : null, Spalten[i].Typ));
					}
					sb.Append("\r\n");
				}
				return sb.ToString();
			}
		}

		private static readonly (string, Typ)[] ZSchluessel =
		{
			("Z_KASSE_ID", Typ.Text), ("Z_ERSTELLUNG", Typ.DatumZeit), ("Z_NR", Typ.Ganzzahl)
		};

		private static (string, Typ)[] MitSchluessel(params (string, Typ)[] spalten) => ZSchluessel.Concat(spalten).ToArray();

		private static object?[] Z(Abschluss a, params object?[] werte) =>
			new object?[] { a.KasseId, a.Erstellung, a.ZNr }.Concat(werte).ToArray();

		private static List<Tabelle> BaueTabellen(List<Abschluss> abschluesse, List<FiskalBeleg> belege, FiskalStammdaten s)
		{
			var abschlussJeBeleg = abschluesse.SelectMany(a => a.Belege.Select(b => (b.Id, a))).ToDictionary(x => x.Id, x => x.a);

			// ---------- Einzelaufzeichnungen ----------
			var transactions = new Tabelle
			{
				Datei = "transactions.csv", Name = "Bonkopf", Beschreibung = "Bonkopf",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("BON_NR", Typ.Ganzzahl), ("BON_TYP", Typ.Text), ("BON_NAME", Typ.Text),
					("TERMINAL_ID", Typ.Text), ("BON_STORNO", Typ.Ganzzahl), ("BON_START", Typ.DatumZeit), ("BON_ENDE", Typ.DatumZeit),
					("BEDIENER_ID", Typ.Text), ("BEDIENER_NAME", Typ.Text), ("UMS_BRUTTO", Typ.Betrag),
					("KUNDE_NAME", Typ.Text), ("KUNDE_ID", Typ.Text), ("KUNDE_TYP", Typ.Text), ("KUNDE_STRASSE", Typ.Text),
					("KUNDE_PLZ", Typ.Text), ("KUNDE_ORT", Typ.Text), ("KUNDE_LAND", Typ.Text), ("KUNDE_USTID", Typ.Text),
					("BON_NOTIZ", Typ.Text))
			};
			var transactionsVat = new Tabelle
			{
				Datei = "transactions_vat.csv", Name = "Bonkopf_USt", Beschreibung = "Bonkopf - Umsatzsteuer",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("UST_SCHLUESSEL", Typ.Ganzzahl), ("BON_BRUTTO", Typ.Betrag),
					("BON_NETTO", Typ.Betrag), ("BON_UST", Typ.Betrag))
			};
			var allocationGroups = new Tabelle
			{
				Datei = "allocation_groups.csv", Name = "Bonkopf_AbrKreis", Beschreibung = "Bonkopf - Abrechnungskreise",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("ABRECHNUNGSKREIS", Typ.Text))
			};
			var datapayment = new Tabelle
			{
				Datei = "datapayment.csv", Name = "Bonkopf_Zahlarten", Beschreibung = "Bonkopf - Zahlarten",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("ZAHLART_TYP", Typ.Text), ("ZAHLART_NAME", Typ.Text),
					("ZAHLWAEH_CODE", Typ.Text), ("ZAHLWAEH_BETRAG", Typ.Betrag), ("BASISWAEH_BETRAG", Typ.Betrag))
			};
			var references = new Tabelle
			{
				Datei = "references.csv", Name = "Bon_Referenzen", Beschreibung = "Bon - Referenzen",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("POS_ZEILE", Typ.Text), ("REF_TYP", Typ.Text), ("REF_NAME", Typ.Text),
					("REF_DATUM", Typ.DatumZeit), ("REF_Z_KASSE_ID", Typ.Text), ("REF_Z_NR", Typ.Ganzzahl), ("REF_BON_ID", Typ.Text))
			};
			var transactionsTse = new Tabelle
			{
				Datei = "transactions_tse.csv", Name = "TSE_Transaktionen", Beschreibung = "TSE - Transaktionen",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("TSE_ID", Typ.Ganzzahl), ("TSE_TANR", Typ.Ganzzahl),
					("TSE_TA_START", Typ.Text), ("TSE_TA_ENDE", Typ.Text), ("TSE_TA_VORGANGSART", Typ.Text),
					("TSE_TA_SIGZ", Typ.Ganzzahl), ("TSE_TA_SIG", Typ.Text), ("TSE_TA_FEHLER", Typ.Text),
					("TSE_TA_VORGANGSDATEN", Typ.Text))
			};
			var lines = new Tabelle
			{
				Datei = "lines.csv", Name = "Bonpos", Beschreibung = "Bonpositionen",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("POS_ZEILE", Typ.Text), ("GUTSCHEIN_NR", Typ.Text),
					("ARTIKELTEXT", Typ.Text), ("POS_TERMINAL_ID", Typ.Text), ("GV_TYP", Typ.Text), ("GV_NAME", Typ.Text),
					("INHAUS", Typ.Ganzzahl), ("P_STORNO", Typ.Ganzzahl), ("AGENTUR_ID", Typ.Ganzzahl), ("ART_NR", Typ.Text),
					("GTIN", Typ.Text), ("WARENGR_ID", Typ.Text), ("WARENGR", Typ.Text), ("MENGE", Typ.Menge),
					("FAKTOR", Typ.Menge), ("EINHEIT", Typ.Text), ("STK_BR", Typ.Betrag))
			};
			var linesVat = new Tabelle
			{
				Datei = "lines_vat.csv", Name = "Bonpos_USt", Beschreibung = "Bonpositionen - Umsatzsteuer",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("POS_ZEILE", Typ.Text), ("UST_SCHLUESSEL", Typ.Ganzzahl),
					("POS_BRUTTO", Typ.Betrag), ("POS_NETTO", Typ.Betrag), ("POS_UST", Typ.Betrag))
			};
			var itemamounts = new Tabelle
			{
				Datei = "itemamounts.csv", Name = "Bonpos_Preisfindung", Beschreibung = "Bonpositionen - Preisfindung",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("POS_ZEILE", Typ.Text), ("TYP", Typ.Text),
					("UST_SCHLUESSEL", Typ.Ganzzahl), ("PF_BRUTTO", Typ.Betrag), ("PF_NETTO", Typ.Betrag), ("PF_UST", Typ.Betrag))
			};
			var subitems = new Tabelle
			{
				Datei = "subitems.csv", Name = "Bonpos_Zusatzinfo", Beschreibung = "Bonpositionen - Zusatzinformationen",
				Spalten = MitSchluessel(("BON_ID", Typ.Text), ("POS_ZEILE", Typ.Text), ("ZI_ART_NR", Typ.Text), ("ZI_GTIN", Typ.Text),
					("ZI_NAME", Typ.Text), ("ZI_WARENGR_ID", Typ.Text), ("ZI_WARENGR", Typ.Text), ("ZI_MENGE", Typ.Menge),
					("ZI_FAKTOR", Typ.Menge), ("ZI_EINHEIT", Typ.Text), ("ZI_UST_SCHLUESSEL", Typ.Ganzzahl),
					("ZI_BASISPREIS_BRUTTO", Typ.Betrag), ("ZI_BASISPREIS_NETTO", Typ.Betrag), ("ZI_BASISPREIS_UST", Typ.Betrag))
			};

			foreach (var b in belege)
			{
				var a = abschlussJeBeleg[b.Id];
				var bonId = b.Id.ToString(Inv);
				var istStorno = b.VorgangsTyp == FiskalVorgangsTyp.Storno ? 1 : 0;
				var notiz = b.Status == FiskalBelegStatus.Abgebrochen ? "TSE-Ausfall: " + b.TseFehler : null;

				var istBestellung = b.VorgangsTyp == FiskalVorgangsTyp.Bestellung;
				transactions.Zeilen.Add(Z(a, bonId, b.BelegNummer, istBestellung ? "AVBestellung" : "Beleg", null, b.KasseId, istStorno,
					b.StartZeitpunkt, b.EndZeitpunkt == DateTime.MinValue ? b.StartZeitpunkt : b.EndZeitpunkt,
					b.Bediener, b.Bediener, b.GesamtBrutto, null, null, null, null, null, null, null, null, notiz));

				foreach (var st in b.SteuerPositionen)
					transactionsVat.Zeilen.Add(Z(a, bonId, st.SteuerSchluessel, st.Brutto, st.Netto, st.Steuer));

				var zahlTyp = b.Zahlart == FiskalZahlart.Bar ? "Bar" : "Unbar";
				datapayment.Zeilen.Add(Z(a, bonId, zahlTyp, zahlTyp, s.KasseBasisWaehrung, b.GesamtBrutto, b.GesamtBrutto));

				if (b.UrsprungsBelegId is long refId)
				{
					abschlussJeBeleg.TryGetValue(refId, out var refAbschluss);
					references.Zeilen.Add(Z(a, bonId, null, "Transaktion", null, refAbschluss?.Erstellung,
						refAbschluss?.KasseId ?? b.KasseId, refAbschluss?.ZNr, refId.ToString(Inv)));
				}

				var g = b.Signatur;
				if (g is not null)
				{
					transactionsTse.Zeilen.Add(Z(a, bonId, 1, g.TransaktionsNummer,
						TseZeit(g.TseStartZeit, s.TseZeitformat), TseZeit(g.TseEndZeit, s.TseZeitformat),
						g.ProzessTyp, g.SignaturZaehler, g.Signatur, null, FiskalRepository.BaueProzessDaten(b)));
				}
				else
				{
					transactionsTse.Zeilen.Add(Z(a, bonId, 1, null, null, null, FiskalRepository.ProzessTypFuer(b), null, null,
						string.IsNullOrWhiteSpace(b.TseFehler) ? "TSE-Signatur nicht erfolgt" : b.TseFehler,
						FiskalRepository.BaueProzessDaten(b)));
				}

				foreach (var p in b.Positionen)
				{
					var posZeile = p.PositionsNummer.ToString(Inv);
					var ustSchluessel = UstSchluessel(p.MwstSatz);
					var netto = Math.Round(p.GesamtBrutto / (1 + p.MwstSatz / 100m), 2, MidpointRounding.AwayFromZero);
					var stkNetto = Math.Round(p.EinzelpreisBrutto / (1 + p.MwstSatz / 100m), 2, MidpointRounding.AwayFromZero);

					lines.Zeilen.Add(Z(a, bonId, posZeile, null, p.Artikel, b.KasseId, "Umsatz", null, 1, istStorno,
						0, null, null, null, null, p.Menge, 1m, "Stk", p.EinzelpreisBrutto));
					linesVat.Zeilen.Add(Z(a, bonId, posZeile, ustSchluessel, p.GesamtBrutto, netto, p.GesamtBrutto - netto));
					itemamounts.Zeilen.Add(Z(a, bonId, posZeile, "base_amount", ustSchluessel,
						p.EinzelpreisBrutto, stkNetto, p.EinzelpreisBrutto - stkNetto));
				}
			}

			// ---------- Stammdaten ----------
			var cashpointclosing = new Tabelle
			{
				Datei = "cashpointclosing.csv", Name = "Stamm_Abschluss", Beschreibung = "Stammdaten - Kassenabschluss",
				Spalten = MitSchluessel(("Z_BUCHUNGSTAG", Typ.Datum), ("TAXONOMIE_VERSION", Typ.Text), ("Z_START_ID", Typ.Text),
					("Z_ENDE_ID", Typ.Text), ("NAME", Typ.Text), ("STRASSE", Typ.Text), ("PLZ", Typ.Text), ("ORT", Typ.Text),
					("LAND", Typ.Text), ("STNR", Typ.Text), ("USTID", Typ.Text), ("Z_SE_ZAHLUNGEN", Typ.Betrag),
					("Z_SE_BARZAHLUNGEN", Typ.Betrag))
			};
			var location = new Tabelle
			{
				Datei = "location.csv", Name = "Stamm_Orte", Beschreibung = "Stammdaten - Orte",
				Spalten = MitSchluessel(("LOC_NAME", Typ.Text), ("LOC_STRASSE", Typ.Text), ("LOC_PLZ", Typ.Text),
					("LOC_ORT", Typ.Text), ("LOC_LAND", Typ.Text), ("LOC_USTID", Typ.Text))
			};
			var cashregister = new Tabelle
			{
				Datei = "cashregister.csv", Name = "Stamm_Kassen", Beschreibung = "Stammdaten - Kassen",
				Spalten = MitSchluessel(("KASSE_BRAND", Typ.Text), ("KASSE_MODELL", Typ.Text), ("KASSE_SERIENNR", Typ.Text),
					("KASSE_SW_BRAND", Typ.Text), ("KASSE_SW_VERSION", Typ.Text), ("KASSE_BASISWAEH_CODE", Typ.Text),
					("KEINE_UST_ZUORDNUNG", Typ.Text))
			};
			var slaves = new Tabelle
			{
				Datei = "slaves.csv", Name = "Stamm_Terminals", Beschreibung = "Stammdaten - Terminals",
				Spalten = MitSchluessel(("TERMINAL_ID", Typ.Text), ("TERMINAL_BRAND", Typ.Text), ("TERMINAL_MODELL", Typ.Text),
					("TERMINAL_SERIENNR", Typ.Text), ("TERMINAL_SW_BRAND", Typ.Text), ("TERMINAL_SW_VERSION", Typ.Text))
			};
			var pa = new Tabelle
			{
				Datei = "pa.csv", Name = "Stamm_Agenturen", Beschreibung = "Stammdaten - Agenturen",
				Spalten = MitSchluessel(("AGENTUR_ID", Typ.Ganzzahl), ("AGENTUR_NAME", Typ.Text), ("AGENTUR_STRASSE", Typ.Text),
					("AGENTUR_PLZ", Typ.Text), ("AGENTUR_ORT", Typ.Text), ("AGENTUR_LAND", Typ.Text), ("AGENTUR_STNR", Typ.Text),
					("AGENTUR_USTID", Typ.Text))
			};
			var vat = new Tabelle
			{
				Datei = "vat.csv", Name = "Stamm_USt", Beschreibung = "Stammdaten - Umsatzsteuer",
				Spalten = MitSchluessel(("UST_SCHLUESSEL", Typ.Ganzzahl), ("UST_SATZ", Typ.Betrag), ("UST_BESCHR", Typ.Text))
			};
			var tse = new Tabelle
			{
				Datei = "tse.csv", Name = "Stamm_TSE", Beschreibung = "Stammdaten - TSE",
				Spalten = MitSchluessel(("TSE_ID", Typ.Ganzzahl), ("TSE_SERIAL", Typ.Text), ("TSE_SIG_ALGO", Typ.Text),
					("TSE_ZEITFORMAT", Typ.Text), ("TSE_PD_ENCODING", Typ.Text), ("TSE_PUBLIC_KEY", Typ.Text),
					("TSE_ZERTIFIKAT_I", Typ.Text), ("TSE_ZERTIFIKAT_II", Typ.Text))
			};

			// ---------- Kassenabschluss ----------
			var businesscases = new Tabelle
			{
				Datei = "businesscases.csv", Name = "Z_GV_Typ", Beschreibung = "Kassenabschluss - Geschäftsvorfälle",
				Spalten = MitSchluessel(("GV_TYP", Typ.Text), ("GV_NAME", Typ.Text), ("AGENTUR_ID", Typ.Ganzzahl),
					("UST_SCHLUESSEL", Typ.Ganzzahl), ("Z_UMS_BRUTTO", Typ.Betrag), ("Z_UMS_NETTO", Typ.Betrag), ("Z_UST", Typ.Betrag))
			};
			var payment = new Tabelle
			{
				Datei = "payment.csv", Name = "Z_Zahlart", Beschreibung = "Kassenabschluss - Zahlarten",
				Spalten = MitSchluessel(("ZAHLART_TYP", Typ.Text), ("ZAHLART_NAME", Typ.Text), ("Z_ZAHLART_BETRAG", Typ.Betrag))
			};
			var cashPerCurrency = new Tabelle
			{
				Datei = "cash_per_currency.csv", Name = "Z_Waehrungen", Beschreibung = "Kassenabschluss - Bargeld nach Währungen",
				Spalten = MitSchluessel(("ZAHLART_WAEH", Typ.Text), ("ZAHLART_BETRAG_WAEH", Typ.Betrag))
			};

			var kasseSerien = string.IsNullOrWhiteSpace(s.KasseSerienNr) ? null : s.KasseSerienNr;
			foreach (var a in abschluesse)
			{
				var summe = a.Belege.Sum(b => b.GesamtBrutto);
				var bar = a.Belege.Where(b => b.Zahlart == FiskalZahlart.Bar).Sum(b => b.GesamtBrutto);
				var unbar = summe - bar;

				cashpointclosing.Zeilen.Add(Z(a, a.Tag, TaxonomieVersion, a.Belege.First().Id.ToString(Inv),
					a.Belege.Last().Id.ToString(Inv), s.Name, s.Strasse, s.Plz, s.Ort, s.Land, s.SteuerNummer, s.UstId,
					summe, bar));
				location.Zeilen.Add(Z(a, s.LocName, s.LocStrasse, s.LocPlz, s.LocOrt, s.LocLand, s.LocUstId));
				cashregister.Zeilen.Add(Z(a, s.KasseBrand, s.KasseModell, kasseSerien ?? a.KasseId, s.KasseSwBrand,
					s.KasseSwVersion, s.KasseBasisWaehrung, "0"));
				tse.Zeilen.Add(Z(a, 1, s.TseSerial, s.TseSigAlgo, s.TseZeitformat, s.TsePdEncoding, s.TsePublicKey,
					s.TseZertifikatI, s.TseZertifikatII));

				var steuern = a.Belege.SelectMany(b => b.SteuerPositionen).GroupBy(x => x.SteuerSchluessel).OrderBy(x => x.Key);
				foreach (var st in steuern)
				{
					var satz = st.First().MwstSatz;
					vat.Zeilen.Add(Z(a, st.Key, satz, $"{satz.ToString("0.##", Inv)} %"));
					businesscases.Zeilen.Add(Z(a, "Umsatz", null, 0, st.Key,
						st.Sum(x => x.Brutto), st.Sum(x => x.Netto), st.Sum(x => x.Steuer)));
				}

				if (bar != 0) payment.Zeilen.Add(Z(a, "Bar", "Bar", bar));
				if (unbar != 0) payment.Zeilen.Add(Z(a, "Unbar", "Unbar", unbar));
				cashPerCurrency.Zeilen.Add(Z(a, s.KasseBasisWaehrung, bar));
			}

			return new List<Tabelle>
			{
				transactions, transactionsVat, allocationGroups, datapayment, references, transactionsTse,
				lines, linesVat, itemamounts, subitems,
				cashpointclosing, location, cashregister, slaves, pa, vat, tse,
				businesscases, payment, cashPerCurrency
			};
		}

		// ------------------------------------------------------------------
		// index.xml (GDPdU)
		// ------------------------------------------------------------------

		private static string BaueIndexXml(List<Tabelle> tabellen, DateTime von, DateTime bis)
		{
			var sb = new StringBuilder();
			sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n");
			sb.Append($"<!DOCTYPE DataSet SYSTEM \"{DtdDatei}\">\r\n");
			sb.Append("<DataSet>\r\n");
			sb.Append("  <Version>1.0</Version>\r\n");
			sb.Append("  <DataSupplier>\r\n");
			sb.Append("    <Name>Bewirtung</Name>\r\n");
			sb.Append("    <Location>DSFinV-K Export</Location>\r\n");
			sb.Append($"    <Comment>DSFinV-K {TaxonomieVersion}, Zeitraum {von:yyyy-MM-dd} bis {bis.AddDays(-1):yyyy-MM-dd}</Comment>\r\n");
			sb.Append("  </DataSupplier>\r\n");
			sb.Append("  <Media>\r\n");
			sb.Append("    <Name>DSFinV-K</Name>\r\n");
			foreach (var t in tabellen)
			{
				sb.Append("    <Table>\r\n");
				sb.Append($"      <URL>{t.Datei}</URL>\r\n");
				sb.Append($"      <Name>{Xml(t.Name)}</Name>\r\n");
				sb.Append($"      <Description>{Xml(t.Beschreibung)}</Description>\r\n");
				sb.Append("      <Validity>\r\n");
				sb.Append($"        <Range><From>{von:dd.MM.yyyy}</From><To>{bis.AddDays(-1):dd.MM.yyyy}</To></Range>\r\n");
				sb.Append("        <Format>dd.MM.yyyy</Format>\r\n");
				sb.Append("      </Validity>\r\n");
				sb.Append("      <DecimalSymbol>,</DecimalSymbol>\r\n");
				sb.Append("      <DigitGroupingSymbol>.</DigitGroupingSymbol>\r\n");
				sb.Append("      <VariableLength>\r\n");
				sb.Append("        <ColumnDelimiter>;</ColumnDelimiter>\r\n");
				sb.Append("        <RecordDelimiter>&#13;&#10;</RecordDelimiter>\r\n");
				sb.Append("        <TextEncapsulator>\"</TextEncapsulator>\r\n");
				for (var i = 0; i < t.Spalten.Length; i++)
				{
					var (name, typ) = t.Spalten[i];
					var element = i < t.AnzahlSchluessel ? "VariablePrimaryKey" : "VariableColumn";
					sb.Append($"        <{element}>\r\n");
					sb.Append($"          <Name>{name}</Name>\r\n");
					sb.Append(typ switch
					{
						Typ.Betrag => "          <Numeric><Accuracy>2</Accuracy></Numeric>\r\n",
						Typ.Menge => "          <Numeric><Accuracy>3</Accuracy></Numeric>\r\n",
						Typ.Ganzzahl => "          <Numeric/>\r\n",
						Typ.Datum => "          <Date><Format>YYYY-MM-DD</Format></Date>\r\n",
						Typ.DatumZeit => "          <Date><Format>YYYY-MM-DDThh:mm:ss</Format></Date>\r\n",
						_ => "          <AlphaNumeric/>\r\n"
					});
					sb.Append($"        </{element}>\r\n");
				}
				sb.Append("      </VariableLength>\r\n");
				sb.Append("    </Table>\r\n");
			}
			sb.Append("  </Media>\r\n");
			sb.Append("</DataSet>\r\n");
			return sb.ToString();
		}

		// ------------------------------------------------------------------
		// Hilfsfunktionen
		// ------------------------------------------------------------------

		private static void SchreibeEintrag(ZipArchive archiv, string name, string inhalt)
		{
			var eintrag = archiv.CreateEntry(name, CompressionLevel.Optimal);
			using var schreiber = new StreamWriter(eintrag.Open(), new UTF8Encoding(false));
			schreiber.Write(inhalt);
		}

		/// <summary>DSFinV-K-Umsatzsteuerschlüssel aus dem Steuersatz.</summary>
		private static int UstSchluessel(decimal satz) => satz switch
		{
			19m => 1,
			7m => 2,
			10.7m => 3,
			5.5m => 4,
			0m => 5,
			16m => 7,
			5m => 8,
			_ => 6
		};

		private static string TseZeit(DateTime wert, string zeitformat)
		{
			if (wert == default || wert == DateTime.MinValue)
				return string.Empty;
			return zeitformat.Equals("unixTime", StringComparison.OrdinalIgnoreCase)
				? new DateTimeOffset(wert).ToUnixTimeSeconds().ToString(Inv)
				: wert.ToString("yyyy-MM-ddTHH:mm:ss", Inv);
		}

		private static string Formatiere(object? wert, Typ typ)
		{
			if (wert is null)
				return typ == Typ.Text ? "\"\"" : string.Empty;

			switch (typ)
			{
				case Typ.Betrag:
					return Convert.ToDecimal(wert, Inv).ToString("0.00", Inv).Replace('.', ',');
				case Typ.Menge:
					return Convert.ToDecimal(wert, Inv).ToString("0.000", Inv).Replace('.', ',');
				case Typ.Ganzzahl:
					return Convert.ToInt64(wert, Inv).ToString(Inv);
				case Typ.Datum:
					return wert is DateTime d ? d.ToString("yyyy-MM-dd", Inv) : wert.ToString() ?? string.Empty;
				case Typ.DatumZeit:
					if (wert is DateTime dz)
						return dz == DateTime.MinValue ? string.Empty : dz.ToString("yyyy-MM-ddTHH:mm:ss", Inv);
					return wert.ToString() ?? string.Empty;
				default:
					var text = wert.ToString() ?? string.Empty;
					return "\"" + text.Replace("\"", "\"\"") + "\"";
			}
		}

		private static string Xml(string text) =>
			text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
	}
}
