using System;
using System.IO;

namespace LivelyEyes;

/// <summary>
/// LivelyEyes' own small log file (in its plugin config folder), so problems can be read even when Dalamud's own
/// log is full. Kept under 1 MB: when it grows past that, it starts over.
/// </summary>
internal static class FileLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string? path;

    public static string Path => path ??= System.IO.Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "LivelyEyes.log");

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                var file = new FileInfo(Path);
                if (file.Exists && file.Length > MaxBytes)
                    file.Delete();
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // never let logging break the plugin
        }
    }

    public static void Error(Exception ex, string what) => Write($"ERROR {what}: {ex}");
}
