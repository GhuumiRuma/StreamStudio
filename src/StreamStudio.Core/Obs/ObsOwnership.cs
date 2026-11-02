using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Obs;

/// <summary>
/// Which OBS Stream Studio opened itself: its process id, the moment it started and its program. Quitting closes that
/// OBS and never one she opened herself (or Streamlabs' copy of OBS, which is a different program). It's only trusted
/// while all three still match, because Windows reuses process ids.
/// </summary>
internal interface IObsOwnership
{
    ProcessIdentity? Owned { get; }

    void Remember(ProcessIdentity? owned);
}

internal sealed class InMemoryObsOwnership : IObsOwnership
{
    private ProcessIdentity? _owned;

    public ProcessIdentity? Owned => Volatile.Read(ref _owned);

    public void Remember(ProcessIdentity? owned) => Volatile.Write(ref _owned, owned);
}

/// <summary>
/// Keeps <see cref="IObsOwnership"/> in runtime\owned-obs.json, so a Stream Studio that crashed or was ended in Task
/// Manager still knows which OBS it opened after it starts again.
/// </summary>
internal sealed class FileObsOwnership(AppPaths paths, ILogger<FileObsOwnership> logger) : IObsOwnership
{
    public const string FileName = "owned-obs.json";

    private readonly object _gate = new();
    private bool _loaded;
    private ProcessIdentity? _owned;

    public string MarkerPath => Path.Combine(paths.RuntimeDir, FileName);

    public ProcessIdentity? Owned
    {
        get
        {
            lock (_gate)
            {
                if (!_loaded)
                {
                    _owned = Load();
                    _loaded = true;
                }

                return _owned;
            }
        }
    }

    public void Remember(ProcessIdentity? owned)
    {
        lock (_gate)
        {
            _loaded = true;
            var written = File.Exists(MarkerPath);
            if (Equals(_owned, owned) && written == owned is not null)
            {
                return;
            }

            _owned = owned;
            try
            {
                if (owned is null)
                {
                    File.Delete(MarkerPath);
                    return;
                }

                Directory.CreateDirectory(paths.RuntimeDir);
                var temp = MarkerPath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(owned, StudioJson.File));
                File.Move(temp, MarkerPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Couldn't write down which OBS Stream Studio opened.");
            }
        }
    }

    private ProcessIdentity? Load()
    {
        try
        {
            if (!File.Exists(MarkerPath))
            {
                return null;
            }

            var owned = JsonSerializer.Deserialize<ProcessIdentity>(File.ReadAllText(MarkerPath), StudioJson.File);
            return owned is { ProcessId: > 0 } && !string.IsNullOrWhiteSpace(owned.ExecutablePath) ? owned : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            logger.LogDebug(ex, "The note of which OBS Stream Studio opened couldn't be read, so it was ignored.");
            return null;
        }
    }
}
