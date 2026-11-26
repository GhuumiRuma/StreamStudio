namespace StreamStudio.Core.Presentation;

/// <summary>Applies each report on the calling thread at once, so reports reach a model in the order they were made.</summary>
public sealed class InOrderProgress<T>(Action<T> apply) : IProgress<T>
{
    public void Report(T value) => apply(value);
}
