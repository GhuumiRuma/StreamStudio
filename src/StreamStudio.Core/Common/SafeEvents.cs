using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Common;

/// <summary>
/// Raising an event so a listener that throws can't break the code that raised it: the exception goes to a "listener
/// failed" callback (usually a line in the log) instead. <c>Raise</c> stops at a listener that throws, as a plain call
/// would; <c>RaiseEach</c> still calls the listeners after it.
/// </summary>
public static class SafeEvents
{
    /// <summary>
    /// Raises <paramref name="handler"/>. A listener that throws is written to <paramref name="logger"/> at
    /// <paramref name="level"/> with <paramref name="message"/>, and the listeners after it don't run.
    /// </summary>
    public static void Raise(EventHandler? handler, object sender, ILogger logger, LogLevel level, string message)
    {
        if (handler is null) return;
        try
        {
            handler(sender, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            logger.Log(level, ex, message);
        }
    }

    /// <inheritdoc cref="Raise(EventHandler?, object, ILogger, LogLevel, string)"/>
    public static void Raise<TArgs>(EventHandler<TArgs>? handler, object sender, TArgs args, ILogger logger, LogLevel level, string message)
    {
        if (handler is null) return;
        try
        {
            handler(sender, args);
        }
        catch (Exception ex)
        {
            logger.Log(level, ex, message);
        }
    }

    /// <summary>Raises <paramref name="handler"/>. A listener that throws goes to <paramref name="failed"/>, and the listeners after it don't run.</summary>
    public static void Raise(EventHandler? handler, object sender, Action<Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        if (handler is null) return;
        try
        {
            handler(sender, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            failed(ex);
        }
    }

    /// <summary>Raises each listener of <paramref name="handler"/> in turn: one that throws goes to <paramref name="failed"/>, and the next one still runs.</summary>
    public static void RaiseEach(EventHandler? handler, object sender, Action<Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        if (handler is null) return;
        foreach (var listener in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler)listener)(sender, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                failed(ex);
            }
        }
    }
}
