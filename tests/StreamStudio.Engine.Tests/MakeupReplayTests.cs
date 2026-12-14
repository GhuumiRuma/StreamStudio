using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// Plays a recorded camera video through the face thread and the per-picture placement the way the filter runs them (a
/// picture drawn 60 times a second, looks taken as the schedule allows and handed back a little later), and measures how
/// far the drawn makeup strays from the face in each picture shown. Opt-in: it needs a video of a face, which stays on the
/// PC that recorded it.
/// </summary>
public sealed class MakeupReplayTests(ITestOutputHelper output)
{
    private const string VideoVariable = "STREAMSTUDIO_REPLAY_VIDEO";
    private const string FfmpegVariable = "STREAMSTUDIO_REPLAY_FFMPEG";
    private const string LabelVariable = "STREAMSTUDIO_REPLAY_LABEL";

    private const int TapWidth = 960;
    private const int TapHeight = 540;
    private const int SourceWidth = 1920;
    private const int SourceHeight = 1080;
    private const int FrameBytes = TapWidth * TapHeight * 4;
    private const double FramesPerSecond = 30;
    private const double DrawsPerSecond = 60;
    private const double Start = 1;

    // How long the face thread takes over a look once it has the picture: about this, with every feature on, on a PC
    // with 16 cores. Each draw (a sixtieth of a second) it is late by puts the makeup a draw further behind the face.
    private static readonly double s_lookTime = double.Parse(Environment.GetEnvironmentVariable("STREAMSTUDIO_REPLAY_LOOKTIME") ?? "0.025", CultureInfo.InvariantCulture);

    // Draws either side that count as the slow part of the error; what is left is the shake.
    private const int Window = 4;

    private static readonly (string Name, int[] Points)[] s_groups =
    [
        ("eyes", [33, 263, 133, 362, 159, 386, 145, 374]),
        ("brows", [105, 334, 70, 300]),
        ("lips", [61, 291, 0, 17]),
        ("nose", [1, 168]),
        ("outline", [234, 454, 152, 10, 172, 397]),
    ];

    private static readonly (string Name, float Below)[] s_speeds = [("still", 0.15f), ("slow", 0.6f), ("fast", float.MaxValue)];

    // As the filter does unless told not to: the picture held back one, shown with the look worked out from it.
    private static readonly bool s_delay = Environment.GetEnvironmentVariable("STREAMSTUDIO_REPLAY_HOLDBACK") != "0";

    [Fact]
    public void Replay_a_recorded_face_and_measure_how_far_the_makeup_strays()
    {
        var video = Environment.GetEnvironmentVariable(VideoVariable);
        var ffmpeg = Environment.GetEnvironmentVariable(FfmpegVariable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(video) && File.Exists(video), $"Set {VideoVariable} to a recorded face video.");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(ffmpeg) && File.Exists(ffmpeg), $"Set {FfmpegVariable} to ffmpeg.exe.");

        using var models = FaceModels.Load();
        var truthPath = Path.ChangeExtension(video, ".truth.bin");
        if (!File.Exists(truthPath))
        {
            MakeTruth(video, ffmpeg, models, truthPath);
        }

