namespace TurfTime2.Helpers;

/// <summary>
/// Saves the last fatal managed exception to a small file so the next launch
/// can show it (TestFlight crash logs do not include .NET exception text).
/// </summary>
public static class CrashLog
{
    public const string FileName = "last-crash.txt";
    public const int MaxLength = 8000;

    public static string Format(Exception? ex, string source, DateTimeOffset when, string? appVersion = null)
    {
        var text = $"When: {when:yyyy-MM-dd HH:mm:ss zzz}\nSource: {source}\n"
                   + (string.IsNullOrWhiteSpace(appVersion) ? "" : $"Version: {appVersion}\n")
                   + (ex?.ToString() ?? "(no exception object)");
        return text.Length <= MaxLength ? text : text[..MaxLength] + "\n…(truncated)";
    }

    public static void Write(string directory, string text)
    {
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, FileName), text);
        }
        catch
        {
            // Never throw from a crash handler.
        }
    }

    /// <summary>Returns the saved crash text once, then deletes it.</summary>
    public static string? ReadAndClear(string directory)
    {
        try
        {
            var path = Path.Combine(directory, FileName);
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path);
            File.Delete(path);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>First line of the exception (type: message) for a short alert.</summary>
    public static string Summary(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith("When:", StringComparison.Ordinal)
                || t.StartsWith("Source:", StringComparison.Ordinal)
                || t.StartsWith("Version:", StringComparison.Ordinal))
                continue;
            return t.Length <= 300 ? t : t[..300] + "…";
        }
        return "Unknown error";
    }
}
