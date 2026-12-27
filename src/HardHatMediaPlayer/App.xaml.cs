using System.Windows;
using HardHatMediaPlayer.Services;
using LibVLCSharp.Shared;

namespace HardHatMediaPlayer;

public partial class App : Application
{
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [PluginCache.CheckSwitch])
        {
            Shutdown(PluginCache.NeedsRebuild() ? 1 : 0);
            return;
        }
        if (e.Args is not [PluginCache.GenerateSwitch])
        {
            _instance = SingleInstance.Start(e.Args, LibraryStore.AppDir);
            if (_instance is null) { Shutdown(); return; }
        }
        Core.Initialize();
        if (e.Args is [PluginCache.GenerateSwitch])
        {
            using (new LibVLC(PluginCache.RebuildOptions)) { }
            PluginCache.Stamp();
            Shutdown(PluginCache.NeedsRebuild() ? 1 : 0);
            return;
        }
        var window = new MainWindow(e.Args) { EarlyFiles = _instance is null ? null : _instance.TakeEarly };
        MainWindow = window;
        window.Closing += (_, _) => _instance?.Dispose();
        window.Show();
        _instance?.OnReceived(files => window.Dispatcher.BeginInvoke(() => window.OpenFromAnotherLaunch(files)));
    }
}
