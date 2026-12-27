using HardHatMediaPlayer.Services;
using Xunit;

namespace HardHatMediaPlayer.Tests;

public class TitleParserTests
{
    [Theory]
    [InlineData("Rango.2011.2160p.4K.BluRay.x265.10bit.AAC5.1-[YTS.MX]", "Rango (2011)")]
    [InlineData("Rango (2011) [2160p] [4K] [BluRay] [5.1] [YTS.MX]", "Rango (2011)")]
    [InlineData("1917.2019.1080p.WEB-DL.x264", "1917 (2019)")]
    [InlineData("2012.2009.720p.BRRip", "2012 (2009)")]
    [InlineData("Blade.Runner.2049.2017.1080p.BluRay.x264", "Blade Runner 2049 (2017)")]
    [InlineData("Spider-Man.No.Way.Home.2021.EXTENDED.1080p", "Spider-Man No Way Home (2021)")]
    [InlineData("The_Wand_S01E05", "The Wand S01E05")]
    [InlineData("The.Wand.S01E05.Pilot.1080p.WEB.H264-GRP", "The Wand S01E05 · Pilot")]
    [InlineData("The Wand - 1x05 - The Long Night", "The Wand S01E05 · The Long Night")]
    [InlineData("Doctor.Who.2005.S01E01.720p", "Doctor Who S01E01")]
    public void Release_names_become_titles(string file, string shown) => Assert.Equal(shown, TitleParser.Parse(file).Display);

    [Theory]
    [InlineData("Blade Runner 2049")]
    [InlineData("Wonder Woman 1984")]
    [InlineData("Holiday 2019")]
    [InlineData("Birthday party, 5 May")]
    [InlineData("2023-05-01 12.30.00")]
    [InlineData("Dr. No")]
    [InlineData("video")]
    [InlineData("1080p")]
    [InlineData("Ce păcat, măi!")]
    public void Ordinary_names_are_left_alone(string file) => Assert.Equal(file, TitleParser.Parse(file).Display);

    [Fact]
    public void An_episode_keeps_its_show_and_number()
    {
        var p = TitleParser.Parse("Doctor.Who.2005.S02E013.720p");
        Assert.Equal(("Doctor Who", 2005, 2, 13), (p.Title, p.Year, p.Season, p.Episode));
    }
}
