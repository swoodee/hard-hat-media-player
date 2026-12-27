using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace HardHatMediaPlayer.Services;

/// <summary>Splits a subtitle line into words that can be clicked and the text between them.</summary>
public static class SubtitleWords
{
    // Letters with accents, kept together across a hyphen or an apostrophe: "dell'acqua", "ne-am", "don’t".
    private static readonly Regex Word = new(@"[\p{L}\p{M}]+(?:['’\-][\p{L}\p{M}]+)*", RegexOptions.Compiled);

    public static IEnumerable<(string Text, bool IsWord)> Split(string line)
    {
        var at = 0;
        foreach (Match m in Word.Matches(line))
        {
            if (m.Index > at) yield return (line[at..m.Index], false);
            yield return (m.Value, true);
            at = m.Index + m.Length;
        }
        if (at < line.Length) yield return (line[at..], false);
    }
}
