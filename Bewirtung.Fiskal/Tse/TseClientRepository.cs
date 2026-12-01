using Npgsql;

namespace Bewirtung.Fiskal.Tse
{
    /// <summary>Zuordnung eines Handys (Kasse) zu seinem fiskaly-Client.</summary>
    public class TseClientZuordnung
    {
        public string Seriennummer { get; set; } = string.Empty;
        public string? ClientId { get; set; }
        public string? Umgebung { get; set; }
        public bool Abgemeldet { get; set; }
    }

    /// <summary>
    /// Liest/schreibt die fiskaly-Client-Zuordnung in der Tabelle handy
    /// (Spalten tse_client_id, tse_client_umgebung).
    /// </summary>
    public class TseClientRepository
    {
        private readonly string _connectionString;

        public TseClientRepository(string connectionString)
        {
            _connectionString = connectionString;
        }

        /// <summary>Liefert die Zuordnung zur Seriennummer oder null, wenn das Handy unbekannt ist.</summary>
        public async Task<TseClientZuordnung?> LadeAsync(string seriennummer, CancellationToken abbruch = default)
        {
            await using var con = new NpgsqlConnection(_connectionString);
            await con.OpenAsync(abbruch).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                "SELECT seriennummer, tse_client_id, tse_client_umgebung, terminated FROM handy WHERE seriennummer = @s LIMIT 1", con);
            cmd.Parameters.AddWithValue("s", seriennummer);
            await using var r = await cmd.ExecuteReaderAsync(abbruch).ConfigureAwait(false);
            if (!await r.ReadAsync(abbruch).ConfigureAwait(false))
                return null;

            return new TseClientZuordnung
            {
                Seriennummer = r.GetString(0),
                ClientId = r.IsDBNull(1) ? null : r.GetString(1),
                Umgebung = r.IsDBNull(2) ? null : r.GetString(2),
                Abgemeldet = !r.IsDBNull(3) && r.GetDateTime(3) <= DateTime.Now
            };
        }

        public async Task SpeichernAsync(string seriennummer, string clientId, string umgebung, CancellationToken abbruch = default)
        {
            await using var con = new NpgsqlConnection(_connectionString);
            await con.OpenAsync(abbruch).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                "UPDATE handy SET tse_client_id = @c, tse_client_umgebung = @u WHERE seriennummer = @s", con);
            cmd.Parameters.AddWithValue("c", clientId);
            cmd.Parameters.AddWithValue("u", umgebung);
            cmd.Parameters.AddWithValue("s", seriennummer);
            await cmd.ExecuteNonQueryAsync(abbruch).ConfigureAwait(false);
        }
    }
}
