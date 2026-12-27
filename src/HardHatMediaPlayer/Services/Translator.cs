using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace HardHatMediaPlayer.Services;

/// <summary>
/// Translates a word or a line with MyMemory, a free service that needs no account (about 5,000 characters a day).
/// Only called when the user clicks a word; only that text and the two languages are sent.
/// </summary>
public sealed class Translator
{
    private readonly HttpClient _http;
    private readonly Dictionary<(string, string, string), IReadOnlyList<string>> _known = new();

    public Translator(HttpMessageHandler? handler = null) =>
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Best first, at most <paramref name="count"/>; empty when there is no translation. Throws <see cref="TranslationException"/> with a message for the user.</summary>
    public async Task<IReadOnlyList<string>> TranslateAsync(string text, string from, string to, int count = 3)
    {
        text = text.Replace('\n', ' ').Trim();
        if (_known.TryGetValue((text, from, to), out var known)) return known;
        string body;
        try { body = await _http.GetStringAsync($"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={from}|{to}"); }
        catch (HttpRequestException e) when ((int?)e.StatusCode == 429) { throw new TranslationException("Today's free translations are used up. They start again tomorrow."); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new TranslationException("Couldn't reach the translation service."); }

        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.TryGetProperty("quotaFinished", out var done) && done.ValueKind == JsonValueKind.True) throw new TranslationException("Today's free translations are used up. They start again tomorrow.");
            // The status is a number, or text when something went wrong.
            if (root.GetProperty("responseStatus").ToString() != "200") throw new TranslationException("The translation service couldn't translate this.");
            var found = new List<string> { root.GetProperty("responseData").GetProperty("translatedText").GetString() ?? "" };
            // Its memory holds whole sentences too; for a word only matches of that word are translations of it.
            if (root.TryGetProperty("matches", out var matches) && matches.ValueKind == JsonValueKind.Array)
                found.AddRange(matches.EnumerateArray().Where(m => m.GetProperty("match").GetDouble() >= 0.97).Select(m => m.GetProperty("translation").GetString() ?? "")
                    // Contributed entries sometimes just repeat the word ("a stasera").
                    .Where(t => !t.Contains(text, StringComparison.CurrentCultureIgnoreCase)));
            var result = found.Select(t => Tidy(t, text)).Where(t => t.Length > 0 && !t.Contains('\uFFFD')).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(count).ToList();
            return _known[(text, from, to)] = result;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new TranslationException("The translation service sent an unexpected answer."); }
    }

    /// <summary>For single words: no full stop, and no capital the original doesn't have.</summary>
    private static string Tidy(string translation, string original)
    {
        translation = translation.Trim();
        if (original.Contains(' ') || translation.Length == 0) return translation;
        translation = translation.TrimEnd('.', ',', ';', ' ');
        return translation.Length > 1 && char.IsLower(original[0]) && !char.IsUpper(translation[1]) ? char.ToLower(translation[0]) + translation[1..] : translation;
    }
}

public sealed class TranslationException : Exception
{
    public TranslationException(string message) : base(message) { }
}
