using Microsoft.AspNetCore.Components;
using StreamStudio.Core.Common;

namespace StreamStudio.App.Components;

/// <summary>
/// The base of a component drawn from a page model (a <c>PageModel</c>): the model is made for this component and goes
/// with it, and the component draws again whenever the model says so. The markup copies <c>Model.State</c> once at its
/// start and draws that copy.
/// </summary>
public abstract class ModelComponent<TModel> : OwningComponentBase<TModel>
    where TModel : class, INotifyChanged
{
    private TModel? _watched;

    protected TModel Model => Service;

    protected override void OnInitialized()
    {
        _watched = Model;
        _watched.Changed += OnModelChanged;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _watched is { } model)
        {
            _watched = null;
            model.Changed -= OnModelChanged;
        }

        base.Dispose(disposing);
    }

    private void OnModelChanged(object? sender, EventArgs e) => _ = InvokeAsync(() =>
    {
        if (_watched is not null) StateHasChanged();
    });
}
