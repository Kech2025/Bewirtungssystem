using Npgsql;
using NpgsqlTypes;

namespace Bewirtung.Webserver.Data
{
    /// <summary>
    /// Datenzugriff für Word-Vorlagen (Tabelle wordvorlage).
    /// Es wird nur die eine Preislisten-Vorlage verwaltet (erster/einziger Datensatz).
    /// </summary>
    public class WordVorlageRepository
    {
        private readonly Database _database;

        public WordVorlageRepository(Database database)
        {
            _database = database;
        }

        /// <summary>
        /// Liefert die gespeicherte Vorlage oder null, wenn keine vorhanden ist.
        /// </summary>
        public WordVorlage? Get()
        {
            using var connection = _database.CreateConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id, dateiname, komplett, bewirtungsdatum, inhalt, fusszeile FROM wordvorlage WHERE COALESCE(komplett, false) = true AND COALESCE(vorlage, false) = true ORDER BY id LIMIT 1;";
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            byte[] inhalt = Array.Empty<byte>();
            if (!reader.IsDBNull(4))
            {
                inhalt = (byte[])reader.GetValue(4);
            }

            string fusszeile = string.Empty;
            if (!reader.IsDBNull(5))
            {
                fusszeile = reader.GetString(5);
            }

            return new WordVorlage
            {
                Id = reader.GetInt32(0),
                Dateiname = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                Komplett = !reader.IsDBNull(2) && reader.GetBoolean(2),
                Bewirtungsdatum = reader.IsDBNull(3) ? DateTime.MinValue : reader.GetDateTime(3),
                Inhalt = inhalt,
                Fusszeile = fusszeile
            };
        }

        /// <summary>
        /// Speichert die Vorlage. Vorhandene Vorlage wird aktualisiert, sonst eingefügt.
        /// </summary>
        public void Save(string dateiname, byte[] inhalt, string? fusszeile)
        {
            using var connection = _database.CreateConnection();

            var id = VorlageId(connection);

            using var command = connection.CreateCommand();
            if (id.HasValue)
            {
                command.CommandText = @"
                    UPDATE wordvorlage
                    SET inhalt = @inhalt, dateiname = @dateiname, fusszeile = @fusszeile, komplett = true, vorlage = true, bewirtungsdatum = NULL
                    WHERE id = @id;";
                command.Parameters.AddWithValue("id", id.Value);
            }
            else
            {
                command.CommandText = @"
                    INSERT INTO wordvorlage (inhalt, dateiname, fusszeile, komplett, vorlage, bewirtungsdatum)
                    VALUES (@inhalt, @dateiname, @fusszeile, true, true, null);";
            }

            command.Parameters.Add("inhalt", NpgsqlDbType.Bytea).Value = inhalt;
            command.Parameters.AddWithValue("dateiname", (object?)dateiname ?? DBNull.Value);
            command.Parameters.AddWithValue("fusszeile", (object?)fusszeile ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        /// <summary>
        /// Ändert nur den Fusstext der vorhandenen Vorlage. Liefert false, wenn keine Vorlage existiert.
        /// </summary>
        public bool SaveFusszeile(string? fusszeile)
        {
            using var connection = _database.CreateConnection();
            var id = VorlageId(connection);
            if (!id.HasValue)
            {
                return false;
            }

            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE wordvorlage SET fusszeile = @fusszeile WHERE id = @id;";
            command.Parameters.AddWithValue("id", id.Value);
            command.Parameters.AddWithValue("fusszeile", (object?)fusszeile ?? DBNull.Value);
            command.ExecuteNonQuery();
            return true;
        }

        private static long? VorlageId(NpgsqlConnection connection)
        {
            using var select = connection.CreateCommand();
            select.CommandText = "SELECT id FROM wordvorlage WHERE COALESCE(vorlage, false) = true ORDER BY id LIMIT 1;";
            var result = select.ExecuteScalar();
            return result != null && result != DBNull.Value ? Convert.ToInt64(result) : null;
        }

        /// <summary>
        /// Speichert eine fertig generierte Preisliste als neuen Datensatz mit komplett = true.
        /// </summary>
        public void KompletteSpeichern(string dateiname, byte[] inhalt, DateTime bewirtungsdatum)
        {
            using var connection = _database.CreateConnection();

            using var command = connection.CreateCommand();
            command.CommandText = @"
                INSERT INTO wordvorlage (inhalt, dateiname, komplett, vorlage, bewirtungsdatum)
                VALUES (@inhalt, @dateiname, true, false, @bewirtungsdatum);";
            command.Parameters.Add("inhalt", NpgsqlDbType.Bytea).Value = inhalt;
            command.Parameters.AddWithValue("dateiname", (object?)dateiname ?? DBNull.Value);
            command.Parameters.AddWithValue("bewirtungsdatum", (object?)bewirtungsdatum ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
    }
}
