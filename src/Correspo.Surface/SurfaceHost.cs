using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace Correspo.Surface;

/// <summary>
/// Owns the one browser environment every reader and editor shares. Create it once, on the UI thread.
/// A second environment with other options on the same folder would refuse to start.
/// </summary>
public sealed class SurfaceHost(string dataFolder) : IDisposable
{
    const string Missing = "Correspo needs the Microsoft Edge WebView2 Runtime to show and write messages. Install it from Microsoft, then open the message again.";
    const string Unusable = "The message display could not start. Close other copies of Correspo, check that its data folder is writable, then try again.";
    const int SharedLimit = 64;

    readonly ConcurrentDictionary<string, Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>>> shared = [];
    readonly ConcurrentQueue<string> sharedOrder = [];
    Task<CoreWebView2Environment>? environment;
    bool disposed;

    /// <summary>Why messages can't be shown, in words for the user. Null while everything works.</summary>
    public string? Problem { get; private set; }
    internal string DataFolder { get; } = Path.GetFullPath(dataFolder);

    /// <summary>Starts the environment early. A failure is reported through <see cref="Problem"/> and retried by the next view.</summary>
    public async Task WarmAsync()
    {
        try { await EnvironmentAsync(); }
        catch (SurfaceException) { }
    }

    internal Task<CoreWebView2Environment> EnvironmentAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return environment is { IsFaulted: false } running ? running : environment = CreateAsync();
    }

    async Task<CoreWebView2Environment> CreateAsync()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            // Crash dumps of a renderer that held a message must never leave the machine.
            var options = new CoreWebView2EnvironmentOptions { IsCustomCrashReportingEnabled = true, EnableTrackingPrevention = false, AdditionalBrowserArguments = "--disable-features=ElasticOverscroll" };
            var created = await CoreWebView2Environment.CreateAsync(null, DataFolder, options);
            Problem = null;
            return created;
        }
        catch (WebView2RuntimeNotFoundException ex) { Problem = Missing; throw new SurfaceException(Missing, ex); }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Problem = Unusable;
            throw new SurfaceException(Unusable, ex);
        }
    }

    /// <summary>After the browser process died its environment is dead too, so the next view starts a new one.</summary>
    internal void Forget(CoreWebView2Environment dead)
    {
        if (environment is { IsCompletedSuccessfully: true } e && ReferenceEquals(e.Result, dead)) environment = null;
    }

    internal void Fail() => Problem = Unusable;

    /// <summary>Lets an editor resolve images copied from another open message or draft, whose private URLs mean nothing outside it.</summary>
    internal void Share(string token, Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>> source)
    {
        shared[token] = source;
        sharedOrder.Enqueue(token);
        while (sharedOrder.Count > SharedLimit && sharedOrder.TryDequeue(out var old)) shared.TryRemove(old, out _);
    }
    internal void Unshare(string token) => shared.TryRemove(token, out _);
    internal Func<string, CancellationToken, Task<(byte[] Bytes, string Type)?>>? Shared(string token) => shared.GetValueOrDefault(token);

    public void Dispose()
    {
        disposed = true;
        environment = null;
        shared.Clear();
    }
}

/// <summary>The browser can't run. The message is written for the user.</summary>
sealed class SurfaceException(string message, Exception inner) : Exception(message, inner);
