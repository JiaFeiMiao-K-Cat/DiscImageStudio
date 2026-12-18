using System;
using System.IO;
using System.Reflection;

namespace DiscImageStudio.WinUI.Services;

internal static class DesktopStartupLog
{
    private static string? _path;

    internal static void Begin(string? isolatedDirectory)
    {
        string name = $"startup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log";
        string[] directories = isolatedDirectory is not null ? [isolatedDirectory] :
            [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscImageStudio", "Logs"),
             Path.Combine(Path.GetTempPath(), "DiscImageStudio", "Logs")];
        foreach (string directory in directories)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, name);
                var version = typeof(DesktopStartupLog).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
                File.WriteAllText(path, $"Disc Image Studio {version}, PID {Environment.ProcessId}\n");
                _path = path;
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
    }

    internal static void Stage(string message)
    {
        if (_path is not { } path) return;
        try { File.AppendAllText(path, $"{DateTime.UtcNow:O}  {message}\n"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    internal static void WindowLoaded()
    {
        if (_path is not { } path) return;
        Stage("Window content loaded");
        _path = null;
        if (Program.SmokeDirectory is not null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }
}
