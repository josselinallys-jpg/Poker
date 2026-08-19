namespace Poker.Server;

/// <summary>Writes timestamped log lines to both the console and a per-run log file under logs/.</summary>
internal static class ServerLogger
{
    private static readonly object SyncRoot = new();
    private static readonly string LogFilePath = InitializeLogFile();

    private static string InitializeLogFile()
    {
        var logsDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(logsDirectory);
        return Path.Combine(logsDirectory, $"server-{DateTime.Now:yyyyMMdd-HHmmss}.log");
    }

    public static void Log(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        Console.WriteLine(line);

        lock (SyncRoot)
        {
            File.AppendAllText(LogFilePath, line + Environment.NewLine);
        }
    }
}
