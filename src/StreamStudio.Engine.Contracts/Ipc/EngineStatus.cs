namespace StreamStudio.Engine.Contracts.Ipc;

/// <summary>
/// Result codes for engine requests. They are obs-websocket 5's RequestStatus values, so the app's existing OBS
/// code (which already understands them) works the same against the built-in engine.
/// </summary>
public static class EngineStatus
{
    public const int Success = 100;

    public const int MissingRequestType = 203;
    public const int UnknownRequestType = 204;
    public const int GenericError = 205;

    /// <summary>A request that only makes sense inside a RequestBatch (Sleep) arrived on its own.</summary>
    public const int UnsupportedRequestBatchExecutionType = 206;

    /// <summary>The engine is still starting (EngineInitialize hasn't finished).</summary>
    public const int NotReady = 207;

    public const int MissingRequestField = 300;
    public const int MissingRequestData = 301;

    public const int InvalidRequestField = 400;
    public const int InvalidRequestFieldType = 401;
    public const int RequestFieldOutOfRange = 402;
    public const int RequestFieldEmpty = 403;
    public const int TooManyRequestFields = 404;

    public const int OutputRunning = 500;
    public const int OutputNotRunning = 501;
    public const int StudioModeActive = 505;
    public const int StudioModeNotActive = 506;

    public const int ResourceNotFound = 600;
    public const int ResourceAlreadyExists = 601;
    public const int InvalidResourceType = 602;
    public const int NotEnoughResources = 603;
    public const int InvalidResourceState = 604;
    public const int InvalidInputKind = 605;
    public const int ResourceNotConfigurable = 606;
    public const int InvalidFilterKind = 607;

    public const int ResourceCreationFailed = 700;
    public const int ResourceActionFailed = 701;
    public const int RequestProcessingFailed = 702;
    public const int CannotAct = 703;
}
