using Microsoft.Extensions.DependencyInjection;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class RestorableWindowRegistrationTests
{
    [Fact]
    public void A_window_that_cant_be_made_doesnt_keep_the_others_from_opening_again_or_closing()
    {
        var services = new ServiceCollection()
            .AddSingleton<First>().AddRestorableWindow<First>("first window")
            .AddSingleton<Broken>(_ => throw new InvalidOperationException("The broken window can't be made."))
            .AddRestorableWindow<Broken>("broken window")
            .AddSingleton<Last>().AddRestorableWindow<Last>("last window");
        using var provider = services.BuildServiceProvider();

        var windows = provider.GetServices<IRestorableWindow>().ToArray();
        Assert.Equal(["first window", "broken window", "last window"], windows.Select(window => window.Name));

        windows[0].RestoreAtStart();
        Assert.Throws<InvalidOperationException>(windows[1].RestoreAtStart);
        windows[2].RestoreAtStart();
        windows[0].CloseForQuit();
        Assert.Throws<InvalidOperationException>(windows[1].CloseForQuit);
        windows[2].CloseForQuit();

        Assert.Equal(["opened again", "closed"], provider.GetRequiredService<First>().Done);
        Assert.Equal(["opened again", "closed"], provider.GetRequiredService<Last>().Done);
    }

    private abstract class FakeWindow : IRestorableWindow
    {
        public List<string> Done { get; } = [];

        public string Name => GetType().Name;

        public void RestoreAtStart() => Done.Add("opened again");

        public void CloseForQuit() => Done.Add("closed");
    }

    private sealed class First : FakeWindow;

    private sealed class Broken : FakeWindow;

    private sealed class Last : FakeWindow;
}
