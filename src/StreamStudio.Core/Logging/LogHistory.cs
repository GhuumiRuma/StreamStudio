using System.Collections.Concurrent;

namespace StreamStudio.Core.Logging;

internal sealed class LogHistory(string logDirectory) : ILogHistory
{
    private const int Capacity = 1000;
    private readonly object _gate = new();
    private readonly Queue<string> _lines = new(Capacity);

    public string LogDirectory { get; } = logDirectory;

    public void Add(string line)
    {
        lock (_gate)
        {
            if (_lines.Count == Capacity)
            {
                _lines.Dequeue();
            }

            _lines.Enqueue(line);
        }
    }

    public IReadOnlyList<string> Recent(int maxLines = 500)
    {
        lock (_gate)
        {
            var count = Math.Clamp(maxLines, 0, Capacity);
            return _lines.TakeLast(count).ToArray();
        }
    }
}
