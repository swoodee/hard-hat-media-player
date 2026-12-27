using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HardHatMediaPlayer.Services;

/// <summary>A word saved while watching, with the line it was in and where to hear it again.</summary>
public sealed class SavedWord
{
    public string Word { get; set; } = "";
    public string Translation { get; set; } = "";
    public string Sentence { get; set; } = "";
    public string? SentenceTranslation { get; set; }

    /// <summary>Two-letter codes: the word's language and the translation's.</summary>
    public string Language { get; set; } = "";
    public string TranslatedTo { get; set; } = "";
    public string MediaPath { get; set; } = "";
    public string MediaTitle { get; set; } = "";
    public long TimeMs { get; set; }
    public DateTime Added { get; set; }
}

/// <summary>The saved words, in words.json next to the library, newest first.</summary>
public sealed class WordList
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _file;

    public List<SavedWord> Words { get; private set; } = new();

    public WordList(string? folder = null)
    {
        _file = Path.Combine(folder ?? LibraryStore.AppDir, "words.json");
        try { if (File.Exists(_file)) Words = JsonSerializer.Deserialize<List<SavedWord>>(File.ReadAllText(_file)) ?? new(); }
        catch (Exception)
        {
            // Never overwrite a list that couldn't be read.
            try { File.Copy(_file, _file + ".bad", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public SavedWord? Find(string word, string language) =>
        Words.FirstOrDefault(w => w.Language == language && string.Equals(w.Word, word, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>A word saved again replaces its older entry.</summary>
    public void Add(SavedWord word)
    {
        if (Find(word.Word, word.Language) is { } old) Words.Remove(old);
        Words.Insert(0, word);
        Save();
    }

    public void Remove(SavedWord word)
    {
        Words.Remove(word);
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Words, Options));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A text file Anki imports as is (File → Import): the word and its line on the front, the translations on the
    /// back. The third column tags cards with the film or show.
    /// </summary>
    public string ToAnki()
    {
        var text = new StringBuilder("#separator:tab\n#html:true\n#notetype:Basic\n#deck:Hard Hat Media Player\n#tags column:3\n");
        foreach (var w in Enumerable.Reverse(Words))
        {
            var line = Html(w.Sentence);
            if (w.Word.Length > 0) line = Regex.Replace(line, $@"(?<!\p{{L}}){Regex.Escape(Html(w.Word))}(?!\p{{L}})", "<b>$0</b>", RegexOptions.IgnoreCase);
            text.Append(Html(w.Word)).Append("<br><br><small>").Append(line).Append("</small>\t")
                .Append(Html(w.Translation));
            if (!string.IsNullOrEmpty(w.SentenceTranslation)) text.Append("<br><br><small>").Append(Html(w.SentenceTranslation)).Append("</small>");
            text.Append('\t').Append(string.Join(' ', new[] { "hard-hat", w.Language, Regex.Replace(w.MediaTitle, @"[^\p{L}\p{N}]+", "_").Trim('_') }.Where(t => t.Length > 0))).Append('\n');
        }
        return text.ToString();
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text).Replace("\t", " ").Replace("\r", "").Replace("\n", "<br>");
}
