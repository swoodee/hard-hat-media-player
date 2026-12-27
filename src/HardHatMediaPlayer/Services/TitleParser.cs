using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace HardHatMediaPlayer.Services;

/// <summary>What a file name says about a video: "The.Wand.S01E05.Pilot.1080p.WEB" → The Wand, season 1, episode 5, "Pilot".</summary>
public sealed record ParsedTitle(string Title, int? Year = null, int? Season = null, int? Episode = null, string? EpisodeTitle = null)
{
    public bool IsEpisode => Episode != null;

    public string Display => IsEpisode
        ? $"{Title} S{Season ?? 1:00}E{Episode:00}" + (EpisodeTitle is null ? "" : $" · {EpisodeTitle}")
        : Year is null ? Title : $"{Title} ({Year})";
}

/// <summary>
/// Turns release names into titles. Names without release marks ("Holiday 2019", "Blade Runner 2049") are left
/// as they are: a wrong guess is worse than a plain file name.
/// </summary>
public static class TitleParser
{
    // Words that only appear in release names; the title always comes before the first of them.
    private static readonly Regex Junk = new(
        @"\b(2160p|1440p|1080[pi]|720p|576p|480p|4k|uhd|hdr(10)?(\+|plus)?|dolby ?vision|blu-?ray|bd-?rip|br-?rip|web-?dl|web-?rip|web|hdtv|dvd-?rip|dvdscr|hd-?rip|cam-?rip|" +
        @"remux|[xh] ?26[45]|hevc|avc|xvid|divx|av1|10-?bit|8-?bit|aac[\d ]*|ac-?3|e-?ac-?3|ddp?[\d ]*|dts(-?hd)?|truehd|atmos|flac|multi|repack|proper|extended|unrated|remastered|imax|yify|yts|rarbg)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Episode = new(@"\bS(?<s>\d{1,2}) ?E(?<e>\d{1,3})\b|\b(?<s>\d{1,2})x(?<e>\d{2,3})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex YearInBrackets = new(@"[\(\[](?<y>(19|20)\d{2})[\)\]]", RegexOptions.Compiled);
    private static readonly Regex Year = new(@"\b(?<y>(19|20)\d{2})\b", RegexOptions.Compiled);

    public static ParsedTitle Parse(string name)
    {
        // Dots and underscores stand for spaces only when the name has no real ones.
        var text = name.Replace('_', ' ');
        if (!name.Contains(' ')) text = text.Replace('.', ' ');
        text = Regex.Replace(text, @"\s+", " ").Trim();

        if (Episode.Match(text) is { Success: true, Index: > 0 } ep)
        {
            var show = Tidy(text[..ep.Index]);
            if (show.Length > 0)
            {
                int? year = null;
                if (Regex.Match(show, @"^(?<t>.+?)[ (\[]+(?<y>(19|20)\d{2})[\)\]]?$") is { Success: true } y) (show, year) = (Tidy(y.Groups["t"].Value), int.Parse(y.Groups["y"].Value));
                var rest = Tidy(Cut(text[(ep.Index + ep.Length)..]));
                return new ParsedTitle(show, year, int.Parse(ep.Groups["s"].Value), int.Parse(ep.Groups["e"].Value), rest.Length > 1 ? rest : null);
            }
        }

        if (YearInBrackets.Match(text) is { Success: true, Index: > 0 } b && Tidy(text[..b.Index]) is { Length: > 0 } titled)
            return new ParsedTitle(titled, int.Parse(b.Groups["y"].Value));

        if (Junk.Match(text) is { Success: true, Index: > 0 } junk)
        {
            var before = text[..junk.Index];
            // The last year before the release marks: "1917 2019 1080p" is 1917, made in 2019.
            var year = Year.Matches(before).LastOrDefault(m => m.Index > 0 && int.Parse(m.Value) <= DateTime.Today.Year + 1);
            var title = Tidy(year is null ? before : before[..year.Index]);
            if (title.Length > 0) return new ParsedTitle(title, year is null ? null : int.Parse(year.Value));
        }
        return new ParsedTitle(text.Length > 0 ? text : name);
    }

    private static string Cut(string text) => Junk.Match(text) is { Success: true } m ? text[..m.Index] : text;

    private static string Tidy(string text) =>
        Regex.Replace(text, @"\[[^\]]*\]?", " ").Trim(' ', '-', '.', '(', '[', ')', ']', ',', '–').Trim() is var t ? Regex.Replace(t, @"\s+", " ") : "";
}
