using System.Diagnostics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// One makeup filter on one source. It draws the look with a video effect on the graphics thread, and every so often it
/// takes a small copy of the picture for the face thread to find the faces in. What comes back is drawn the next time
/// round, moved along a little for the time that has passed, so the makeup keeps up with a face that moves.
/// </summary>
/// <remarks>
/// <see cref="Render"/> and <see cref="Dispose"/> run with the graphics context entered. <see cref="Update"/> can be
/// called from any thread. Everything that can go wrong before the picture is drawn is caught and ends in the filter
/// stepping aside, so a problem here never makes the source disappear.
/// </remarks>
internal sealed unsafe class MakeupInstance : IDisposable
{
    private const string Category = "makeup";
    private const string EffectName = "streamstudio_makeup.effect";

    // How long a small copy sits on the graphics card before it is read back, so reading it doesn't make anything wait.
    private const double ReadAfter = 0.010;

    // A small copy that has waited longer than this is no use any more.
    private const double TooOld = 0.25;

    // A look at the faces older than this (the filter was off, or nothing has come back) is no use either.
    private const double Stale = 1.0;

    // How often to look for faces when none has been seen, in seconds.
    private const double IdleInterval = 0.25;

    private readonly nint _filter;
    private readonly MakeupWorker _worker;
    private readonly FaceUniforms _faceUniforms = new();
    private readonly float[] _faceFloats = new float[FaceUniforms.Floats];
    private readonly nint[] _maskParams = new nint[MaskAtlas.Pictures];
    private readonly nint[] _maskTextures = new nint[MaskAtlas.Pictures];
    private readonly bool[] _filled = new bool[MaskAtlas.Pictures];

    private MakeupSettings _settings = MakeupSettings.Neutral;
    private int _forceLook;
    private int _disposed;
    private bool _failed;

    // Graphics resources, made the first time they are needed.
    private nint _effect;
    private nint _paramLook;
    private nint _paramFaces;
    private nint _paramFrameInfo;
    private nint _paramMisc;
    private nint _texrender;
    private nint _surface;
    private int _surfaceWidth;
    private int _surfaceHeight;
    private int _maskColumns;

    // Where the faces come from.
    private MaskAtlas _reading = new();
    private int _seen;
    private FaceFrame _latest = FaceFrame.Empty;
    private bool _staged;
    private double _stagedAt;
    private int _stagedWidth;
    private int _stagedHeight;
    private int _stagedSourceWidth;
    private int _stagedSourceHeight;
    private readonly LookSchedule _schedule = new();

    // What this draw is about, worked out by Prepare.
    private int _width;
    private int _height;
    private int _tapWidth;
    private int _tapHeight;
    private int _count;
    private bool _lookDue;
    private double _now;

    public MakeupInstance(nint filter, MakeupWorker? worker = null)
    {
        _filter = filter;
        _worker = worker ?? new MakeupWorker();
    }

    /// <summary>Reads the look and the tracking settings from the filter's settings.</summary>
    public void Update(nint settings)
    {
        var look = FaceLook.ParseOrDefault(Utf8.ReadOrNull(Obs.obs_data_get_string(settings, MakeupFilterSettings.LookKey)));
        var next = new MakeupSettings(
            look,
            Obs.obs_data_get_double(settings, MakeupFilterSettings.SteadinessKey),
            Obs.obs_data_get_double(settings, MakeupFilterSettings.RateKey));

        // The masks only have to be looked for again when what they hold, or how they are drawn, has changed. The rest is
        // read from the look when the picture is drawn.
        var before = Interlocked.Exchange(ref _settings, next);
        if (before.IsNeutral != next.IsNeutral || before.Needs != next.Needs || before.Shape != next.Shape || before.MainOnly != next.MainOnly)
        {
            Volatile.Write(ref _forceLook, 1);
        }
    }

