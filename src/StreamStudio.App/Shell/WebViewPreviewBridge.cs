using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using StreamStudio.Core.Engine;
using StreamStudio.Engine.Contracts.Preview;

namespace StreamStudio.App.Shell;

/// <summary>
/// Creates the memory the built-in engine draws its live picture into, as a WebView2 shared buffer, so the page can
/// draw it on a canvas without copies through .NET, the network or images. The engine gets its own handle to the same
/// memory (<see cref="IEnginePreview"/>); the page gets a read-only view when it asks.
/// </summary>
internal sealed class WebViewPreviewBridge(IEnginePreview preview, ILogger logger) : IDisposable
{
    private const int MaxStatsLength = 600;
    private static readonly string BufferData = $"{{\"kind\":\"{EnginePreviewMessages.BufferKind}\"}}";

    private CoreWebView2? _core;
    private CoreWebView2SharedBuffer? _buffer;

    /// <summary>Call once the WebView is ready (on the UI thread).</summary>
    public void Attach(CoreWebView2 core)
    {
        _core = core;
        var width = PreviewBufferLayout.DefaultCapacityWidth;
        var height = PreviewBufferLayout.DefaultCapacityHeight;
        var length = PreviewBufferLayout.TotalSize(width, height);
        try
        {
            _buffer = core.Environment.CreateSharedBuffer((ulong)length);

            // WebView2's handle stays owned by the buffer; the preview service takes its own copy before this returns.
            preview.SetBuffer(new PreviewBufferInfo(_buffer.FileMappingHandle.DangerousGetHandle(), length, width, height));
        }
        catch (Exception ex) when (ex is COMException or NotImplementedException or ArgumentException or InvalidOperationException)
        {
            logger.LogWarning(ex, "This WebView2 can't share memory with the page, so Studio shows slower snapshots of the picture.");
            _buffer?.Dispose();
            _buffer = null;
        }
    }

    /// <summary>Handles the page's live-picture messages (on the UI thread).</summary>
    /// <returns>True when the message was about the live picture.</returns>
    public bool TryHandle(string message)
    {
        if (string.Equals(message, EnginePreviewMessages.Ready, StringComparison.Ordinal))
        {
            Post();
            return true;
        }

        if (message.StartsWith(EnginePreviewMessages.StatsPrefix, StringComparison.Ordinal))
        {
            var stats = message[EnginePreviewMessages.StatsPrefix.Length..];
            logger.LogInformation("Live picture in the window: {Stats}", stats.Length > MaxStatsLength ? stats[..MaxStatsLength] : stats);
            return true;
        }

        return false;
    }

    private void Post()
    {
        if (_core is null || _buffer is null)
        {
            return;
        }

        try
        {
            _core.PostSharedBufferToScript(_buffer, CoreWebView2SharedBufferAccess.ReadOnly, BufferData);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            logger.LogWarning(ex, "Couldn't give the page the live picture's memory.");
        }
    }

    public void Dispose()
    {
        preview.SetBuffer(null);
        _buffer?.Dispose();
        _buffer = null;
        _core = null;
    }
}
