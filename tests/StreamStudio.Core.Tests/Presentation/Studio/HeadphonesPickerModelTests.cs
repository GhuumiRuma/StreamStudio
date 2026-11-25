using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class HeadphonesPickerModelTests : IDisposable
{
    private sealed class FakeHeadphones : IEngineHeadphones
    {
        public readonly List<string> Set = [];
        public bool Fail;

        public event EventHandler<HeadphonesChangedEventArgs>? Changed;

        public Task<HeadphonesChoice> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HeadphonesChoice(
                [new ObsListItem("Speakers A", "a", true), new ObsListItem("Headset B", "b", true)], "a", "Speakers A"));

        public Task SetAsync(string deviceId, string deviceName, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new ObsException("The video engine couldn't do that.");
            }

            Set.Add(deviceId);
            Changed?.Invoke(this, new HeadphonesChangedEventArgs(deviceId, deviceName));
            return Task.CompletedTask;
        }
    }

    private readonly FakeHeadphones _headphones = new();
    private readonly UndoHistory _history = new(new FakeTimeProvider(), NullLogger<UndoHistory>.Instance, null);
    private readonly HeadphonesPickerModel _model;

    public HeadphonesPickerModelTests() =>
        _model = new HeadphonesPickerModel(_headphones, StubInterface.Create<IEngineSupervisor>(), _history);

    public void Dispose()
    {
        _model.Dispose();
        _history.Dispose();
    }

    [Fact]
    public async Task Undo_then_picking_the_same_headphones_again_switches_to_them()
    {
        var ct = TestContext.Current.CancellationToken;
        await _model.LoadAsync();
        await _model.PickAsync("b");
        Assert.Equal("b", _model.State.CurrentId);
        Assert.Contains("Headset B", _model.State.Note);

        await _history.UndoAsync(ct);

        Assert.Equal("a", _model.State.CurrentId);
        Assert.Equal("Speakers A", _model.State.CurrentName);
        Assert.Null(_model.State.Note);

        await _model.PickAsync("b");

        Assert.Equal(["b", "a", "b"], _headphones.Set);
        Assert.Equal("b", _model.State.CurrentId);
        Assert.Contains("Headset B", _model.State.Note);
    }

    [Fact]
    public async Task Redo_shows_the_headphones_it_switched_to()
    {
        var ct = TestContext.Current.CancellationToken;
        await _model.LoadAsync();
        await _model.PickAsync("b");
        await _history.UndoAsync(ct);

        await _history.RedoAsync(ct);

        Assert.Equal("b", _model.State.CurrentId);
        Assert.Null(_model.State.Note);
    }

    [Fact]
    public async Task A_failed_switch_goes_back_to_the_headphones_in_use()
    {
        await _model.LoadAsync();
        _headphones.Fail = true;

        await _model.PickAsync("b");

        Assert.Equal("a", _model.State.CurrentId);
        Assert.NotNull(_model.State.Problem);
        Assert.False(_model.State.Saving);
    }
}