    /// <summary>Draws the source with the look on it, or, when there is nothing to do, just draws the source.</summary>
    public void Render()
    {
        var settings = Volatile.Read(ref _settings);
        bool draw;
        try
        {
            draw = Prepare(settings);
        }
        catch (Exception ex)
        {
            draw = false;
            _failed = true;
            EngineLog.Current.Error(Category, "The makeup filter hit a problem and has switched itself off.", ex);
        }

        if (!draw)
        {
            Skip();
            return;
        }

        Draw(settings);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _worker.Dispose();
        if (_effect == 0 && _texrender == 0 && _surface == 0 && _maskTextures[0] == 0)
        {
            return;
        }

        Obs.obs_enter_graphics();
        try
        {
            if (_effect != 0)
            {
                Obs.gs_effect_destroy(_effect);
                _effect = 0;
            }

            if (_texrender != 0)
            {
                Obs.gs_texrender_destroy(_texrender);
                _texrender = 0;
            }

            if (_surface != 0)
            {
                Obs.gs_stagesurface_destroy(_surface);
                _surface = 0;
            }

            DestroyMasks();
        }
        finally
        {
            Obs.obs_leave_graphics();
        }
    }

    // Works out what this draw has to do. True means draw the look (which may be nothing but the picture itself).
    private bool Prepare(MakeupSettings settings)
    {
        if (settings.IsNeutral || _failed || _worker.Failed)
        {
            Rest();
            return false;
        }

        var target = Obs.obs_filter_get_target(_filter);
        if (target == 0 || Obs.obs_filter_get_parent(_filter) == 0)
        {
            return false;
        }

        _width = (int)Obs.obs_source_get_base_width(target);
        _height = (int)Obs.obs_source_get_base_height(target);
        if (_width <= 0 || _height <= 0 || Obs.gs_get_color_space() != GsColorSpace.Srgb)
        {
            return false;
        }

        if (!MakeEffect() || !MakeTapResources())
        {
            return false;
        }

        _now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        _schedule.Picture(_now);
        ReadTap(settings);
        TakeFaces();

        var frame = _latest;
        if (frame.SourceWidth != _width || frame.SourceHeight != _height || _now - frame.CapturedAt > Stale)
        {
            frame = FaceFrame.Empty;
        }

        _count = _faceUniforms.Build(frame, _now, _faceFloats);

        if (Interlocked.Exchange(ref _forceLook, 0) != 0)
        {
            _schedule.Restart();
        }

        _lookDue = !_staged && _schedule.IsDue;
        return _count > 0 || _lookDue;
    }

    private void Draw(MakeupSettings settings)
    {
        // When this says no, libobs has already seen to the picture and logged why, so there is nothing more to do.
        if (!Obs.obs_source_process_filter_begin(_filter, GsColorFormat.Rgba, ObsAllowDirectRender.No))
        {
            return;
        }

        // From here the source has to be drawn whatever happens, or it would blink out.
        try
        {
            if (_lookDue)
            {
                TakeTap(settings);
            }

            // libobs forgets every uniform and picture the moment a technique finishes, the tap's included, so the look is set after it.
            SetUniforms(settings);
        }
        catch (Exception ex)
        {
            _failed = true;
            EngineLog.Current.Error(Category, "The makeup filter hit a problem and has switched itself off.", ex);
        }

        Obs.obs_source_process_filter_tech_end(_filter, _effect, (uint)_width, (uint)_height, "Draw");
    }

    private void SetUniforms(MakeupSettings settings)
    {
        fixed (float* look = settings.Packed)
        {
            Obs.gs_effect_set_val(_paramLook, look, (nuint)(MakeupUniforms.Floats * sizeof(float)));
        }

        fixed (float* faces = _faceFloats)
        {
            Obs.gs_effect_set_val(_paramFaces, faces, (nuint)(FaceUniforms.Floats * sizeof(float)));
        }

        var frameInfo = stackalloc float[4] { _width, _height, 1f / _width, 1f / _height };
        Obs.gs_effect_set_vec4(_paramFrameInfo, frameInfo);
        SetMisc();
        for (var i = 0; i < MaskAtlas.Pictures; i++)
        {
            Obs.gs_effect_set_texture(_maskParams[i], _maskTextures[i]);
        }
    }

    // How many faces there are, the time, and the size of the small picture: the one thing the tap's own pass reads.
    private void SetMisc()
    {
        var misc = stackalloc float[4] { _count, (float)(_now % 1000), _tapWidth, _tapHeight };
        Obs.gs_effect_set_vec4(_paramMisc, misc);
    }

