using System.IO;
using System.Linq;
using System.Text;
using HardHatMediaPlayer.Services;
using Xunit;

namespace HardHatMediaPlayer.Tests;

public class SubtitleFileTests
{
    private static string Write(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Setup.Folder, Path.GetRandomFileName())).FullName, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private const string Srt = "1\r\n00:00:01,000 --> 00:00:03,200\r\n<i>Ciao</i>, come stai?\r\n\r\n2\r\n00:01:04,500 --> 00:01:06,200\r\n- Bene.\r\n- E tu?\r\n";

    [Fact]
    public void Reads_srt()
    {
        var cues = SubtitleFile.Load(Write("a.srt", Srt));
        Assert.Equal(new[] { new SubtitleCue(1000, 3200, "Ciao, come stai?"), new SubtitleCue(64500, 66200, "- Bene.\n- E tu?") }, cues);
    }

    [Fact]
    public void Reads_vtt_without_hours_and_with_cue_settings()
    {
        var cues = SubtitleFile.Load(Write("a.vtt", "WEBVTT\n\n00:01.000 --> 00:03.200 align:center\nSalut &amp; bun venit\n"));
        Assert.Equal(new SubtitleCue(1000, 3200, "Salut & bun venit"), Assert.Single(cues));
    }

    [Fact]
    public void Reads_ass_with_commas_tags_and_line_breaks()
    {
        var cues = SubtitleFile.Load(Write("a.ass", "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
            @"Dialogue: 0,0:00:01.00,0:00:03.20,Default,,0,0,0,,{\i1}Hallo,{\i0} wie geht's?\NZweite Zeile" + "\n"));
        Assert.Equal(new SubtitleCue(1000, 3200, "Hallo, wie geht's?\nZweite Zeile"), Assert.Single(cues));
    }

    [Fact]
    public void Reads_utf16() => Assert.Equal(2, SubtitleFile.Load(Write("a.srt", Srt, Encoding.Unicode)).Count);

    [Fact]
    public void A_missing_or_broken_file_has_no_lines()
    {
        Assert.Empty(SubtitleFile.Load(Path.Combine(Setup.Folder, "nothing.srt")));
        Assert.Empty(SubtitleFile.Load(Write("a.srt", "not a subtitle")));
    }

    [Fact]
    public void Finds_the_line_on_screen()
    {
        var cues = new[] { new SubtitleCue(1000, 2000, "a"), new SubtitleCue(3000, 4000, "b") };
        Assert.Equal(new[] { -1, 0, -1, 1, -1 }, new long[] { 500, 1000, 2500, 3999, 4000 }.Select(t => SubtitleFile.IndexAt(cues, t)));
        Assert.Equal(0, SubtitleFile.IndexBefore(cues, 2500));
    }

    [Theory]
    [InlineData("video.it.srt", "it")]
    [InlineData("The.Wand.S01E05.Romanian.srt", "ro")]
    [InlineData("video.eng.srt", "en")]
    [InlineData("video.srt", null)]
    public void Recognises_the_language_in_the_name(string file, string? code) => Assert.Equal(code, SubtitleFile.LanguageOf(file));
}
