#pragma warning disable CS0067
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Camera;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Sounds;
using StreamStudio.Core.Tests.Camera;
using StreamStudio.Core.Tests.Chat;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Shell;

/// <summary>
/// What the chat window, the pop-out soundboard and the camera window do alike, apart from drawing them: when their
/// window is told about a change, and when their listeners hear about it. Each window's own tests cover the rest.
/// </summary>
public sealed class PopOutWindowControllerTests
{
    public static TheoryData<string> Windows => ["chat", "soundboard", "camera"];

    [Theory]
    [MemberData(nameof(Windows))]
    public void When_it_says_it_changed_the_change_is_already_remembered(string name)
    {
        using var subject = new Subject(name);
        var remembered = new List<bool>();
        subject.Window.Changed += (_, _) => remembered.Add(subject.SavedOpen());

        subject.Open();
        subject.Close();

        Assert.Equal([true, false], remembered);
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void Listeners_hear_about_a_change_once_it_has_let_go_of_its_lock(string name)
    {
        using var subject = new Subject(name);
        var readElsewhere = new List<bool>();
        subject.Window.Changed += (_, _) => readElsewhere.Add(RunsElsewhere(() => subject.IsOpen(), TimeSpan.FromSeconds(10)));

        subject.Open();
        subject.Host.WindowsClosedIt();
        subject.Open();
        subject.Quit();

        Assert.Equal([true, true, true, true], readElsewhere);
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void Its_window_is_told_before_anything_else_can_see_the_change(string name)
    {
        using var subject = new Subject(name);
        var readMeanwhile = new List<bool>();
        subject.Host.Applying = () => readMeanwhile.Add(RunsElsewhere(() => subject.IsOpen(), TimeSpan.FromMilliseconds(200)));

        subject.Open();
        subject.Close();

        // A read on another thread waits until the window has been told.
        Assert.Equal([false, false], readMeanwhile);
        Assert.Equal([true, false], subject.Host.Applied);
    }

    /// <summary>Whether <paramref name="read"/> finished on a thread of its own within <paramref name="within"/>.</summary>
    private static bool RunsElsewhere(Func<bool> read, TimeSpan within)
    {
        var thread = new Thread(() => read()) { IsBackground = true };
        thread.Start();
        return thread.Join(within);
    }

    /// <summary>One of the windows with fakes around it, driven the same way whichever it is.</summary>
    private sealed class Subject : IDisposable
    {
        private readonly InMemorySettings _settings = new();
        private readonly List<IDisposable> _parts = [];

        public Subject(string name)
        {
            switch (name)
            {
                case "chat":
                    var feed = new ChatFeed(new ChatFeedTests.FakeStudio(), [new ChatFeedTests.FakeChatSource(ChatPlatform.Twitch)], new FakeTimeProvider(), new ChatFeedOptions());
                    feed.Start();
                    var chat = new ChatWindowController(feed, _settings, Host, NullLogger<ChatWindowController>.Instance);
                    _parts.AddRange([chat, feed]);
                    (Window, IsOpen, Open, Close, Quit) = (chat, () => chat.IsOpen, chat.Open, chat.Close, chat.CloseForQuit);
                    SavedOpen = () => _settings.Current.ChatWindow.Open;
                    break;
                case "soundboard":
                    var soundboard = new SoundboardWindowController(_settings, Host, NullLogger<SoundboardWindowController>.Instance);
                    _parts.Add(soundboard);
                    (Window, IsOpen, Open, Close, Quit) = (soundboard, () => soundboard.IsOpen, soundboard.Open, soundboard.Close, soundboard.CloseForQuit);
                    SavedOpen = () => _settings.Current.SoundboardWindow.Open;
                    break;
                default:
                    var studio = DispatchProxy.Create<IObsStudio, CameraWindowControllerTests.StudioProxy>();
                    var camera = new CameraWindowController(_settings, studio, new CameraWindowControllerTests.FakeConnection(), new CameraWindowControllerTests.FakeFeed(), Host, NullLogger<CameraWindowController>.Instance);
                    _parts.Add(camera);
                    (Window, IsOpen, Open, Close, Quit) = (camera, () => camera.IsOpen, camera.Open, camera.Close, camera.CloseForQuit);
                    SavedOpen = () => _settings.Current.CameraWindow.Open;
                    break;
            }
        }

        public FakeHost Host { get; } = new();

        public INotifyChanged Window { get; }

        public Func<bool> IsOpen { get; }

        public Action Open { get; }

        public Action Close { get; }

        public Action Quit { get; }

        public Func<bool> SavedOpen { get; }

        public void Dispose()
        {
            foreach (var part in _parts) part.Dispose();
        }
    }

    /// <summary>The window itself, whichever it is. It notes whether it was told to show or hide.</summary>
    private sealed class FakeHost : IChatWindowHost, ISoundboardWindowHost, ICameraWindowHost
    {
        public List<bool> Applied { get; } = [];

        /// <summary>Runs each time the window is told, before it notes it.</summary>
        public Action? Applying { get; set; }

        public ChatWindowScreen? Screen => null;

        public event EventHandler? CloseRequested;

        public event EventHandler? LockRequested;

        public event EventHandler? ClosedUnexpectedly;

        public event EventHandler? ScreenChanged;

        public void Apply(ChatWindowState state) => Apply(state.Open);

        public void Apply(bool open)
        {
            Applying?.Invoke();
            Applied.Add(open);
        }

        public void ResizePicture(int width)
        {
        }

        public void BringToFront()
        {
        }

        public void WindowsClosedIt() => ClosedUnexpectedly?.Invoke(this, EventArgs.Empty);
    }
}