    // Draws the picture, as it is before the look goes on, into the small one that the face thread is given.
    private void TakeTap(MakeupSettings settings)
    {
        _schedule.Took(_latest.Faces.Count > 0 ? settings.Interval : IdleInterval);

        Obs.gs_texrender_reset(_texrender);
        if (!Obs.gs_texrender_begin_with_color_space(_texrender, (uint)_tapWidth, (uint)_tapHeight, GsColorSpace.Srgb))
        {
            return;
        }

        Obs.gs_ortho(0f, _tapWidth, 0f, _tapHeight, -100f, 100f);
        Obs.gs_blend_state_push();
        try
        {
            SetMisc();
            Obs.gs_blend_function(GsBlendType.One, GsBlendType.Zero);
            Obs.obs_source_process_filter_tech_end(_filter, _effect, (uint)_tapWidth, (uint)_tapHeight, "Capture");
        }
        finally
        {
            Obs.gs_blend_state_pop();
            Obs.gs_texrender_end(_texrender);
        }

        Obs.gs_stage_texture(_surface, Obs.gs_texrender_get_texture(_texrender));

        _staged = true;
        _stagedAt = _now;
        _stagedWidth = _tapWidth;
        _stagedHeight = _tapHeight;
        _stagedSourceWidth = _width;
        _stagedSourceHeight = _height;
    }

    // Reads back the small picture drawn a moment ago, once the graphics card is done with it, and hands it to the face
    // thread if that has finished the last one.
    private void ReadTap(MakeupSettings settings)
    {
        if (!_staged)
        {
            return;
        }

        var age = _now - _stagedAt;
        if (age > TooOld)
        {
            _staged = false;
            return;
        }

        if (age < ReadAfter || _worker.Busy)
        {
            return;
        }

        byte* data;
        uint lineSize;
        if (!Obs.gs_stagesurface_map(_surface, &data, &lineSize))
        {
            _staged = false;
            return;
        }

        try
        {
            var input = _worker.Input;
            input.Begin(_stagedWidth, _stagedHeight);
            var rowBytes = _stagedWidth * 4;
            fixed (byte* pixels = input.Pixels)
            {
                for (var y = 0; y < _stagedHeight; y++)
                {
                    Buffer.MemoryCopy(data + (long)y * lineSize, pixels + (long)y * rowBytes, rowBytes, rowBytes);
                }
            }
        }
        finally
        {
            Obs.gs_stagesurface_unmap(_surface);
        }

        _staged = false;
        _worker.Submit(settings, _stagedAt, _stagedSourceWidth, _stagedSourceHeight);
    }

    // Picks up the newest look from the face thread, and puts its masks on the graphics card.
    private void TakeFaces()
    {
        var fresh = _worker.Handoff.Take(ref _seen, ref _reading, out var frame);
        _latest = frame;
        if (fresh)
        {
            UploadMasks(frame.Planes);
        }
    }

    // Only the mask pictures somebody reads are sent, and one that was read until now is sent once more, empty.
    private void UploadMasks(MaskPlanes planes)
    {
        if (!MakeMasks(_reading.Columns))
        {
            return;
        }

        for (var i = 0; i < MaskAtlas.Pictures; i++)
        {
            var used = (((int)planes >> (i * 4)) & 0xF) != 0;
            if (!used && !_filled[i])
            {
                continue;
            }

            fixed (byte* pixels = _reading.Picture(i))
            {
                Obs.gs_texture_set_image(_maskTextures[i], pixels, (uint)_reading.LineSize, false);
            }

            _filled[i] = used;
        }
    }

    // Forgets what a look that has been switched off left behind, so a new one starts clean.
    private void Rest()
    {
        _latest = FaceFrame.Empty;
        _faceUniforms.Reset();
        _staged = false;
    }

    // When something is wrong, or there's nothing to draw, the source is drawn as it is.
    private void Skip()
    {
        // libobs would crash on a filter that has no source to draw.
        if (Obs.obs_filter_get_target(_filter) == 0 || Obs.obs_filter_get_parent(_filter) == 0)
        {
            return;
        }

        Obs.obs_source_skip_video_filter(_filter);
    }

