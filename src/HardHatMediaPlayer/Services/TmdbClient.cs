using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;

namespace HardHatMediaPlayer.Services;

/// <summary>What TMDB knows about a film or show. <see cref="PosterPath"/> is null when it has no poster.</summary>
public sealed record TmdbTitle(string Title, string Overview, double Rating, string? PosterPath);

/// <summary>
/// Posters and descriptions from The Movie Database, with the user's own free key. Only the title and year read
/// from the file name are sent. Without a key nothing is ever requested.
/// </summary>
public sealed class TmdbClient
{
    private readonly HttpClient _http;

    public TmdbClient(HttpMessageHandler? handler = null) =>
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(12) };

    /// <summary>The best match, or null when there is none. Throws <see cref="HttpRequestException"/> when TMDB can't be reached or refuses the key.</summary>
    public async Task<TmdbTitle?> FindAsync(string key, string title, int? year, bool show)
    {
        var url = $"https://api.themoviedb.org/3/search/{(show ? "tv" : "movie")}?query={Uri.EscapeDataString(title)}&language={CultureInfo.CurrentUICulture.Name}";
        if (year != null) url += show ? $"&first_air_date_year={year}" : $"&year={year}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // TMDB hands out a short v3 key and a long v4 token; either works.
        if (key.Length > 40) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        else request.RequestUri = new Uri(url + "&api_key=" + Uri.EscapeDataString(key));

        using var response = await _http.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        var results = json.RootElement.GetProperty("results").EnumerateArray().ToList();
        if (results.Count == 0) return null;
        var name = show ? "name" : "title";
        // TMDB sorts by popularity; an exact title beats a more popular near match.
        var best = results.FindIndex(r => string.Equals(Text(r, name), title, StringComparison.CurrentCultureIgnoreCase) || string.Equals(Text(r, "original_" + name), title, StringComparison.CurrentCultureIgnoreCase));
        var hit = results[Math.Max(0, best)];
        var poster = Text(hit, "poster_path");
        return new TmdbTitle(Text(hit, name), Text(hit, "overview"), hit.TryGetProperty("vote_average", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0, poster.Length > 0 ? poster : null);
    }

    public Task<byte[]> PosterAsync(string posterPath) => _http.GetByteArrayAsync("https://image.tmdb.org/t/p/w342" + posterPath);

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