        var truth = Smooth(ReadTruth(truthPath));
        var samples = Run(video, ffmpeg, models, truth, out var looks, out var analysing);
        var report = Report(samples, looks, analysing);
        output.WriteLine(report);
        var label = Environment.GetEnvironmentVariable(LabelVariable) ?? "run";
        File.WriteAllText(Path.ChangeExtension(video, $".results.{label}.txt"), $"== {label} {DateTime.Now:HH:mm:ss}\n{report}\n");
    }

    [Fact]
    public void Profile_the_face_thread()
    {
        var video = Environment.GetEnvironmentVariable(VideoVariable);
        var ffmpeg = Environment.GetEnvironmentVariable(FfmpegVariable);
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_REPLAY_PROFILE") == "1" && File.Exists(video) && File.Exists(ffmpeg), "Set STREAMSTUDIO_REPLAY_PROFILE=1 and the replay variables.");

        using var models = FaceModels.Load();
        var truth = ReadTruth(Path.ChangeExtension(video, ".truth.bin"));
        var landmarker = new OrtFaceLandmarker(models.Landmarker);
        var tap = new TapImage(MakeupWorker.TapLimit, MakeupWorker.TapLimit);
        var raw = new float[FaceLandmarkLayout.Length];
        var all = new FaceLook();
        foreach (var feature in FaceLookSchema.Features)
        {
            all.SetOn(feature.Key, true);
        }

        var full = new MakeupSettings(all, 0.5, 30);
        var masks = new FaceMasks();
        var atlas = new MaskAtlas();
        double model = 0, build = 0, write = 0, skin = 0;
        var n = 0;
        var k = 0;
        foreach (var pixels in Frames(video, ffmpeg))
        {
            if (k++ < 100 || truth[k - 1] is not { } points)
            {
                continue;
            }

            if (n == 300)
            {
                break;
            }

            tap.Begin(TapWidth, TapHeight);
            pixels.CopyTo(tap.Pixels, 0);
            var t0 = Stopwatch.GetTimestamp();
            landmarker.Landmarks(tap, FaceGeometry.NextRoi(points), raw);
            var t1 = Stopwatch.GetTimestamp();
            var cell = FaceCell.Around(points);
            masks.Build(points, cell, full.Needs, full.Shape);
            var t2 = Stopwatch.GetTimestamp();
            atlas.Clear();
            atlas.Write(0, masks, full.Needs);
            var t3 = Stopwatch.GetTimestamp();
            SkinColour.Estimate(masks, tap, out _, out _);
            var t4 = Stopwatch.GetTimestamp();
            model += t1 - t0;
            build += t2 - t1;
            write += t3 - t2;
            skin += t4 - t3;
            n++;
        }

        var ms = 1000.0 / Stopwatch.Frequency / n;
        var parts = new StringBuilder();
        foreach (var (name, needs) in (ReadOnlySpan<(string, MaskPlanes)>)[
            ("skin", MaskPlanes.Skin),
            ("eyesA", MaskPlanes.EyeWhites | MaskPlanes.EyeZone | MaskPlanes.UnderEye | MaskPlanes.InnerCorner | MaskPlanes.OuterCorner),
            ("shadow", MaskPlanes.Lid | MaskPlanes.Crease),
            ("liner", MaskPlanes.Liner),
            ("lashes", MaskPlanes.Lashes),
            ("lower", MaskPlanes.LowerLashes | MaskPlanes.Waterline),
            ("brows", MaskPlanes.Brows | MaskPlanes.BrowSide),
            ("mouth", MaskPlanes.Lips | MaskPlanes.Teeth | MaskPlanes.LipLiner | MaskPlanes.LipGloss | MaskPlanes.LipFull),
            ("cheeks", MaskPlanes.Blush | MaskPlanes.Contour | MaskPlanes.Highlight)])
        {
            var points = truth.First(t => t is not null)!;
            var cell = FaceCell.Around(points);
            var t0 = Stopwatch.GetTimestamp();
            for (var i = 0; i < 50; i++)
            {
                masks.Build(points, cell, needs, full.Shape);
            }

            parts.Append(CultureInfo.InvariantCulture, $" {name} {Stopwatch.GetElapsedTime(t0).TotalMilliseconds / 50:0.0}");
        }

        var line = string.Create(CultureInfo.InvariantCulture, $"{n} looks: model {model * ms:0.0} ms, masks {build * ms:0.0} ms, atlas {write * ms:0.0} ms, skin {skin * ms:0.0} ms, cores {Environment.ProcessorCount}; parts (with skin where cut):{parts}");
        output.WriteLine(line);
        File.WriteAllText(Path.ChangeExtension(video, ".profile.txt"), line);
    }

    [Fact]
    public void Draw_the_masks_of_one_picture()
    {
        var video = Environment.GetEnvironmentVariable(VideoVariable);
        var at = Environment.GetEnvironmentVariable("STREAMSTUDIO_REPLAY_DUMP");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(at) && File.Exists(video), "Set STREAMSTUDIO_REPLAY_DUMP to a picture number and the replay variables.");

        var truth = ReadTruth(Path.ChangeExtension(video, ".truth.bin"));
        var points = truth[int.Parse(at, CultureInfo.InvariantCulture)]!;
        var look = new FaceLook();
        foreach (var feature in FaceLookSchema.Features)
        {
            look.SetOn(feature.Key, true);
        }

        var settings = new MakeupSettings(look, 0.5, 30);
        var masks = new FaceMasks();
        Assert.True(masks.Build(points, FaceCell.Around(points), settings.Needs, settings.Shape));
        foreach (var plane in (ReadOnlySpan<MaskPlanes>)[MaskPlanes.Lid, MaskPlanes.Crease, MaskPlanes.Brows, MaskPlanes.BrowSide, MaskPlanes.Liner, MaskPlanes.Skin])
        {
            var values = masks.Plane(plane);
            var bytes = new byte[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                bytes[i] = (byte)Math.Clamp((int)(values[i] * 255f), 0, 255);
            }

            var header = Encoding.ASCII.GetBytes($"P5\n{masks.Size} {masks.Size}\n255\n");
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(video)!, $"mask-{plane}.pgm"), [.. header, .. bytes]);
        }
    }

    // The model's own answer for every picture, followed from one to the next as the tracker does.
    private static void MakeTruth(string video, string ffmpeg, FaceModels models, string path)
    {
        var detector = new OrtFaceDetector(models.Detector);
        var landmarker = new OrtFaceLandmarker(models.Landmarker);
        var tap = new TapImage(MakeupWorker.TapLimit, MakeupWorker.TapLimit);
        var raw = new float[FaceLandmarkLayout.Length];
        FaceRoi? roi = null;
        using var writer = new BinaryWriter(File.Create(path));
        foreach (var pixels in Frames(video, ffmpeg))
        {
            tap.Begin(TapWidth, TapHeight);
            pixels.CopyTo(tap.Pixels, 0);
            var presence = roi is { } r ? landmarker.Landmarks(tap, r, raw) : 0f;
            if (presence < 0.5f)
            {
                var found = detector.Detect(tap);
                if (found.Count > 0)
                {
                    var best = found.MaxBy(f => f.Box.Area)!;
                    presence = landmarker.Landmarks(tap, FaceGeometry.RoiFrom(best), raw);
                }
            }

            roi = presence >= 0.5f ? FaceGeometry.NextRoi(raw) : null;
            writer.Write(presence);
            foreach (var value in raw)
            {
                writer.Write(value);
            }
        }
    }

    private static List<float[]?> ReadTruth(string path)
    {
        var frames = new List<float[]?>();
        using var reader = new BinaryReader(File.OpenRead(path));
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var presence = reader.ReadSingle();
            var raw = new float[FaceLandmarkLayout.Length];
            for (var i = 0; i < raw.Length; i++)
            {
                raw[i] = reader.ReadSingle();
            }

            frames.Add(presence >= 0.5f ? raw : null);
        }

        return frames;
    }

    // Where the face really was in each picture: the model's answers averaged over the pictures either side, which keeps
    // real movement and takes out the model's wobble.
    private static List<float[]?> Smooth(List<float[]?> raw)
    {
        double[] weights = [0.054, 0.244, 0.403, 0.244, 0.054];
        var smooth = new List<float[]?>(raw.Count);
        for (var k = 0; k < raw.Count; k++)
        {
            if (raw[k] is null || k < 2 || k + 2 >= raw.Count)
            {
                smooth.Add(null);
                continue;
            }

            var sum = new double[FaceLandmarkLayout.Length];
            var total = 0d;
            for (var d = -2; d <= 2; d++)
            {
                if (raw[k + d] is not { } frame)
                {
                    continue;
                }

                var w = weights[d + 2];
                total += w;
                for (var i = 0; i < sum.Length; i++)
                {
                    sum[i] += w * frame[i];
                }
            }

            smooth.Add(sum.Select(v => (float)(v / total)).ToArray());
        }

        return smooth;
    }

    private readonly record struct Sample(int Draw, int Picture, Vector2[] Error, float Speed);

    private sealed record Look(FaceFrame Frame, double Ready, float[] Points);

    private static List<Sample> Run(string video, string ffmpeg, FaceModels models, List<float[]?> truth, out int looks, out double analysing)
    {
        var look = new FaceLook();
        foreach (var feature in FaceLookSchema.Features)
        {
            look.SetOn(feature.Key, true);
        }

        var settings = new MakeupSettings(look, MakeupSettings.DefaultSteadiness, MakeupSettings.DefaultRate);
        var analyser = new FaceAnalyser(new OrtFaceDetector(models.Detector), new OrtFaceLandmarker(models.Landmarker));
        var tracker = (FaceTracker)typeof(FaceAnalyser).GetField("_tracker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(analyser)!;
        var atlas = new MaskAtlas();
        var uniforms = new FaceUniforms();
        var floats = new float[FaceUniforms.Floats];
        var schedule = new LookSchedule();
        var tap = new TapImage(MakeupWorker.TapLimit, MakeupWorker.TapLimit);

        const int Keep = 32;
        var ring = new byte[Keep][];
        var pictures = Frames(video, ffmpeg).GetEnumerator();
        var decoded = 0;

        var samples = new List<Sample>();
        var latest = new Look(FaceFrame.Empty, 0, []);
        var pending = new List<Look>();
        var staged = false;
        var stagedAt = 0d;
        var stagedPicture = 0;
        var busyUntil = 0d;
        var lastPicture = -1;
        var pictureAt = 0d;
        var arrivals = new List<double>();
        looks = 0;
        analysing = 0;
        for (var draw = 0; ; draw++)
        {
            var now = Start + draw / DrawsPerSecond;
            var picture = (int)Math.Floor((now - Start) * FramesPerSecond + 1e-9);
            while (decoded <= picture)
            {
                if (!pictures.MoveNext())
                {
                    return samples;
                }

                ring[decoded % Keep] = pictures.Current;
                decoded++;
            }

            var fresh = picture != lastPicture;
            lastPicture = picture;
            if (fresh)
            {
                pictureAt = now;
                schedule.Picture(now);

                // The newest look that has come back by now, as the hand-off between the threads keeps it.
                var ready = pending.FindLastIndex(p => p.Ready <= now);
                if (ready >= 0)
                {
                    latest = pending[ready];
                    pending.RemoveRange(0, ready + 1);
                }
            }

            if (staged)
            {
                var age = now - stagedAt;
                if (age > 0.25)
                {
                    staged = false;
                }
                else if (age >= 0.010 && now >= busyUntil)
                {
                    tap.Begin(TapWidth, TapHeight);
                    ring[stagedPicture % Keep].CopyTo(tap.Pixels, 0);
                    var started = Stopwatch.GetTimestamp();
                    var frame = analyser.Analyse(tap, stagedAt, SourceWidth, SourceHeight, settings, atlas);
                    analysing += Stopwatch.GetElapsedTime(started).TotalSeconds;
                    looks++;
                    var points = frame.Faces.Count == 0 ? [] : (float[])tracker.Faces[0].Points.Clone();
                    var ready = now + s_lookTime;
                    pending.Add(new Look(frame, ready, points));
                    busyUntil = ready;
                    schedule.Took(frame.Faces.Count > 0 ? settings.Interval : 0.25);
                    staged = false;
                }
            }

            var shown = latest.Frame;
            if (now - shown.CapturedAt > 1.0)
            {
                shown = FaceFrame.Empty;
            }

            // Held back a picture, the picture shown is the one before, at the time it first came.
            var displayed = s_delay ? picture - 1 : picture;
            if (fresh)
            {
                arrivals.Add(now);
            }

            var clock = s_delay ? (displayed >= 0 ? arrivals[displayed] : now) : pictureAt;
            var count = uniforms.Build(shown, clock, floats);
            if (count == 1 && shown.Faces.Count == 1 && latest.Points.Length > 0 && truth.Count > displayed + 1 && displayed > 0
                && truth[displayed] is { } real && truth[displayed - 1] is { } before && truth[displayed + 1] is { } after)
            {
                samples.Add(Measure(draw, displayed, shown.Faces[0].Cell, latest.Points, floats, real, before, after));
            }

            if (fresh && schedule.ShouldCapture(staged, now < busyUntil))
            {
                staged = true;
                stagedAt = now;
                stagedPicture = picture;
            }
        }
    }

    // Where the masks put each probe point on screen this draw, against where it really is in the picture shown.
    private static Sample Measure(int draw, int picture, FaceCell cell, float[] points, float[] rows, float[] real, float[] before, float[] after)
    {
        var width = FaceGeometry.Width(real);
        var probes = s_groups.SelectMany(g => g.Points).ToArray();
        var errors = new Vector2[probes.Length];
        var (a, b, c, d) = (rows[0], rows[1], rows[4], rows[5]);
        var det = a * d - b * c;
        for (var n = 0; n < probes.Length; n++)
        {
            var p = probes[n];
            var inCell = cell.Align(points[p * 3], points[p * 3 + 1]);
            var u = inCell.X / cell.Width + 0.5f - rows[2];
            var v = inCell.Y / cell.Height + 0.5f - rows[6];
            var drawn = new Vector2((d * u - b * v) / det, (a * v - c * u) / det) / 2f;
            errors[n] = (drawn - new Vector2(real[p * 3], real[p * 3 + 1])) / width;
        }

        var middle = Middle(after) - Middle(before);
        var speed = middle.Length() * (float)FramesPerSecond / 2f / width;
        return new Sample(draw, picture, errors, speed);
    }

    private static Vector2 Middle(float[] points)
    {
        var sum = Vector2.Zero;
        foreach (var p in s_groups.SelectMany(g => g.Points))
        {
            sum += new Vector2(points[p * 3], points[p * 3 + 1]);
        }

        return sum / s_groups.Sum(g => g.Points.Length);
    }

    private static string Report(List<Sample> samples, int looks, double analysing)
    {
        var probes = s_groups.SelectMany(g => g.Points).Count();

        // The slow part of each error is its average over the draws either side, within an unbroken run of draws.
        var slow = new Vector2[samples.Count][];
        for (var s = 0; s < samples.Count; s++)
        {
            slow[s] = new Vector2[probes];
            for (var n = 0; n < probes; n++)
            {
                var sum = Vector2.Zero;
                var count = 0;
                for (var o = -Window; o <= Window; o++)
                {
                    var t = s + o;
                    if (t >= 0 && t < samples.Count && samples[t].Draw - samples[s].Draw == o)
                    {
                        sum += samples[t].Error[n];
                        count++;
                    }
                }

                slow[s][n] = sum / count;
            }
        }

        var text = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;
        text.AppendLine(culture, $"{samples.Count} draws measured, {looks} looks, {1000 * analysing / Math.Max(looks, 1):0.0} ms a look. Thousandths of the face's width, root mean square.");
        text.AppendLine("speed   group      shake   lag  total  step");
        foreach (var (speedName, below) in s_speeds)
        {
            var low = speedName == "still" ? 0f : s_speeds[Array.FindIndex(s_speeds, x => x.Name == speedName) - 1].Below;
            var chosen = Enumerable.Range(0, samples.Count).Where(s => samples[s].Speed >= low && samples[s].Speed < below).ToArray();
            var offset = 0;
            foreach (var (name, points) in s_groups.Append(("all", s_groups.SelectMany(g => g.Points).ToArray())))
            {
                var indices = name == "all" ? Enumerable.Range(0, probes).ToArray() : Enumerable.Range(offset, points.Length).ToArray();
                if (name != "all")
                {
                    offset += points.Length;
                }

                double shake = 0, lag = 0, total = 0, step = 0;
                var n = 0;
                var steps = 0;
                foreach (var s in chosen)
                {
                    foreach (var i in indices)
                    {
                        var e = samples[s].Error[i];
                        shake += (e - slow[s][i]).LengthSquared();
                        lag += slow[s][i].LengthSquared();
                        total += e.LengthSquared();
                        n++;
                        if (s > 0 && samples[s - 1].Draw == samples[s].Draw - 1)
                        {
                            step += (e - samples[s - 1].Error[i]).LengthSquared();
                            steps++;
                        }
                    }
                }

                if (n == 0)
                {
                    continue;
                }

                text.AppendLine(culture, $"{speedName,-7} {name,-8} {1000 * Math.Sqrt(shake / n),7:0.0} {1000 * Math.Sqrt(lag / n),5:0.0} {1000 * Math.Sqrt(total / n),6:0.0} {1000 * Math.Sqrt(step / Math.Max(steps, 1)),5:0.0}  ({chosen.Length} draws)");
            }
        }

        return text.ToString();
    }

    // Each picture of the video, made as small as the filter makes it, as RGBA bytes.
    private static IEnumerable<byte[]> Frames(string video, string ffmpeg)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in (string[])["-v", "error", "-i", video, "-vf", $"scale={TapWidth}:{TapHeight}:flags=area", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1"])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var stream = process.StandardOutput.BaseStream;
        try
        {
            while (true)
            {
                var frame = new byte[FrameBytes];
                var read = 0;
                while (read < FrameBytes)
                {
                    var got = stream.Read(frame, read, FrameBytes - read);
                    if (got == 0)
                    {
                        yield break;
                    }

                    read += got;
                }

                yield return frame;
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }
}
