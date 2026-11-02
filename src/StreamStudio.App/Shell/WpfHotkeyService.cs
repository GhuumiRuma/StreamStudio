using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Hotkeys;

namespace StreamStudio.App.Shell;

internal sealed partial class WpfHotkeyService(ILogger<WpfHotkeyService> logger) : IHotkeyService
{
    private const int WmHotKey = 0x0312;
    private static readonly IntPtr HwndMessage = new(-3);
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private readonly Dictionary<string, HotkeyBinding> _desired = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RegisteredHotkey> _registeredByBindingId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _bindingIdByNativeId = [];
    private HwndSource? _source;
    private int _nextId = 100;
    private int _suspendCount;
    private string _registeredSignature = string.Empty;
    private IReadOnlyList<HotkeyBindingStatus> _current = [];

    public IReadOnlyList<HotkeyBindingStatus> Current => _current;
    public event EventHandler? Changed;
    public event EventHandler<HotkeyBinding>? Pressed;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_source is not null || Application.Current.Dispatcher.HasShutdownStarted)
            {
                return;
            }

            logger.LogDebug("Initializing global hotkey message window.");
            var parameters = new HwndSourceParameters("StreamStudioHotkeys") { ParentWindow = HwndMessage, WindowStyle = 0, Width = 0, Height = 0 };
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);
            RebuildIfNeeded(force: true);
        }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
    }

    public Task SetBindingsAsync(IEnumerable<HotkeyBinding> bindings, CancellationToken cancellationToken = default)
    {
        var snapshot = bindings.ToList();
        if (Application.Current.Dispatcher.CheckAccess())
        {
            SetDesiredBindings(snapshot);
            return Task.CompletedTask;
        }

        return Application.Current.Dispatcher.InvokeAsync(() => SetDesiredBindings(snapshot), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task;
    }

    public HotkeyCheckResult Check(HotkeyGesture? gesture, string? ignoreBindingId = null)
    {
        if (gesture is null) return new HotkeyCheckResult(HotkeyStatusKind.NotSet, "Not set.");
        if (!HotkeyValidator.Validate(gesture.Value, out var reason)) return new HotkeyCheckResult(HotkeyStatusKind.Invalid, reason);
        var duplicate = _desired.Values.FirstOrDefault(b => b.Id != ignoreBindingId && b.Gesture.Equals(gesture.Value));
        return duplicate is null
            ? new HotkeyCheckResult(HotkeyStatusKind.Registered, "Ready.")
            : new HotkeyCheckResult(HotkeyStatusKind.DuplicateInApp, $"Already used by {duplicate.Name}.", duplicate.Id);
    }

    public IDisposable SuspendAll()
    {
        if (Application.Current.Dispatcher.CheckAccess())
        {
            SuspendOnUiThread();
        }
        else
        {
            _ = Application.Current.Dispatcher.InvokeAsync(SuspendOnUiThread);
        }

        return new ResumeToken(this);
    }

    private void SetDesiredBindings(IReadOnlyList<HotkeyBinding> bindings)
    {
        _desired.Clear();
        foreach (var binding in bindings)
        {
            _desired[binding.Id] = binding;
        }

        RebuildIfNeeded(force: false);
    }

    private void SuspendOnUiThread()
    {
        if (Application.Current.Dispatcher.HasShutdownStarted) return;
        _suspendCount++;
        UnregisterAll();
        _registeredSignature = string.Empty;
        _current = _desired.Values.Select(b => new HotkeyBindingStatus(b, new HotkeyCheckResult(HotkeyStatusKind.NotSet, "Paused while recording."))).ToList();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Resume()
    {
        if (Application.Current.Dispatcher.HasShutdownStarted) return;
        _ = Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_suspendCount > 0) _suspendCount--;
            RebuildIfNeeded(force: true);
        });
    }

    private void RebuildIfNeeded(bool force)
    {
        if (_source is null)
        {
            _current = HotkeyBindingMapper.MarkDuplicates(_desired.Values);
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_suspendCount > 0)
        {
            _current = _desired.Values.Select(b => new HotkeyBindingStatus(b, new HotkeyCheckResult(HotkeyStatusKind.NotSet, "Paused while recording."))).ToList();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        var signature = BindingSignature(_desired.Values);
        if (!force && signature == _registeredSignature)
        {
            UpdateRegisteredBindingsInPlace();
            _current = _current.Select(s => _desired.TryGetValue(s.Binding.Id, out var updated) ? s with { Binding = updated } : s).ToList();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Only the shortcuts that changed are let go of and registered again: opening or closing the chat window adds or
        // removes its shortcut without her other shortcuts being let go of, even for a moment. Ones that failed are tried again.
        var plan = HotkeyRegistrationPlan.Create(
            _registeredByBindingId.ToDictionary(p => p.Key, p => p.Value.Binding.Gesture, StringComparer.Ordinal),
            _desired.Values);
        foreach (var bindingId in plan.Release)
        {
            Release(bindingId);
        }

        var statuses = new List<HotkeyBindingStatus>(plan.Items.Count);
        foreach (var item in plan.Items)
        {
            switch (item.Action)
            {
                case HotkeyPlanAction.Skip:
                    statuses.Add(new HotkeyBindingStatus(item.Binding, item.Duplicate ?? new HotkeyCheckResult(HotkeyStatusKind.DuplicateInApp, "Already used by another shortcut.")));
                    break;
                case HotkeyPlanAction.Standby:
                    // A sound's key while she isn't live or testing: not registered, so her game gets the keys.
                    statuses.Add(new HotkeyBindingStatus(item.Binding, new HotkeyCheckResult(HotkeyStatusKind.Standby, HotkeyBindingMapper.StandbyMessage)));
                    break;
                case HotkeyPlanAction.Keep:
                    _registeredByBindingId[item.Binding.Id] = _registeredByBindingId[item.Binding.Id] with { Binding = item.Binding };
                    statuses.Add(new HotkeyBindingStatus(item.Binding, new HotkeyCheckResult(HotkeyStatusKind.Registered, "Ready.")));
                    break;
                default:
                    statuses.Add(Register(_source, item.Binding));
                    break;
            }
        }

        _registeredSignature = signature;
        _current = statuses;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private HotkeyBindingStatus Register(HwndSource source, HotkeyBinding binding)
    {
        if (!HotkeyCodes.TryGetVirtualKey(binding.Gesture.Code, out var vk))
        {
            return new HotkeyBindingStatus(binding, new HotkeyCheckResult(HotkeyStatusKind.Invalid, "That key can't be used for a global shortcut."));
        }

        var id = _nextId++;
        if (RegisterHotKey(source.Handle, id, Modifiers(binding.Gesture), (uint)vk))
        {
            _registeredByBindingId[binding.Id] = new RegisteredHotkey(id, binding);
            _bindingIdByNativeId[id] = binding.Id;
            return new HotkeyBindingStatus(binding, new HotkeyCheckResult(HotkeyStatusKind.Registered, "Ready."));
        }

        var error = Marshal.GetLastPInvokeError();
        return new HotkeyBindingStatus(binding, new HotkeyCheckResult(error == 1409 ? HotkeyStatusKind.UsedByAnotherApp : HotkeyStatusKind.Invalid, error == 1409 ? "Another app already uses that shortcut." : "Couldn't register this shortcut."));
    }

    private void Release(string bindingId)
    {
        if (!_registeredByBindingId.Remove(bindingId, out var registered)) return;
        _bindingIdByNativeId.Remove(registered.NativeId);
        if (_source is not null) UnregisterHotKey(_source.Handle, registered.NativeId);
    }

    private void UpdateRegisteredBindingsInPlace()
    {
        foreach (var (bindingId, binding) in _desired)
        {
            if (_registeredByBindingId.TryGetValue(bindingId, out var registered))
            {
                _registeredByBindingId[bindingId] = registered with { Binding = binding };
            }
        }
    }

    private static string BindingSignature(IEnumerable<HotkeyBinding> bindings) =>
        string.Join('|', bindings.OrderBy(b => b.Id, StringComparer.Ordinal).Select(b => b.Id + "=" + b.Gesture.ToCanonicalString() + (b.Standby ? "~standby" : string.Empty)));

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && _bindingIdByNativeId.TryGetValue(wParam.ToInt32(), out var bindingId) && _registeredByBindingId.TryGetValue(bindingId, out var registered))
        {
            handled = true;
            Pressed?.Invoke(this, registered.Binding);
        }
        return IntPtr.Zero;
    }

    private void UnregisterAll()
    {
        if (_source is not null)
        {
            foreach (var id in _bindingIdByNativeId.Keys.ToList())
            {
                UnregisterHotKey(_source.Handle, id);
            }
        }

        _registeredByBindingId.Clear();
        _bindingIdByNativeId.Clear();
    }

    private static uint Modifiers(HotkeyGesture gesture) => ModNoRepeat | (gesture.Ctrl ? ModControl : 0) | (gesture.Alt ? ModAlt : 0) | (gesture.Shift ? ModShift : 0) | (gesture.Win ? ModWin : 0);

    public void Dispose()
    {
        void DisposeOnUiThread()
        {
            UnregisterAll();
            _source?.Dispose();
            _source = null;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (dispatcher.CheckAccess()) DisposeOnUiThread();
        else _ = dispatcher.BeginInvoke(DisposeOnUiThread);
    }

    private sealed record RegisteredHotkey(int NativeId, HotkeyBinding Binding);

    private sealed class ResumeToken(WpfHotkeyService owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Resume();
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);
}
