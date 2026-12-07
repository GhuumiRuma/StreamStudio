namespace StreamStudio.Core.Security;

/// <summary>
/// secrets.dat: named secret values (sign-in token caches, stream keys, publish key, OBS password, overlay token, OBS backup),
/// encrypted at rest with DPAPI (CurrentUser). Every value is registered with <see cref="ISecretRegistry"/>
/// on load and on set, so it is masked everywhere. Thread-safe.
/// </summary>
public interface ISecretStore
{
    /// <summary>Plain-language problem found while loading (e.g. secrets.dat was made by another Windows user and couldn't be read), or null.</summary>
    string? LoadWarning { get; }

    string? Get(string name);

    bool Has(string name);

    /// <summary>Stores (and saves) a value; null or empty removes it.</summary>
    void Set(string name, string? value);

    /// <summary>Raised after a value changed; the argument is the secret name (never the value).</summary>
    event EventHandler<string>? Changed;
}

/// <summary>Masks every registered secret in text (logs, error messages, diagnostics).</summary>
public interface ISecretMasker : ISecretRegistry
{
    /// <summary>Returns <paramref name="text"/> with every known secret (and anything that looks like one) replaced by "****".</summary>
    string Mask(string? text);
}
