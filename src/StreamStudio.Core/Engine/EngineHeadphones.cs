using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.Core.Engine;

/// <summary>The headphones she can pick, and the ones "Hear it in my headphones" plays through now.</summary>
/// <param name="Devices">Windows' default first, then every speaker and headphone the PC has.</param>
/// <param name="CurrentId">The device used now: <see cref="DefaultId"/> for Windows' default.</param>
public sealed record HeadphonesChoice(IReadOnlyList<ObsListItem> Devices, string CurrentId, string CurrentName)
{
    /// <summary>Whatever Windows plays sound through (OBS's "Default" monitoring device).</summary>
    public const string DefaultId = "default";

    public const string DefaultName = "Windows default";
}

/// <summary>The headphones the engine now plays through, after any successful switch (a pick, an undo or a redo).</summary>
public sealed class HeadphonesChangedEventArgs(string deviceId, string deviceName) : EventArgs
{
    public string DeviceId { get; } = deviceId;

    public string DeviceName { get; } = deviceName;
}

/// <summary>
/// Where the built-in engine plays "Hear it in my headphones" (OBS's monitoring device). The engine remembers the
/// choice. With her own OBS, OBS's Settings pick it instead.
/// </summary>
public interface IEngineHeadphones
{
    /// <summary>Raised (on any thread) after <see cref="SetAsync"/> worked, whoever asked for it.</summary>
    event EventHandler<HeadphonesChangedEventArgs>? Changed;

    /// <exception cref="ObsException">The engine isn't running or couldn't list them; the message says why.</exception>
    Task<HeadphonesChoice> GetAsync(CancellationToken cancellationToken = default);

    /// <exception cref="ObsException">The engine couldn't switch to them; the message says why.</exception>
    Task SetAsync(string deviceId, string deviceName, CancellationToken cancellationToken = default);
}

internal sealed class EngineHeadphones(IEngineSupervisor supervisor) : IEngineHeadphones
{
    public event EventHandler<HeadphonesChangedEventArgs>? Changed;

    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    public async Task<HeadphonesChoice> GetAsync(CancellationToken cancellationToken = default)
    {
        var channel = await ChannelAsync(cancellationToken).ConfigureAwait(false);
        var list = await RequestAsync(channel, EngineProtocol.GetDevices, new JsonObject { ["kind"] = EngineProtocol.DeviceKinds.Monitoring }, cancellationToken).ConfigureAwait(false);
        var current = await RequestAsync(channel, EngineProtocol.GetMonitoringDevice, null, cancellationToken).ConfigureAwait(false);
        return Parse(list, current);
    }

    public async Task SetAsync(string deviceId, string deviceName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        var isDefault = string.Equals(deviceId, HeadphonesChoice.DefaultId, StringComparison.OrdinalIgnoreCase);
        var data = new JsonObject
        {
            ["deviceId"] = isDefault ? HeadphonesChoice.DefaultId : deviceId,
            ["deviceName"] = isDefault ? "Default" : string.IsNullOrWhiteSpace(deviceName) ? deviceId : deviceName,
        };
        var channel = await ChannelAsync(cancellationToken).ConfigureAwait(false);
        await RequestAsync(channel, EngineProtocol.SetMonitoringDevice, data, cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, new HeadphonesChangedEventArgs(
            isDefault ? HeadphonesChoice.DefaultId : deviceId,
            isDefault ? HeadphonesChoice.DefaultName : string.IsNullOrWhiteSpace(deviceName) ? deviceId : deviceName));
    }

    /// <summary>The engine's answers in her words: Windows' default first, each device once, and the current one as listed.</summary>
    internal static HeadphonesChoice Parse(JsonElement list, JsonElement current)
    {
        var devices = new List<ObsListItem> { new(HeadphonesChoice.DefaultName, HeadphonesChoice.DefaultId, true) };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { HeadphonesChoice.DefaultId };
        if (list.ValueKind == JsonValueKind.Object && list.TryGetProperty("devices", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (ReadString(item, "id") is { } id && seen.Add(id))
                {
                    devices.Add(new ObsListItem(ReadString(item, "name") ?? id, id, true));
                }
            }
        }

        var currentId = ReadString(current, "deviceId") ?? HeadphonesChoice.DefaultId;
        if (devices.Find(d => string.Equals(d.Value, currentId, StringComparison.OrdinalIgnoreCase)) is { } listed)
        {
            return new HeadphonesChoice(devices, listed.Value, listed.Name);
        }

        return new HeadphonesChoice(devices, currentId, ReadString(current, "deviceName") ?? currentId);
    }

    private async Task<EngineChannel> ChannelAsync(CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(StartWait);
        try
        {
            var connection = await supervisor.GetConnectionAsync(wait.Token).ConfigureAwait(false);
            return connection.Channel;
        }
        catch (EngineUnavailableException ex)
        {
            throw new ObsException(ex.Message, ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ObsException("The video engine is still starting. Try again in a moment.", ex);
        }
    }

    private static async Task<JsonElement> RequestAsync(EngineChannel channel, string type, JsonObject? data, CancellationToken cancellationToken)
    {
        try
        {
            return await channel.RequestAsync(type, data, RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (EngineRequestException ex)
        {
            throw new ObsException(string.IsNullOrWhiteSpace(ex.Comment) ? "The video engine couldn't do that. Try again." : ex.Comment, ex);
        }
        catch (EngineDisconnectedException ex)
        {
            throw new ObsException("The video engine stopped for a moment. Try again when it's back.", ex);
        }
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;
}
