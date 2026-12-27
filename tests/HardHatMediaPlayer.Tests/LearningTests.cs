using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HardHatMediaPlayer.Services;
using Xunit;

namespace HardHatMediaPlayer.Tests;

/// <summary>Answers requests from memory, so tests never use the network.</summary>
internal sealed class FakeWeb : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, (HttpStatusCode, string)> _answer;
    public int Requests;
    public HttpRequestMessage? Last;

    public FakeWeb(string body, HttpStatusCode code = HttpStatusCode.OK) : this(_ => (code, body)) { }
    public FakeWeb(Func<HttpRequestMessage, (HttpStatusCode, string)> answer) => _answer = answer;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests++;
        Last = request;
        var (code, body) = _answer(request);
        return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }
}

public class TranslatorTests
{
    private const string Tonight = """
        { "responseData": { "translatedText": "Tonight." }, "quotaFinished": false, "responseStatus": 200, "matches": [
          { "translation": "tonight", "match": 0.99 }, { "translation": "A stasera", "match": 0.98 }, { "translation": "this evening", "match": 0.98 },
          { "translation": "Where are you going tonight?", "match": 0.6 }, { "translation": "bro\uFFFDken", "match": 1 } ] }
        """;

    [Fact]
    public async Task Offers_tidy_different_translations_of_the_word_only()
    {
        var web = new FakeWeb(Tonight);
        var translator = new Translator(web);
        Assert.Equal(new[] { "tonight", "this evening" }, await translator.TranslateAsync("stasera", "it", "en"));
        await translator.TranslateAsync("stasera", "it", "en");
        Assert.Equal(1, web.Requests); // asked once
    }

    [Theory]
    [InlineData("""{ "responseData": { "translatedText": "x" }, "quotaFinished": true, "responseStatus": 200 }""", HttpStatusCode.OK, "used up")]
    [InlineData("""{ "responseData": { "translatedText": null }, "responseStatus": "403" }""", HttpStatusCode.OK, "couldn't translate")]
    [InlineData("<html>", HttpStatusCode.OK, "unexpected")]
    [InlineData("", HttpStatusCode.TooManyRequests, "used up")]
    [InlineData("", HttpStatusCode.BadGateway, "Couldn't reach")]
    public async Task Problems_become_a_message(string body, HttpStatusCode code, string message)
    {
        var e = await Assert.ThrowsAsync<TranslationException>(() => new Translator(new FakeWeb(body, code)).TranslateAsync("a", "it", "en"));
        Assert.Contains(message, e.Message);
    }
}

public class WordListTests
{
    private static SavedWord Word(string word, string sentence) => new()
    {
        Word = word, Translation = "tonight", Sentence = sentence, SentenceTranslation = "Where are you going tonight?",
        Language = "it", TranslatedTo = "en", MediaTitle = "La Dolce Vita (1960)",
    };

    [Theory]
    [InlineData("Dove vai stasera?", "Dove|vai|stasera")]
    [InlineData("- L'acqua, dell’amico… 3 volte!", "L'acqua|dell’amico|volte")]
    [InlineData("Ne-am întâlnit și", "Ne-am|întâlnit|și")]
    [InlineData("♪ ♪", "")]
    public void Splits_a_line_into_words_without_losing_text(string line, string words)
    {
        var parts = SubtitleWords.Split(line).ToList();
        Assert.Equal(line, string.Concat(parts.Select(p => p.Text)));
        Assert.Equal(words, string.Join("|", parts.Where(p => p.IsWord).Select(p => p.Text)));
    }

    [Fact]
    public void Exports_cards_for_anki()
    {
        var folder = Path.Combine(Setup.Folder, "words1");
        var list = new WordList(folder);
        list.Add(Word("stasera", "Dove vai <i>stasera</i>?\tStaserata"));
        var lines = list.ToAnki().TrimEnd('\n').Split('\n');
        Assert.All(lines[..^1], l => Assert.StartsWith("#", l));
        var fields = lines[^1].Split('\t');
        Assert.Equal(3, fields.Length);
        Assert.Equal("stasera<br><br><small>Dove vai &lt;i&gt;<b>stasera</b>&lt;/i&gt;? Staserata</small>", fields[0]);
        Assert.Equal("tonight<br><br><small>Where are you going tonight?</small>", fields[1]);
        Assert.Equal("hard-hat it La_Dolce_Vita_1960", fields[2]);
    }

    [Fact]
    public void Keeps_words_after_a_restart_and_replaces_repeats()
    {
        var folder = Path.Combine(Setup.Folder, "words2");
        var list = new WordList(folder);
        list.Add(Word("stasera", "a"));
        list.Add(Word("vai", "b"));
        list.Add(Word("Stasera", "c"));
        Assert.Equal(new[] { "Stasera", "vai" }, new WordList(folder).Words.Select(w => w.Word));
    }
}

public class PosterTests
{
    [Fact]
    public async Task Tmdb_prefers_the_exact_title_and_sends_the_key_the_right_way()
    {
        var web = new FakeWeb("""
            { "results": [ { "title": "Rango: Making Of", "overview": "", "vote_average": 5, "poster_path": null },
                           { "title": "Rango", "overview": "A chameleon.", "vote_average": 6.9, "poster_path": "/r.jpg" } ] }
            """);
        var tmdb = new TmdbClient(web);
        Assert.Equal(new TmdbTitle("Rango", "A chameleon.", 6.9, "/r.jpg"), await tmdb.FindAsync("shortkey", "Rango", 2011, show: false));
        Assert.Contains("year=2011", web.Last!.RequestUri!.Query);
        Assert.Contains("api_key=shortkey", web.Last.RequestUri.Query);

        await tmdb.FindAsync(new string('t', 60), "Rango", 2011, show: false);
        Assert.DoesNotContain("api_key", web.Last!.RequestUri!.Query);
        Assert.Equal("Bearer", web.Last.Headers.Authorization?.Scheme);
        await Assert.ThrowsAsync<HttpRequestException>(() => new TmdbClient(new FakeWeb("", HttpStatusCode.Unauthorized)).FindAsync("k", "Rango", null, false));
    }

    [Fact]
    public void Finds_images_beside_the_video()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Setup.Folder, "art")).FullName;
        string File_(string name) { var p = Path.Combine(dir, name); File.WriteAllText(p, ""); return p; }
        var film = File_("Film.mkv");
        Assert.Null(PosterService.LocalArt(film, false, film));
        var poster = File_("poster.jpg");
        Assert.Equal(poster, PosterService.LocalArt(film, false, film));
        Assert.Equal(poster, PosterService.LocalArt(dir, true, film));

        // With several videos the folder's poster says nothing about each of them; their own images do.
        var other = File_("Other.mkv");
        Assert.Null(PosterService.LocalArt(film, false, film));
        var own = File_("Other-poster.png");
        Assert.Equal(own, PosterService.LocalArt(other, false, other));
    }
}
