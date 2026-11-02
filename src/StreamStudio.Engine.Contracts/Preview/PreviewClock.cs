namespace StreamStudio.Engine.Contracts.Preview;

/// <summary>The clock preview frames are stamped with (see <see cref="PreviewBufferLayout.FrameTimeMsOffset"/>).</summary>
public static class PreviewClock
{
    /// <summary>Unix time in milliseconds, low 32 bits.</summary>
    public static uint NowMs() => unchecked((uint)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    /// <summary>How many milliseconds before <paramref name="nowMs"/> a frame stamped <paramref name="frameTimeMs"/> was published.</summary>
    public static uint AgeMs(uint frameTimeMs, uint nowMs) => unchecked(nowMs - frameTimeMs);
}
