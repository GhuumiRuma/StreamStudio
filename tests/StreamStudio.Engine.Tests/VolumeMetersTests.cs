using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Events;

namespace StreamStudio.Engine.Tests;

public sealed class VolumeMetersTests
{
    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(-6.0206003f, 0.5f)]
    [InlineData(float.NegativeInfinity, 0f)]
    public void DbToMul_matches_libobs_math(float db, float expected) =>
        Assert.Equal(expected, VolumeMeters.DbToMul(db), 5);

    [Fact]
    public void Meter_Update_and_Read_convert_db_values_to_multipliers()
    {
        var meter = new VolumeMeters.Meter(0, 0, 123);
        var now = Stopwatch.GetTimestamp();
        float[] magnitude = [-6.0206003f, 0f, .. Enumerable.Repeat(float.NegativeInfinity, 6)];
        float[] peak = [-3.0103002f, -6.0206003f, .. Enumerable.Repeat(float.NegativeInfinity, 6)];
        float[] inputPeak = [0f, -3.0103002f, .. Enumerable.Repeat(float.NegativeInfinity, 6)];

        meter.Update(magnitude, peak, inputPeak, now);
        var levels = new float[2 * VolumeMeters.LevelsPerChannel];
        meter.Read(levels, now);

        Assert.Equal(0.5, levels[0], 5);
        Assert.Equal(0.707106, levels[1], 5);
        Assert.Equal(1.0, levels[2], 5);
        Assert.Equal(1.0, levels[3], 5);
        Assert.Equal(0.5, levels[4], 5);
        Assert.Equal(0.707106, levels[5], 5);
    }

    [Fact]
    public void Meter_keeps_peak_until_read_then_resets_peak_window()
    {
        var meter = new VolumeMeters.Meter(0, 0, 123);
        var now = Stopwatch.GetTimestamp();
        float[] low = [.. Enumerable.Repeat(-20f, 8)];
        float[] high = [.. Enumerable.Repeat(0f, 8)];
        float[] broken = [.. Enumerable.Repeat(float.NaN, 8)];

        meter.Update(low, low, low, now);
        meter.Update(low, high, high, now);
        meter.Update(low, broken, broken, now);
        var first = new float[VolumeMeters.LevelsPerChannel];
        meter.Read(first, now);
        meter.Update(low, low, low, now);
        var second = new float[VolumeMeters.LevelsPerChannel];
        meter.Read(second, now);

        Assert.Equal(1.0, first[1], 5);
        Assert.Equal(0.1, second[1], 5);
    }

    [Fact]
    public void Meter_Read_returns_zeroes_when_stale_or_never_updated()
    {
        var meter = new VolumeMeters.Meter(0, 0, 123);
        var none = new float[VolumeMeters.LevelsPerChannel];
        meter.Read(none, Stopwatch.GetTimestamp());

        meter.Update([.. Enumerable.Repeat(0f, 8)], [.. Enumerable.Repeat(0f, 8)], [.. Enumerable.Repeat(0f, 8)], 1);
        float[] stale = [7f, 7f, 7f];
        meter.Read(stale, Stopwatch.Frequency);

        Assert.Equal(0.0, none[0]);
        Assert.Equal([0f, 0f, 0f], stale);
    }

    [Fact]
    public void Levels_are_written_the_way_obs_websocket_sends_them()
    {
        float[] levels = [0.5f, 0.70710677f, 1f, 0f, 0.1f, 1.2345678e-5f];
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            VolumeMeters.WriteLevels(writer, levels);
        }

        var expected = new JsonArray(new JsonArray(0.5f, 0.70710677f, 1f), new JsonArray(0f, 0.1f, 1.2345678e-5f)).ToJsonString();
        Assert.Equal(expected, Encoding.UTF8.GetString(buffer.ToArray()));
    }
}

