using System.IO;

namespace NGCTelemetryAgent.Services;

public class LogService
{
    private const int MaxEntries = 500;
    private readonly object _lock = new();
    private readonly List<string> _entries = new();
    private readonly string _logPath;

    public event Action<string>? LogAdded;
    public event Action? LogsCleared;

    public LogService()
    {
        _logPath = Path.Combine(AppContext.BaseDirectory, "agent.log");
    }

    public void Log(string message, string level = "INFO")
    {
        var line = message.StartsWith("[20")
            ? message
            : $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";

        lock (_lock)
        {
            _entries.Add(line);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(0);
            }

            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
            catch { }
        }

        LogAdded?.Invoke(line);
    }

    public IReadOnlyList<string> GetEntries()
    {
        lock (_lock)
        {
            return _entries.ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
        LogsCleared?.Invoke();
    }
}
