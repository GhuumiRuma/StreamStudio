namespace StreamStudio.Core.Security;

/// <summary>
/// Collects every secret value (stream keys, publish key, generated passwords, OBS password) so that log
/// output, error messages and diagnostics can be masked. Implemented by the secret masker.
/// </summary>
public interface ISecretRegistry
{
    /// <summary>Registers a secret for masking. Null, empty or whitespace values are ignored.</summary>
    void Register(string? secret);
}
