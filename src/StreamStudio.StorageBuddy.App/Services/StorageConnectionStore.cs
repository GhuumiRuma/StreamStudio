using System.Text.Json;
using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.App;

public sealed class StorageConnectionStore
{
    private const string Key = "storagebuddy.connection.v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<StorageConnection?> LoadAsync()
    {
        try
        {
            var text = await SecureStorage.Default.GetAsync(Key);
            if (string.IsNullOrWhiteSpace(text)) return null;
            var connection = JsonSerializer.Deserialize<StorageConnection>(text, Json);
            if (connection is null || !connection.IsComplete)
                throw new StorageBuddyException(StorageProblem.Invalid, "The saved connection details are incomplete. Enter them again.");
            return connection.Normalize();
        }
        catch (StorageBuddyException)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Invalid, "The saved connection details couldn't be read. Enter them again.", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "StorageBuddy couldn't open this device's secure storage.", exception);
        }
    }

    public async Task SaveAsync(StorageConnection connection)
    {
        var normalized = connection.Normalize();
        if (StorageConnection.Problem(normalized) is { } problem)
            throw new StorageBuddyException(StorageProblem.Invalid, problem);

        try
        {
            await SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(normalized, Json));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "The connection details couldn't be saved securely on this device.", exception);
        }
    }

    public void Clear()
    {
        try
        {
            SecureStorage.Default.Remove(Key);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "The saved connection couldn't be removed from this device.", exception);
        }
    }
}
