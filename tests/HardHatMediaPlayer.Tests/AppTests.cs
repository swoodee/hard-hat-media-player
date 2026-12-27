using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HardHatMediaPlayer.Services;
using Xunit;

namespace HardHatMediaPlayer.Tests;

public class UpdateTests
{
    [Theory]
    [InlineData("0.4.0", "0.3.0.0", true)]
    [InlineData("0.10.0", "0.9.9.0", true)]
    [InlineData("0.3.0", "0.3.0.0", false)]
    [InlineData("0.3", "0.3.0.0", false)]
    [InlineData("0.2.9", "0.3.0.0", false)]
    [InlineData("nightly", "0.3.0.0", false)]
    [InlineData(null, "0.3.0.0", false)]
    public void Only_a_higher_number_is_an_update(string? latest, string current, bool newer) =>
        Assert.Equal(newer, UpdateService.IsNewer(latest, Version.Parse(current)));
}

public class LibraryStoreTests
{
    [Fact]
    public void Settings_survive_a_restart()
    {
        var store = new LibraryStore();
        store.Load();
        store.Data.CleanTitles = false;
        store.Data.ResumePlayback = false;
        store.EnsurePreset(@"C:\Shows\The Wand").Crop = "16:9";
        store.Save();

        var again = new LibraryStore();
        again.Load();
        Assert.False(again.Data.CleanTitles);
        Assert.False(again.Data.ResumePlayback);
        Assert.Equal("16:9", again.PresetFor(@"c:\shows\THE WAND\")?.Crop);
    }

    [Fact]
    public void A_library_from_an_older_version_gets_the_new_settings_defaults()
    {
        Directory.CreateDirectory(LibraryStore.AppDir);
        File.WriteAllText(Path.Combine(LibraryStore.AppDir, "library.json"), """{ "Initialized": true, "Volume": 40 }""");
        var store = new LibraryStore();
        store.Load();
        Assert.Equal(40, store.Data.Volume);
        Assert.True(store.Data.SeekPreviews && store.Data.CleanTitles && store.Data.ResumePlayback && store.Data.CheckForUpdates);
    }
}

public class SingleInstanceTests
{
    [Fact]
    public async Task Later_launches_hand_over_their_files()
    {
        var library = Path.Combine(Setup.Folder, "one");
        using var first = SingleInstance.Start(Array.Empty<string>(), library);
        Assert.NotNull(first);

        // Before the window is ready: kept for it.
        Assert.Null(await Task.Run(() => SingleInstance.Start(new[] { "early.mkv" }, library)));
        SpinWait.SpinUntil(() => false, 200);
        Assert.Equal(new[] { "early.mkv" }, first!.TakeEarly());

        var received = new TaskCompletionSource<string[]>();
        first.OnReceived(files => received.TrySetResult(files));
        Assert.Null(await Task.Run(() => SingleInstance.Start(new[] { "a b.mkv", "ș.mkv" }, library)));
        Assert.Equal(new[] { "a b.mkv", "ș.mkv" }, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Another_library_runs_beside_it_and_a_closed_player_makes_room()
    {
        var library = Path.Combine(Setup.Folder, "two");
        var first = SingleInstance.Start(Array.Empty<string>(), library);
        using var other = SingleInstance.Start(Array.Empty<string>(), Path.Combine(Setup.Folder, "three"));
        Assert.NotNull(other);

        first!.Dispose();
        var next = await Task.Run(() => SingleInstance.Start(Array.Empty<string>(), library));
        Assert.NotNull(next);
        next!.Dispose();
    }
}
