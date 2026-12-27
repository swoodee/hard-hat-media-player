using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace HardHatMediaPlayer.Tests;

internal static class Setup
{
    public static string Folder { get; } = Directory.CreateTempSubdirectory("hardhat-tests-").FullName;

    /// <summary>Runs before any test: the library must never be the real one of whoever runs the tests.</summary>
    [ModuleInitializer]
    public static void UseTemporaryLibrary()
    {
        Environment.SetEnvironmentVariable("HARDHAT_DATA", Path.Combine(Folder, "data"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        };
    }
}
