namespace StreamStudio.CloudLibrary;

/// <summary>The list of everything in the library, including discovered read-only files. StreamStudio's entries are
/// saved in one document with a compare-and-swap, so two calls at once can't both spend the same space.</summary>
internal interface ILibraryCatalog
{
    Task<IReadOnlyList<CloudAsset>> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Resolves a discovered file's opaque ID to its existing object, never to a caller-supplied path.</summary>
    Task<string> ReadOnlyBlobNameAsync(string assetId, CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="change"/> on the current list and saves the result, trying again if someone else saved first.
    /// The change must be safe to run more than once.</summary>
    Task<T> UpdateAsync<T>(Func<List<CloudAsset>, T> change, CancellationToken cancellationToken);
}

/// <summary>The private object store holding the bytes. Nothing here ever returns a long-lived credential.</summary>
internal interface IObjectStore
{
    Task<string> WriteUrlAsync(string blobName, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    Task<string> ReadUrlAsync(string blobName, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>The length of a finished object, or null when there is none.</summary>
    Task<long?> LengthAsync(string blobName, CancellationToken cancellationToken);

    /// <summary>Freezes the object so an old write address can't change it any more.</summary>
    Task SealAsync(string blobName, CancellationToken cancellationToken);

    Task DeleteAsync(string blobName, CancellationToken cancellationToken);
}
