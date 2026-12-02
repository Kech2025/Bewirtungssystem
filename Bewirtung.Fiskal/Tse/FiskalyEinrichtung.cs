using System.Text;
using System.Text.Json;

namespace Bewirtung.Fiskal.Tse
{
    /// <summary>Ergebnis der Einrichtung einer neuen fiskaly-TSS.</summary>
    public class TssEinrichtungErgebnis
    {
        public string TssId { get; set; } = string.Empty;
        public string AdminPuk { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;
    }

    /// <summary>
    /// Einrichtung einer TSS über fiskaly SIGN DE v2:
    /// anlegen (CREATED, liefert PUK) → UNINITIALIZED → Admin-PIN setzen → Admin-Login
    /// → INITIALIZED → Standard-Client anlegen → Admin-Logout.
    /// </summary>
    public static class FiskalyEinrichtung
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

        private static string Basis(string? baseUrl) => (string.IsNullOrWhiteSpace(baseUrl)
            ? "https://kassensichv-middleware.fiskaly.com/api/v2" : baseUrl.Trim()).TrimEnd('/');

        public static async Task<TssEinrichtungErgebnis> NeueTssEinrichtenAsync(
            string apiKey, string apiSecret, string adminPin, string clientSeriennummer,
            string? baseUrl = null, Action<string>? fortschritt = null, CancellationToken abbruch = default)
        {
            if (adminPin.Length < 6)
                throw new ArgumentException("Die Admin-PIN muss mindestens 6 Zeichen lang sein.");

            var basis = Basis(baseUrl);
            var token = await AnmeldenAsync(basis, apiKey, apiSecret, abbruch).ConfigureAwait(false);
            var tssId = Guid.NewGuid().ToString();
            var tssUrl = $"{basis}/tss/{tssId}";

            fortschritt?.Invoke("TSS wird angelegt …");
            string puk;
            using (var tss = await SendeAsync(HttpMethod.Put, tssUrl, token, new { }, abbruch).ConfigureAwait(false))
            {
                puk = tss.RootElement.GetProperty("admin_puk").GetString() ?? string.Empty;
            }
            var ergebnis = new TssEinrichtungErgebnis { TssId = tssId, AdminPuk = puk };

            fortschritt?.Invoke("TSS wird auf UNINITIALIZED gesetzt …");
            using (await SendeAsync(HttpMethod.Patch, tssUrl, token, new { state = "UNINITIALIZED" }, abbruch).ConfigureAwait(false)) { }

            fortschritt?.Invoke("Admin-PIN wird gesetzt …");
            using (await SendeAsync(HttpMethod.Patch, $"{tssUrl}/admin", token,
                new { admin_puk = puk, new_admin_pin = adminPin }, abbruch).ConfigureAwait(false)) { }

            fortschritt?.Invoke("Admin-Anmeldung …");
            using (await SendeAsync(HttpMethod.Post, $"{tssUrl}/admin/auth", token,
                new { admin_pin = adminPin }, abbruch).ConfigureAwait(false)) { }

            fortschritt?.Invoke("TSS wird initialisiert …");
            using (await SendeAsync(HttpMethod.Patch, tssUrl, token, new { state = "INITIALIZED" }, abbruch).ConfigureAwait(false)) { }

            fortschritt?.Invoke("Standard-Client wird angelegt …");
            var clientId = Guid.NewGuid().ToString();
            using (await SendeAsync(HttpMethod.Put, $"{tssUrl}/client/{clientId}", token,
                new { serial_number = clientSeriennummer }, abbruch).ConfigureAwait(false)) { }
            ergebnis.ClientId = clientId;

            try
            {
                using (await SendeAsync(HttpMethod.Post, $"{tssUrl}/admin/logout", token, new { }, abbruch).ConfigureAwait(false)) { }
            }
            catch (HttpRequestException)
            {
                // Logout ist optional.
            }
            return ergebnis;
        }

        /// <summary>Setzt mit der PUK eine neue Admin-PIN (hebt auch eine PIN-Sperre auf).</summary>
        public static async Task PinZuruecksetzenAsync(
            string apiKey, string apiSecret, string tssId, string adminPuk, string neueAdminPin,
            string? baseUrl = null, CancellationToken abbruch = default)
        {
            if (neueAdminPin.Length < 6)
                throw new ArgumentException("Die Admin-PIN muss mindestens 6 Zeichen lang sein.");
            var basis = Basis(baseUrl);
            var token = await AnmeldenAsync(basis, apiKey, apiSecret, abbruch).ConfigureAwait(false);
            using (await SendeAsync(HttpMethod.Patch, $"{basis}/tss/{tssId.Trim()}/admin", token,
                new { admin_puk = adminPuk.Trim(), new_admin_pin = neueAdminPin }, abbruch).ConfigureAwait(false)) { }
        }

        private static async Task<string> AnmeldenAsync(string basis, string apiKey, string apiSecret, CancellationToken abbruch)
        {
            using var auth = await SendeAsync(HttpMethod.Post, $"{basis}/auth", null,
                new { api_key = apiKey.Trim(), api_secret = apiSecret.Trim() }, abbruch).ConfigureAwait(false);
            return auth.RootElement.GetProperty("access_token").GetString()
                ?? throw new InvalidOperationException("fiskaly lieferte kein Token.");
        }

        private static async Task<JsonDocument> SendeAsync(
            HttpMethod methode, string url, string? token, object inhalt, CancellationToken abbruch)
        {
            using var anfrage = new HttpRequestMessage(methode, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(inhalt), Encoding.UTF8, "application/json")
            };
            if (token != null)
                anfrage.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            using var antwort = await Http.SendAsync(anfrage, abbruch).ConfigureAwait(false);
            var text = await antwort.Content.ReadAsStringAsync(abbruch).ConfigureAwait(false);
            if (!antwort.IsSuccessStatusCode)
                throw new HttpRequestException($"fiskaly {(int)antwort.StatusCode}: {text}");
            return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        }
    }
}
