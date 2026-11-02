namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>The engine answered a request with an error. <see cref="Code"/> is an <see cref="EngineStatus"/> value.</summary>
public sealed class EngineRequestException : Exception
{
    public EngineRequestException(string requestType, int code, string? comment)
        : base(string.IsNullOrWhiteSpace(comment) ? $"{requestType} failed ({code})." : $"{requestType} failed ({code}): {comment}")
    {
        RequestType = requestType;
        Code = code;
        Comment = comment;
    }

    public string RequestType { get; }

    public int Code { get; }

    public string? Comment { get; }
}

/// <summary>The connection to the other side is gone (the engine exited or the app closed the pipe).</summary>
public sealed class EngineDisconnectedException : IOException
{
    public EngineDisconnectedException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
