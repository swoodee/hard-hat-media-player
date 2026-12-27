using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HardHatMediaPlayer.Services;

/// <summary>
/// One running player per library. Opening a file from Explorer while the player runs hands the file to it
/// instead of starting a second copy, which would also overwrite the first one's library on exit.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<string[]> _early = new();
    private Action<string[]>? _received;

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>
    /// The instance to keep for the app's lifetime, or null when another player took the files and this
    /// process should exit.
    /// </summary>
    public static SingleInstance? Start(string[] args, string dataFolder)
    {
        var name = NameFor(dataFolder);
        var files = args.Select(FullPath).ToArray();
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var mutex = new Mutex(true, @"Local\" + name, out var first);
            if (first)
            {
                var instance = new SingleInstance(mutex);
                _ = instance.ListenAsync(name);
                return instance;
            }
            mutex.Dispose();
            if (TrySend(name, files)) return null;
            // The other player is closing (its name frees up in a moment) or isn't answering.
            if (waited.Elapsed.TotalSeconds > 8) return new SingleInstance(new Mutex());
            Thread.Sleep(150);
        }
    }

    /// <summary>Files that arrived before <see cref="OnReceived"/> was set.</summary>
    public string[] TakeEarly()
    {
        lock (_gate)
        {
            var files = _early.SelectMany(f => f).ToArray();
            _early.Clear();
            return files;
        }
    }

    /// <summary>Files sent by later launches, on a background thread. Anything that arrived earlier is delivered at once.</summary>
    public void OnReceived(Action<string[]> handler)
    {
        List<string[]> waiting;
        lock (_gate)
        {
            _received = handler;
            waiting = _early.ToList();
            _early.Clear();
        }
        foreach (var files in waiting) handler(files);
    }

    public static string NameFor(string dataFolder) =>
        "HardHatMediaPlayer-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataFolder).ToLowerInvariant())))[..16];

    /// <summary>The running player has another working folder, so relative paths must be resolved here.</summary>
    private static string FullPath(string arg) => File.Exists(arg) || Directory.Exists(arg) ? Path.GetFullPath(arg) : arg;

    private async Task ListenAsync(string name)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                var files = JsonSerializer.Deserialize<string[]>(await reader.ReadToEndAsync(_stop.Token).ConfigureAwait(false));
                if (files is null) continue;
                Action<string[]>? handler;
                lock (_gate)
                {
                    handler = _received;
                    if (handler is null) _early.Add(files);
                }
                handler?.Invoke(files);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or JsonException) { }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    private static bool TrySend(string name, string[] files)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(500);
            AllowSetForegroundWindow(-1); // let the running player come to the front
            pipe.Write(JsonSerializer.SerializeToUtf8Bytes(files));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Called when the window closes: from here on a new launch starts its own player.</summary>
    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _mutex.Dispose();
    }
}
