using Microsoft.Extensions.Logging;
using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.App;

public enum StorageTransferState
{
    Waiting,
    Working,
    Complete,
    Failed,
    Canceled
}

public enum StorageTransferDirection
{
    Upload,
    Download
}

public sealed class StorageTransfer
{
    public Guid Id { get; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required StorageTransferDirection Direction { get; init; }
    public StorageTransferState State { get; set; }
    public long CompletedBytes { get; set; }
    public long TotalBytes { get; set; }
    public string? Message { get; set; }

    public int Percent =>
        TotalBytes <= 0 ? 0 : (int)Math.Clamp(CompletedBytes * 100 / TotalBytes, 0, 100);
}

public sealed class StorageBuddySession(
    StorageConnectionStore connectionStore,
    MsalStorageSignIn signIn,
    IFileTransferService files,
    ILogger<StorageBuddySession> logger) : IDisposable
{
    private readonly List<StorageTransfer> _transfers = [];
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private CancellationTokenSource? _operation;
    private IStorageBrowser? _browser;
    private bool _initialized;

    public StorageConnection? Connection { get; private set; }
    public IReadOnlyList<StorageEntry> Items { get; private set; } = [];
    public IReadOnlyList<StorageTransfer> Transfers => _transfers;
    public StorageEntry? SelectedItem { get; private set; }
    public string Prefix { get; private set; } = "";
    public bool IsSignedIn => signIn.SignedInAs is not null;
    public string? SignedInAs => signIn.SignedInAs;
    public bool IsBusy { get; private set; }
    public string? Activity { get; private set; }
    public string? Problem { get; private set; }
    public string? Notice { get; private set; }
    public StorageTransfer? ActiveTransfer =>
        _transfers.FirstOrDefault(transfer => transfer.State == StorageTransferState.Working);

    public event EventHandler? Changed;

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            Connection = await connectionStore.LoadAsync();
            if (Connection is null) return;
            if (await signIn.TrySignInQuietlyAsync(Connection, CancellationToken.None))
            {
                _browser = new AzureBlobStorageBrowser(Connection, signIn);
                await LoadAsync("", CancellationToken.None);
            }
        }
        catch (StorageBuddyException exception)
        {
            Problem = exception.Message;
        }
        finally
        {
            Notify();
        }
    }

    public Task<bool> ConnectAsync(StorageConnection connection) =>
        RunAsync("Signing in with Microsoft...", async token =>
        {
            var normalized = connection.Normalize();
            Items = [];
            SelectedItem = null;
            Prefix = "";
            _browser = null;
            Notify();
            await signIn.SignInAsync(normalized, token);
            await connectionStore.SaveAsync(normalized);
            Connection = normalized;
            _browser = new AzureBlobStorageBrowser(normalized, signIn);
            await LoadAsync("", token);
            Notice = $"Connected to {normalized.ContainerName}.";
        });

    public async Task<bool> SignInAsync()
    {
        if (Connection is null) return false;
        return await RunAsync("Signing in with Microsoft...", async token =>
        {
            await signIn.SignInAsync(Connection, token);
            Items = [];
            SelectedItem = null;
            _browser = new AzureBlobStorageBrowser(Connection, signIn);
            Notify();
            await LoadAsync(Prefix, token);
            Notice = "Signed in. Your files are ready.";
        });
    }

    public Task<bool> SignOutAsync() =>
        RunAsync("Signing out...", async _ =>
        {
            await signIn.SignOutAsync();
            _browser = null;
            Items = [];
            SelectedItem = null;
            Notice = "Signed out. The connection is still saved on this device.";
        });

    public Task<bool> RefreshAsync() =>
        RunAsync("Refreshing files...", token => LoadAsync(Prefix, token));

    public Task<bool> OpenFolderAsync(StorageEntry entry)
    {
        if (!entry.IsFolder) return Task.FromResult(false);
        return RunAsync($"Opening {entry.Name}...", token => LoadAsync(entry.Path, token));
    }

    public Task<bool> NavigateAsync(string prefix) =>
        RunAsync("Opening folder...", token => LoadAsync(BlobPath.NormalizePrefix(prefix), token));

    public void Select(StorageEntry? item)
    {
        SelectedItem = item;
        Notify();
    }

    public Task<bool> CreateFolderAsync(string name) =>
        RunAsync("Creating folder...", async token =>
        {
            await RequireBrowser().CreateFolderAsync(Prefix, name, token);
            await LoadAsync(Prefix, token);
            Notice = $"Created {name}.";
        });

    public Task<bool> RenameAsync(string newName)
    {
        var item = SelectedItem;
        if (item is null) return Task.FromResult(false);
        return RunAsync($"Renaming {item.Name}...", async token =>
        {
            await RequireBrowser().RenameAsync(item, newName, null, token);
            await LoadAsync(Prefix, token);
            Notice = $"Renamed {item.Name} to {newName}.";
        });
    }

    public Task<bool> DeleteAsync()
    {
        var item = SelectedItem;
        if (item is null) return Task.FromResult(false);
        return RunAsync($"Deleting {item.Name}...", async token =>
        {
            await RequireBrowser().DeleteAsync(item, null, token);
            await LoadAsync(Prefix, token);
            Notice = $"Deleted {item.Name}.";
        });
    }

    public async Task<bool> UploadAsync()
    {
        if (IsBusy || _browser is null) return false;
        IReadOnlyList<StorageUploadFile> picked;
        try
        {
            picked = await files.PickUploadsAsync();
        }
        catch (StorageBuddyException exception)
        {
            Problem = exception.Message;
            Notify();
            return false;
        }

        if (picked.Count == 0)
        {
            Notice = "No files were selected.";
            Notify();
            return true;
        }

        return await RunAsync($"Uploading {picked.Count} file(s)...", async token =>
        {
            var prefix = Prefix;
            var failures = 0;
            foreach (var file in picked)
            {
                token.ThrowIfCancellationRequested();
                var transfer = StartTransfer(file.Name, StorageTransferDirection.Upload, file.Length);
                try
                {
                    await using var stream = await file.OpenAsync();
                    var length = file.Length > 0 ? file.Length : stream.CanSeek ? stream.Length : 0;
                    transfer.TotalBytes = length;
                    await RequireBrowser().UploadAsync(prefix, file.Name, stream, length, file.ContentType, Progress(transfer), token);
                    FinishTransfer(transfer, StorageTransferState.Complete, "Uploaded");
                }
                catch (StorageBuddyException exception)
                {
                    failures++;
                    FinishTransfer(transfer, StorageTransferState.Failed, exception.Message);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failures++;
                    FinishTransfer(transfer, StorageTransferState.Failed, "This file couldn't be read from the device.");
                    logger.LogWarning(exception, "A selected file could not be read for upload.");
                }
            }

            await LoadAsync(prefix, token);
            Notice = failures == 0
                ? $"{picked.Count} file(s) uploaded."
                : $"{picked.Count - failures} file(s) uploaded; {failures} need attention in Transfers.";
        });
    }

    public async Task<bool> DownloadAsync()
    {
        var item = SelectedItem;
        if (item is null || item.IsFolder || IsBusy || _browser is null) return false;
        return await RunAsync($"Downloading {item.Name}...", async token =>
        {
            var transfer = StartTransfer(item.Name, StorageTransferDirection.Download, item.SizeBytes ?? 0);
            try
            {
                var location = await files.SaveDownloadAsync(_browser, item, Progress(transfer), token);
                FinishTransfer(transfer, StorageTransferState.Complete, $"Saved to {location}");
                Notice = $"{item.Name} was saved to the folder you chose.";
            }
            catch (OperationCanceledException)
            {
                FinishTransfer(transfer, StorageTransferState.Canceled, "Stopped");
                throw;
            }
            catch (StorageBuddyException exception)
            {
                FinishTransfer(transfer, StorageTransferState.Failed, exception.Message);
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                FinishTransfer(transfer, StorageTransferState.Failed, "The file couldn't be saved on this device.");
                logger.LogWarning(exception, "A StorageBuddy download could not be saved.");
                throw;
            }
        });
    }

    public async Task DisconnectAsync()
    {
        Stop();
        await RunAsync("Removing connection...", async _ =>
        {
            await signIn.SignOutAsync();
            connectionStore.Clear();
            Connection = null;
            _browser = null;
            Prefix = "";
            Items = [];
            SelectedItem = null;
            _transfers.Clear();
            Notice = "The connection was removed from this device.";
        });
    }

    public void Stop()
    {
        _operation?.Cancel();
        var active = ActiveTransfer;
        if (active is not null)
        {
            active.State = StorageTransferState.Canceled;
            active.Message = "Stopped";
        }

        Notify();
    }

    public void ClearMessages()
    {
        Problem = null;
        Notice = null;
        Notify();
    }

    public void Dispose()
    {
        _operation?.Cancel();
        _operation?.Dispose();
        _operationGate.Dispose();
    }

    private async Task<bool> RunAsync(string activity, Func<CancellationToken, Task> action)
    {
        if (!await _operationGate.WaitAsync(0)) return false;
        try
        {
            IsBusy = true;
            Activity = activity;
            Problem = null;
            Notice = null;
            _operation?.Dispose();
            _operation = new CancellationTokenSource();
            Notify();
            await action(_operation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            Notice = "Stopped. Nothing else was changed.";
            return false;
        }
        catch (StorageBuddyException exception)
        {
            Problem = exception.Message;
            logger.LogWarning(exception.InnerException ?? exception, "A StorageBuddy action failed with {ProblemKind}.", exception.Problem);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = "That action couldn't finish on this device. Check access to your files and try again.";
            logger.LogWarning(exception, "A StorageBuddy action could not access device storage.");
            return false;
        }
        finally
        {
            IsBusy = false;
            Activity = null;
            _operation?.Dispose();
            _operation = null;
            _operationGate.Release();
            Notify();
        }
    }

    private async Task LoadAsync(string prefix, CancellationToken cancellationToken)
    {
        var browser = RequireBrowser();
        var cleanPrefix = BlobPath.NormalizePrefix(prefix);
        var items = await browser.ListAsync(cleanPrefix, cancellationToken);
        Prefix = cleanPrefix;
        Items = items;
        SelectedItem = null;
        Notify();
    }

    private IStorageBrowser RequireBrowser() =>
        _browser ?? throw new StorageBuddyException(StorageProblem.AccessDenied, "Sign in to your storage account first.");

    private StorageTransfer StartTransfer(string name, StorageTransferDirection direction, long totalBytes)
    {
        var transfer = new StorageTransfer
        {
            Name = name,
            Direction = direction,
            State = StorageTransferState.Working,
            TotalBytes = totalBytes,
            Message = direction == StorageTransferDirection.Upload ? "Uploading" : "Downloading"
        };
        _transfers.Insert(0, transfer);
        if (_transfers.Count > 30) _transfers.RemoveRange(30, _transfers.Count - 30);
        Notify();
        return transfer;
    }

    private IProgress<StorageTransferProgress> Progress(StorageTransfer transfer) =>
        new Progress<StorageTransferProgress>(progress =>
        {
            transfer.CompletedBytes = progress.CompletedBytes;
            transfer.TotalBytes = progress.TotalBytes;
            Notify();
        });

    private void FinishTransfer(StorageTransfer transfer, StorageTransferState state, string message)
    {
        transfer.State = state;
        transfer.Message = message;
        if (state == StorageTransferState.Complete && transfer.TotalBytes > 0)
            transfer.CompletedBytes = transfer.TotalBytes;
        Notify();
    }

    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);
}
