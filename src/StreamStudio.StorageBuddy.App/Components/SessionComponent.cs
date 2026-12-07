using Microsoft.AspNetCore.Components;

namespace StreamStudio.StorageBuddy.App.Components;

public abstract class SessionComponent : LayoutComponentBase, IDisposable
{
    [Inject]
    public StorageBuddySession Session { get; set; } = null!;

    protected override async Task OnInitializedAsync()
    {
        Session.Changed += OnSessionChanged;
        await Session.InitializeAsync();
    }

    public void Dispose()
    {
        Session.Changed -= OnSessionChanged;
        GC.SuppressFinalize(this);
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        _ = InvokeAsync(StateHasChanged);
    }
}