    private bool MakeEffect()
    {
        if (_effect != 0)
        {
            return true;
        }

        if (_failed)
        {
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        nint error = 0;
        var effect = Obs.gs_effect_create(MakeupEffect.Source, EffectName, &error);
        if (effect == 0)
        {
            Fail($"The video effect didn't compile: {Utf8.Read(error)}");
            if (error != 0)
            {
                Obs.bfree(error);
            }

            return false;
        }

        if (error != 0)
        {
            EngineLog.Current.Warn(Category, $"The video effect compiled with a warning: {Utf8.Read(error)}");
            Obs.bfree(error);
        }

        _paramLook = Obs.gs_effect_get_param_by_name(effect, "look");
        _paramFaces = Obs.gs_effect_get_param_by_name(effect, "faces");
        _paramFrameInfo = Obs.gs_effect_get_param_by_name(effect, "frameInfo");
        _paramMisc = Obs.gs_effect_get_param_by_name(effect, "misc");
        var missing = _paramLook == 0 || _paramFaces == 0 || _paramFrameInfo == 0 || _paramMisc == 0;
        for (var i = 0; i < MaskAtlas.Pictures; i++)
        {
            _maskParams[i] = Obs.gs_effect_get_param_by_name(effect, "mask" + (char)('A' + i));
            missing |= _maskParams[i] == 0;
        }

        if (missing)
        {
            Obs.gs_effect_destroy(effect);
            Fail("The video effect compiled but is missing something it needs.");
            return false;
        }

        _effect = effect;
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        EngineLog.Current.Info(Category, $"The video effect compiled in {milliseconds:0} ms.");

        // The masks start out empty, so the effect never reads whatever the graphics card had lying about.
        Array.Fill(_filled, true);
        UploadMasks(MaskPlanes.None);
        return _maskTextures[0] != 0;
    }

    private bool MakeTapResources()
    {
        TapSize(_width, _height, out _tapWidth, out _tapHeight);
        if (_texrender == 0)
        {
            _texrender = Obs.gs_texrender_create(GsColorFormat.Rgba, GsZStencilFormat.None);
            if (_texrender == 0)
            {
                Fail("The makeup filter couldn't make the picture it looks for faces in.");
                return false;
            }
        }

        if (_surface == 0 || _surfaceWidth != _tapWidth || _surfaceHeight != _tapHeight)
        {
            if (_surface != 0)
            {
                Obs.gs_stagesurface_destroy(_surface);
            }

            // A small copy that was waiting for the old one is gone with it.
            _staged = false;
            _surfaceWidth = _tapWidth;
            _surfaceHeight = _tapHeight;
            _surface = Obs.gs_stagesurface_create((uint)_tapWidth, (uint)_tapHeight, GsColorFormat.Rgba);
            if (_surface == 0)
            {
                Fail("The makeup filter couldn't make the picture it reads the faces from.");
                return false;
            }
        }

        return true;
    }

    private bool MakeMasks(int columns)
    {
        if (_maskTextures[0] != 0 && _maskColumns == columns)
        {
            return true;
        }

        DestroyMasks();
        var size = (uint)(columns * _reading.CellSize);
        for (var i = 0; i < MaskAtlas.Pictures; i++)
        {
            _maskTextures[i] = Obs.gs_texture_create(size, size, GsColorFormat.Rgba, 1, null, ObsConst.GsDynamic);
            if (_maskTextures[i] == 0)
            {
                DestroyMasks();
                Fail("The makeup filter couldn't make the pictures its masks go in.");
                return false;
            }
        }

        _maskColumns = columns;

        // Everything is sent once, whether or not it is used, because what the card holds is not known yet.
        Array.Fill(_filled, true);
        return true;
    }

    private void DestroyMasks()
    {
        for (var i = 0; i < _maskTextures.Length; i++)
        {
            if (_maskTextures[i] != 0)
            {
                Obs.gs_texture_destroy(_maskTextures[i]);
                _maskTextures[i] = 0;
            }
        }

        _maskColumns = 0;
    }

    private void Fail(string message)
    {
        _failed = true;
        EngineLog.Current.Error(Category, message);
    }

    // The small picture is the whole picture made smaller to fit TapLimit pixels, but never smaller than two by two.
    private static void TapSize(int width, int height, out int tapWidth, out int tapHeight)
    {
        var longest = Math.Max(width, height);
        var scale = longest > MakeupWorker.TapLimit ? (double)MakeupWorker.TapLimit / longest : 1.0;
        tapWidth = Math.Clamp((int)Math.Round(width * scale), 2, MakeupWorker.TapLimit);
        tapHeight = Math.Clamp((int)Math.Round(height * scale), 2, MakeupWorker.TapLimit);
    }
}
