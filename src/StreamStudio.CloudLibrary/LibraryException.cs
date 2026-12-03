namespace StreamStudio.CloudLibrary;

/// <summary>A refusal the caller can be told about, in plain words. It never carries a token, a signed address or a path.</summary>
internal sealed class LibraryException(CloudProblemKind kind, string message) : Exception(message)
{
    public CloudProblemKind Kind { get; } = kind;
}
