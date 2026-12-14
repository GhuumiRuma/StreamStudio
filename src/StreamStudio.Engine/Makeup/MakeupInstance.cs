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

    // A picture of what is in front of the face that is older than this has been left behind by a hand that has moved on.
    private const double CoverStale = 1.0;

    // A gap between pictures longer than this means the camera stopped, or wasn't drawn because its scene was hidden.
    private const double Pause = 0.5;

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
    private nint _paramOccluder;
    private nint _occTexture;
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

    // What is in front of the face: the newest picture of it, when it was taken, and whether anything of it is on the card.
    private readonly byte[] _occBuffer = new byte[OcclusionMap.Size * OcclusionMap.Size];
    private int _occSeen;
    private double _occAt;
    private bool _occShown;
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

    // A camera hands over its pictures at its own pace, often half as often as they are drawn, and each is drawn until the
    // next comes. Counting them (libobs passes each new one to the filter just before it is drawn) lets the look change only
    // with the picture: placed where the face is in the picture shown, never moved on over a picture that stays still, and
    // never looked at twice. A source that doesn't hand over pictures counts every draw as a new picture.
    private int _pictures;
    private int _picturesSeen;
    private bool _ownPictures;
    private double _pictureAt;

    // Holding back: the two newest pictures kept on the card, which of them is the newest, how many have been kept since
    // holding back began, when the newest and the one before it came, and what this draw keeps and shows (-1 for none).
    private readonly nint[] _held = new nint[2];
    private int _heldNewest = -1;
    private int _heldCount;
    private double _heldNewestAt;
    private double _heldOlderAt;
    private int _heldWidth;
    private int _heldHeight;
    private int _keepSlot = -1;
    private int _showSlot = -1;
    private nint _paramImage;

    // How many pictures a second the camera sends (0 until counted), the count under way, and what the microphones were last told.
    private double _cameraRate;
    private double _rateFrom;
    private int _rateCount;
    private int _reportedMilliseconds;
    private string? _camera;

    // Speech this far out of step with the lips can't be noticed, so smaller changes in the camera's pace are let be.
    private const int ReTimeMilliseconds = 8;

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
            Obs.obs_data_get_double(settings, MakeupFilterSettings.RateKey),
            Obs.obs_data_get_bool(settings, MakeupFilterSettings.HoldBackKey));

        // The masks only have to be looked for again when what they hold, or how they are drawn, has changed. The rest is
        // read from the look when the picture is drawn.
        var before = Interlocked.Exchange(ref _settings, next);
        if (before.IsNeutral != next.IsNeutral || before.Needs != next.Needs || before.Shape != next.Shape || before.MainOnly != next.MainOnly)
        {
            Volatile.Write(ref _forceLook, 1);
        }
    }

    /// <summary>Notes that the source has a new picture to show, which libobs says just before it is drawn.</summary>
    public void NewPicture()
    {
        Volatile.Write(ref _ownPictures, true);
        Interlocked.Increment(ref _pictures);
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
            ForgetHeld();
            ReportHold(false);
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

        HoldBackAudio.Report(this, "", 0);
        _worker.Dispose();
        if (_effect == 0 && _texrender == 0 && _surface == 0 && _maskTextures[0] == 0 && _occTexture == 0 && _held[0] == 0 && _held[1] == 0)
        {
            return;
        }

        Obs.obs_enter_graphics();
        try
        {
            for (var i = 0; i < _held.Length; i++)
            {
                if (_held[i] != 0)
                {
                    Obs.gs_texrender_destroy(_held[i]);
                    _held[i] = 0;
                }
            }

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

            if (_occTexture != 0)
            {
                Obs.gs_texture_destroy(_occTexture);
                _occTexture = 0;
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
        var pictures = Volatile.Read(ref _pictures);
        var fresh = !Volatile.Read(ref _ownPictures) || pictures != _picturesSeen;
        var paused = fresh && _now - _pictureAt > Pause;
        if (fresh)
        {
            CountPicture();
            _picturesSeen = pictures;
            _pictureAt = _now;
            _schedule.Picture(_now);
            TakeFaces();
        }

        ReadTap(settings);

        // Held back, every draw shows the picture before the newest, so the delay never changes while the filter is on.
        // After a pause the held pictures are from before it, so the first new one is shown straight away instead.
        var holdBack = settings.HoldBack && Volatile.Read(ref _ownPictures);
        if (!holdBack || paused || _heldWidth != _width || _heldHeight != _height)
        {
            ForgetHeld();
            _heldWidth = _width;
            _heldHeight = _height;
        }

        _keepSlot = holdBack && fresh ? (_heldNewest < 0 ? 0 : 1 - _heldNewest) : -1;
        _showSlot = !holdBack ? -1
            : fresh ? (_heldCount >= 1 ? _heldNewest : -1)
            : (_heldCount >= 2 ? 1 - _heldNewest : -1);

        // The look comes back before the next picture does, so a picture held back is usually shown with the look worked
        // out from it, placed for the moment it came.
        var shownAt = _showSlot < 0 ? _pictureAt : fresh ? _heldNewestAt : _heldOlderAt;

        var frame = _latest;
        if (frame.SourceWidth != _width || frame.SourceHeight != _height || _now - frame.CapturedAt > Stale)
        {
            frame = FaceFrame.Empty;
        }

        _count = _faceUniforms.Build(frame, shownAt, _faceFloats);

        if (Interlocked.Exchange(ref _forceLook, 0) != 0)
        {
            _schedule.Restart();
        }

        _lookDue = fresh && _schedule.ShouldCapture(_staged, _worker.Busy);
        ReportHold(holdBack);
        return holdBack || _count > 0 || _lookDue;
    }

    // Tells the microphones how long the camera is held back: one of its pictures. A webcam's pace drifts with the light, and
    // a few milliseconds either way can't be heard, so they are only re-timed when the pace has really changed.
    private void ReportHold(bool holdBack)
    {
        var milliseconds = holdBack && _cameraRate > 0 ? (int)Math.Round(1000 / _cameraRate) : 0;
        if (milliseconds != 0 && _reportedMilliseconds != 0 && Math.Abs(milliseconds - _reportedMilliseconds) <= ReTimeMilliseconds)
        {
            milliseconds = _reportedMilliseconds;
        }

        if (milliseconds != 0 && _camera is null)
        {
            _camera = Utf8.ReadOrNull(Obs.obs_source_get_uuid(Obs.obs_filter_get_parent(_filter)));
        }

        _reportedMilliseconds = milliseconds;
        HoldBackAudio.Report(this, _camera ?? "", milliseconds * 1_000_000L);
    }

    // How many pictures a second the camera sends, counted over a couple of seconds at a time and averaged.
    private void CountPicture()
    {
        if (_rateFrom <= 0 || _now - _pictureAt > Pause)
        {
            _rateFrom = _now;
            _rateCount = 0;
            return;
        }

        _rateCount++;
        var span = _now - _rateFrom;
        if (span < 2)
        {
            return;
        }

        var measured = _rateCount / span;
        _cameraRate = _cameraRate > 0 ? _cameraRate + 0.3 * (measured - _cameraRate) : measured;
        _rateFrom = _now;
        _rateCount = 0;
    }

    private void Draw(MakeupSettings settings)
    {
        // When this says no, libobs has already seen to the picture and logged why, so there is nothing more to do.
        if (!Obs.obs_source_process_filter_begin(_filter, GsColorFormat.Rgba, ObsAllowDirectRender.No))
        {
            return;
        }

        // From here the source has to be drawn whatever happens, or it would blink out.
        nint held = 0;
        try
        {
            if (_lookDue)
            {
                TakeTap();
            }

            held = _showSlot >= 0 && _held[_showSlot] != 0 ? Obs.gs_texrender_get_texture(_held[_showSlot]) : 0;
            if (_keepSlot >= 0)
            {
                KeepPicture(_keepSlot);
            }

            // libobs forgets every uniform and picture the moment a technique finishes, the tap's included, so the look is set after it.
            SetUniforms(settings);
        }
        catch (Exception ex)
        {
            _failed = true;
            EngineLog.Current.Error(Category, "The makeup filter hit a problem and has switched itself off.", ex);
        }

        if (held != 0)
        {
            DrawHeld(held);
        }
        else
        {
            Obs.obs_source_process_filter_tech_end(_filter, _effect, (uint)_width, (uint)_height, "Draw");
        }
    }

    // Copies the source's newest picture, as it is, into one of the two kept, and notes when it came.
    private void KeepPicture(int slot)
    {
        if (_held[slot] == 0)
        {
            _held[slot] = Obs.gs_texrender_create(GsColorFormat.Rgba, GsZStencilFormat.None);
            if (_held[slot] == 0)
            {
                return;
            }
        }

        Obs.gs_texrender_reset(_held[slot]);
        if (!Obs.gs_texrender_begin_with_color_space(_held[slot], (uint)_width, (uint)_height, GsColorSpace.Srgb))
        {
            return;
        }

        Obs.gs_ortho(0f, _width, 0f, _height, -100f, 100f);
        Obs.gs_blend_state_push();
        try
        {
            Obs.gs_blend_function(GsBlendType.One, GsBlendType.Zero);
            Obs.obs_source_process_filter_tech_end(_filter, _effect, (uint)_width, (uint)_height, "Hold");
        }
        finally
        {
            Obs.gs_blend_state_pop();
            Obs.gs_texrender_end(_held[slot]);
        }

        _heldOlderAt = _heldNewestAt;
        _heldNewestAt = _pictureAt;
        _heldNewest = slot;
        _heldCount++;
    }

    // Draws a kept picture with the look on it, the way libobs draws a filter's own picture.
    private void DrawHeld(nint texture)
    {
        var linear = Obs.gs_set_linear_srgb(false);
        var framebuffer = Obs.gs_framebuffer_srgb_enabled();
        Obs.gs_enable_framebuffer_srgb(false);
        try
        {
            Obs.gs_effect_set_texture(_paramImage, texture);
            while (Obs.gs_effect_loop(_effect, "Draw"))
            {
                Obs.gs_draw_sprite(texture, 0, (uint)_width, (uint)_height);
            }
        }
        finally
        {
            Obs.gs_enable_framebuffer_srgb(framebuffer);
            Obs.gs_set_linear_srgb(linear);
        }
    }

    // Lets go of the kept pictures, so holding back starts again from the next one.
    private void ForgetHeld()
    {
        _heldNewest = -1;
        _heldCount = 0;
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

        Obs.gs_effect_set_texture(_paramOccluder, _occTexture);
    }

    // How many faces there are, the time, and the size of the small picture: the one thing the tap's own pass reads.
    private void SetMisc()
    {
        var misc = stackalloc float[4] { _count, (float)(_now % 1000), _tapWidth, _tapHeight };
        Obs.gs_effect_set_vec4(_paramMisc, misc);
    }

    // Draws the picture, as it is before the look goes on, into the small one that the face thread is given.
    private void TakeTap()
    {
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
        _schedule.Took(_latest.Faces.Count > 0 ? settings.Interval : IdleInterval);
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

        TakeCover();
    }

    // Puts the newest picture of what is in front of the face on the card, and takes it away again once nothing has
    // refreshed it, so a hand that has gone doesn't leave a hole in the makeup.
    private void TakeCover()
    {
        var cover = _worker.Cover;
        if (cover is null || _occTexture == 0)
        {
            return;
        }

        if (cover.Take(ref _occSeen, _occBuffer, out _))
        {
            _occAt = _now;
            UploadCover();
            _occShown = true;
        }
        else if (_occShown && _now - _occAt > CoverStale)
        {
            Array.Clear(_occBuffer);
            UploadCover();
            _occShown = false;
        }
    }

    private void UploadCover()
    {
        fixed (byte* pixels = _occBuffer)
        {
            Obs.gs_texture_set_image(_occTexture, pixels, OcclusionMap.Size, false);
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
        if (_occShown && _occTexture != 0)
        {
            Array.Clear(_occBuffer);
            UploadCover();
        }

        _occShown = false;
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
        _paramOccluder = Obs.gs_effect_get_param_by_name(effect, "occluder");
        _paramImage = Obs.gs_effect_get_param_by_name(effect, "image");
        var missing = _paramLook == 0 || _paramFaces == 0 || _paramFrameInfo == 0 || _paramMisc == 0 || _paramOccluder == 0 || _paramImage == 0;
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

        // Nothing is in front of the face until the first look says so.
        _occTexture = Obs.gs_texture_create(OcclusionMap.Size, OcclusionMap.Size, GsColorFormat.R8, 1, null, ObsConst.GsDynamic);
        if (_occTexture == 0)
        {
            Fail("The makeup filter couldn't make the picture of what is in front of the face.");
            return false;
        }

        Array.Clear(_occBuffer);
        UploadCover();
        _occShown = false;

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
