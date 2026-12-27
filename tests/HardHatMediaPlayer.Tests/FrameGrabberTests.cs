using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HardHatMediaPlayer.Services;
using LibVLCSharp.Shared;
using Xunit;

namespace HardHatMediaPlayer.Tests;

/// <summary>The real libVLC on a small video made here: first half red, second half blue.</summary>
public class FrameGrabberTests
{
    [Fact]
    public async Task Grabs_the_frame_at_a_point_and_keeps_the_shape()
    {
        var video = Path.Combine(Setup.Folder, "colours.avi");
        WriteVideo(video, 320, 136, seconds: 8);
        Core.Initialize();
        using var vlc = new LibVLC("--quiet");
        using var frames = new FrameGrabber(vlc);

        var early = await frames.GetAsync(video, 0.2).WaitAsync(TimeSpan.FromSeconds(20));
        var late = await frames.GetAsync(video, 0.8).WaitAsync(TimeSpan.FromSeconds(20));
        var back = await frames.GetAsync(video, 0.3).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.NotNull(early);
        Assert.InRange(early!.PixelWidth / (double)early.PixelHeight, 2.2, 2.5);
        Assert.Equal("red blue red", $"{Colour(early)} {Colour(late!)} {Colour(back!)}");

        var file = Path.Combine(Setup.Folder, "not a video.mkv");
        File.WriteAllText(file, "nothing");
        Assert.Null(await frames.GetAsync(file, 0.5).WaitAsync(TimeSpan.FromSeconds(20)));
    }

    private static string Colour(BitmapSource image)
    {
        var pixel = new byte[4];
        image.CopyPixels(new System.Windows.Int32Rect(image.PixelWidth / 2, image.PixelHeight / 2, 1, 1), pixel, 4, 0);
        return pixel[2] > pixel[0] + 60 ? "red" : pixel[0] > pixel[2] + 60 ? "blue" : $"b{pixel[0]} g{pixel[1]} r{pixel[2]}";
    }

    /// <summary>A Motion JPEG .avi, 10 frames a second: the simplest video format to write by hand.</summary>
    private static void WriteVideo(string path, int width, int height, int seconds)
    {
        byte[] Jpeg(Color c)
        {
            var pixels = Enumerable.Repeat(new[] { c.B, c.G, c.R, (byte)255 }, width * height).SelectMany(p => p).ToArray();
            var encoder = new JpegBitmapEncoder { Frames = { BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)) } };
            using var s = new MemoryStream();
            encoder.Save(s);
            return s.Length % 2 == 0 ? s.ToArray() : s.ToArray().Append((byte)0).ToArray();
        }
        var count = seconds * 10;
        var frames = new[] { Jpeg(Color.FromRgb(200, 20, 20)), Jpeg(Color.FromRgb(20, 20, 200)) };

        static byte[] Chunk(string id, byte[] data) => Encoding.ASCII.GetBytes(id).Concat(BitConverter.GetBytes(data.Length)).Concat(data).ToArray();
        static byte[] List(string id, string type, params byte[][] parts) => Chunk(id, Encoding.ASCII.GetBytes(type).Concat(parts.SelectMany(p => p)).ToArray());
        static byte[] Ints(params int[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

        var header = Ints(100_000, 0, 0, 0x10, count, 0, 1, 0, width, height, 0, 0, 0, 0);
        var stream = Encoding.ASCII.GetBytes("vidsMJPG").Concat(Ints(0, 0, 0, 1, 10, 0, count, 0, -1, 0, 0, 0)).ToArray();
        var format = Ints(40, width, height, 1 | 24 << 16, 0x47504A4D, width * height * 3, 0, 0, 0, 0);
        using var movie = new MemoryStream();
        using var index = new MemoryStream();
        for (var i = 0; i < count; i++)
        {
            var frame = Chunk("00dc", frames[i < count / 2 ? 0 : 1]);
            index.Write(Encoding.ASCII.GetBytes("00dc"));
            index.Write(Ints(0x10, (int)movie.Length + 4, frame.Length - 8));
            movie.Write(frame);
        }
        File.WriteAllBytes(path, List("RIFF", "AVI ",
            List("LIST", "hdrl", Chunk("avih", header), List("LIST", "strl", Chunk("strh", stream), Chunk("strf", format))),
            List("LIST", "movi", movie.ToArray()), Chunk("idx1", index.ToArray())));
    }
}
