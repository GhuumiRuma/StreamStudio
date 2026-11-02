using System.Diagnostics;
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
        var levels = meter.Read(2, now);

        Assert.Equal(2, levels.Count);
        Assert.Equal(0.5, levels[0]![0]!.GetValue<float>(), 5);
        Assert.Equal(0.707106, levels[0]![1]!.GetValue<float>(), 5);
        Assert.Equal(1.0, levels[0]![2]!.GetValue<float>(), 5);
        Assert.Equal(1.0, levels[1]![0]!.GetValue<float>(), 5);
    }

    [Fact]
    public void Meter_keeps_peak_until_read_then_resets_peak_window()
    {
        var meter = new VolumeMeters.Meter(0, 0, 123);
        var now = Stopwatch.GetTimestamp();
        float[] low = [.. Enumerable.Repeat(-20f, 8)];
        float[] high = [.. Enumerable.Repeat(0f, 8)];

        meter.Update(low, low, low, now);
        meter.Update(low, high, high, now);
        meter.Update(low, low, low, now);
        var first = meter.Read(1, now);
        meter.Update(low, low, low, now);
        var second = meter.Read(1, now);

        Assert.Equal(1.0, first[0]![1]!.GetValue<float>(), 5);
        Assert.Equal(0.1, second[0]![1]!.GetValue<float>(), 5);
    }

    [Fact]
    public void Meter_Read_returns_zeroes_when_stale_or_never_updated()
    {
        var meter = new VolumeMeters.Meter(0, 0, 123);
        var none = meter.Read(1, Stopwatch.GetTimestamp());

        meter.Update([.. Enumerable.Repeat(0f, 8)], [.. Enumerable.Repeat(0f, 8)], [.. Enumerable.Repeat(0f, 8)], 1);
        var stale = meter.Read(1, Stopwatch.Frequency);

        Assert.Equal(0.0, none[0]![0]!.GetValue<float>());
        Assert.Equal(0.0, stale[0]![0]!.GetValue<float>());
        Assert.Equal(0.0, stale[0]![1]!.GetValue<float>());
        Assert.Equal(0.0, stale[0]![2]!.GetValue<float>());
    }
}

