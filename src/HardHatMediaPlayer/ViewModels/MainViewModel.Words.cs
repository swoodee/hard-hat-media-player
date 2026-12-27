using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HardHatMediaPlayer.Services;

namespace HardHatMediaPlayer.ViewModels;

/// <summary>Words saved while watching: the page, playing their line again, and the export for Anki.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The language clicked words are translated into: the setting, else the second subtitle's, else Windows'.</summary>
    public string TranslateTo(string from)
    {
        var chosen = Languages.Normalize(Store.Data.TranslateTo) ?? Player.SecondSubtitleLanguage ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return chosen == from || chosen == "iv" ? (from == "en" ? "es" : "en") : chosen;
    }

    public void SaveWord(SavedWord word)
    {
        Words.Add(word);
        Player.ShowOsd($"Saved \u201c{word.Word}\u201d", "See the Words page in the library", "Words");
        RefreshIf("words");
    }

    public PanelPage WordsPage()
    {
        var rows = new List<PanelRow>();
        if (Words.Words.Count > 0) rows.Add(ActionRow("Export for Anki…", "Plus", ExportWords));
        rows.AddRange(Words.Words.Select(w => new ItemRow
        {
            Label = w.Word,
            Detail = w.Translation,
            Icon = Ico("Words"),
            Invoke = () => PlayWord(w),
            Menu = () => new List<MenuAction>
            {
                new($"Hear it in \u201c{w.MediaTitle}\u201d", () => PlayWord(w)),
                new("Correct the translation…", () => EditWord(w)),
                MenuAction.Separator,
                new("Remove", () => { Words.Remove(w); Panel.Refresh(); }),
            },
        }));
        return new PanelPage
        {
            Id = "root:words", Title = "Words", RailKey = "words", Rows = rows,
            EmptyText = "Press W while a video with a subtitle file plays, then click a word to translate and save it.",
        };
    }

    /// <summary>Plays the line the word came from.</summary>
    private void PlayWord(SavedWord w)
    {
        if (!File.Exists(w.MediaPath)) { Player.ShowMessage($"\u201c{w.MediaTitle}\u201d isn't available right now."); return; }
        if (string.Equals(Player.CurrentPath, w.MediaPath, StringComparison.OrdinalIgnoreCase) && Player.Player.Length > 0 && !Player.IsEnded)
        {
            Player.Seek(w.TimeMs / (double)Player.Player.Length);
            if (!Player.IsPlaying) Player.TogglePlay();
        }
        else Player.PlayList(new[] { w.MediaPath }, 0, "Words", WordsPage, Math.Max(1, w.TimeMs));
    }

    private void EditWord(SavedWord w)
    {
        var text = _ui.Prompt(w.Word, "Translation", w.Translation, "Save")?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        w.Translation = text;
        Words.Save();
        Panel.Refresh();
    }

    private void ExportWords()
    {
        if (_ui.PickSaveFile("Text for Anki|*.txt", "Hard Hat words.txt") is not { } file) return;
        try
        {
            File.WriteAllText(file, Words.ToAnki());
            Player.ShowOsd($"Exported {Words.Words.Count} {(Words.Words.Count == 1 ? "word" : "words")}", "In Anki: File \u2192 Import", "Words");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Player.ShowMessage("Couldn't save the file there."); }
    }
}
