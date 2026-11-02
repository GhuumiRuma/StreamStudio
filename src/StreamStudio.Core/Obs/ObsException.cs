namespace StreamStudio.Core.Obs;

/// <summary>Plain-language OBS control failure.</summary>
public sealed class ObsException : Exception
{
    public ObsException(string message) : base(message) { }
    public ObsException(string message, Exception innerException) : base(message, innerException) { }
}
