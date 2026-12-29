using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Correspo.Shell;

/// <summary>
/// The internet pictures of one message, after the user asked for them. Each address is fetched once, and only when the page shows it.
/// The page itself never reaches a network: it gets these bytes as parts of its own message.
/// </summary>
/// <param name="patient">A draft stays open for hours, and a picture can be pasted into it at any time. A message that is read gets one minute for all of them.</param>
sealed class MessagePictures(Func<Uri, CancellationToken, Task<byte[]>> fetch, CancellationToken life, bool patient = false)
{
    internal const int Most = 100, Budget = 40 * 1024 * 1024;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    readonly Dictionary<string, Task<byte[]?>> known = new(StringComparer.Ordinal);
    readonly SemaphoreSlim line = new(6);
    readonly CancellationTokenSource time = Limited(life, patient);
    long total;
    static CancellationTokenSource Limited(CancellationToken life, bool patient) { var source = CancellationTokenSource.CreateLinkedTokenSource(life); if (!patient) source.CancelAfter(Limit); return source; }

    /// <summary>
    /// For the internet pictures in a text that is being written, such as the email quoted in a reply. What is saved and sent keeps their addresses; only the screen gets the bytes.
    /// A picture that isn't welcome is a grey square.
    /// </summary>
    internal static Func<string, Task<(byte[] Bytes, string Type)?>> Written(Workspace work, Func<Task<bool>> welcome)
    {
        var pictures = new MessagePictures((uri, cancel) => work.Pictures(uri, cancel), work.Life, patient: true);
        return async address => await welcome() ? await pictures.GetAsync(address) : (Placeholder, "image/png");
    }

    /// <summary>Raised on any thread when one more picture failed.</summary>
    public event Action? Failed;
    public int Missing { get { lock (known) return known.Values.Count(t => t is { IsCompletedSuccessfully: true, Result: null }); } }

    public async Task<(byte[] Bytes, string Type)> GetAsync(string address)
    {
        Task<byte[]?> picture; bool first;
        lock (known) if (first = !known.TryGetValue(address, out picture!)) known[address] = picture = known.Count < Most ? Task.Run(() => LoadAsync(address)) : Task.FromResult<byte[]?>(null);
        var bytes = await picture;
        if (bytes == null && first && !life.IsCancellationRequested) Failed?.Invoke();
        return bytes == null ? (Placeholder, "image/png") : (bytes, TypeOf(bytes)!);
    }
    async Task<byte[]?> LoadAsync(string address)
    {
        try
        {
            await line.WaitAsync(time.Token);
            try
            {
                if (Interlocked.Read(ref total) >= Budget || Secure(address) is not { } uri) return null;
                var bytes = await fetch(uri, time.Token);
                return TypeOf(bytes) != null && Interlocked.Add(ref total, bytes.Length) <= Budget ? bytes : null;
            }
            finally { line.Release(); }
        }
        catch (Exception) { return null; } // whatever went wrong, the reader sees a grey square and the count above the message
    }

    /// <summary>Pictures only ever travel encrypted. An http address is asked for over https instead. Null for anything else.</summary>
    internal static Uri? Secure(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || !uri.IsDefaultPort || uri.Scheme is not ("http" or "https")) return null;
        return new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = 443, Fragment = "" }.Uri;
    }
    /// <summary>What the bytes are, whatever the server called them. SVG and everything else that isn't a plain picture gives null.</summary>
    internal static string? TypeOf(ReadOnlySpan<byte> b) =>
        b.StartsWith<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png" :
        b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8) ? "image/gif" :
        b.StartsWith<byte>([0xFF, 0xD8, 0xFF]) ? "image/jpeg" :
        b.Length > 12 && b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8) ? "image/webp" :
        b.Length > 26 && b.StartsWith("BM"u8) && BinaryPrimitives.ReadInt32LittleEndian(b[2..]) == b.Length ? "image/bmp" : null;

    /// <summary>
    /// True for a dark drawing on a clear background, such as a logo saved without its white paper. A dark page would swallow it, so the reader lays a light plate behind it.
    /// Only a small copy is looked at, and a picture that can't be read is simply left alone.
    /// </summary>
    internal static bool Sinks(byte[] bytes, Color page)
    {
        const int Side = 48, Largest = 8 * 1024 * 1024, Widest = 8192;
        if (bytes.Length > Largest || TypeOf(bytes) is not ("image/png" or "image/gif" or "image/webp")) return false;
        try
        {
            var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(bytes, false), System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile | System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth is < 8 or > Widest || frame.PixelHeight is < 8 or > Widest) return false;
            double scale = Math.Min(1, (double)Side / Math.Max(frame.PixelWidth, frame.PixelHeight));
            var small = new System.Windows.Media.Imaging.FormatConvertedBitmap(new System.Windows.Media.Imaging.TransformedBitmap(frame, new ScaleTransform(scale, scale)), PixelFormats.Bgra32, null, 0);
            int width = small.PixelWidth, height = small.PixelHeight; var pixels = new byte[width * height * 4]; small.CopyPixels(pixels, width * 4, 0);
            double clear = 0, seen = 0, lost = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                double there = pixels[i + 3] / 255d;
                if (there < .12) { clear++; continue; }
                seen += there;
                if (Palette.Ratio(Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]), page) < 2) lost += there;
            }
            // Enough clear paper to be a cut-out, something on it, and most of that too dark to see.
            return clear >= .1 * width * height && seen >= .02 * width * height && lost >= .5 * seen;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException or OverflowException or System.Runtime.InteropServices.COMException or OutOfMemoryException) { return false; }
    }

    static readonly byte[] Placeholder = Grey();
    static byte[] Grey()
    {
        const int size = 16; var pixels = new byte[size * size]; Array.Fill(pixels, (byte)0xD6);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); using var file = new MemoryStream();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, pixels, size)));
        png.Save(file); return file.ToArray();
    }
}

/// <summary>
/// Pictures from the internet that were shown before, such as the logo under every email of a company. They are on screen at once, and their server isn't told each time an email is opened.
/// After a week a picture is asked for again, while the known one is shown. A server that didn't answer is left alone for a while, so it doesn't hold up the next email as well.
/// </summary>
sealed class KeptPictures(string folder, Func<Uri, CancellationToken, Task<byte[]>> fetch, TimeProvider clock, long budget = 80L << 20)
{
    /// <summary>The room they may take, and how long one is good for.</summary>
    public long Budget { get; set; } = budget;
    public TimeSpan Lasting { get; set; } = Longest;
    internal static readonly TimeSpan Longest = TimeSpan.FromDays(60);
    static readonly TimeSpan Fresh = TimeSpan.FromDays(7), Rest = TimeSpan.FromMinutes(10);
    readonly ConcurrentDictionary<string, DateTimeOffset> silent = new(StringComparer.OrdinalIgnoreCase); readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> running = new(StringComparer.Ordinal);
    string PathOf(Uri address) => Path.Combine(folder, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(address.AbsoluteUri)))[..32]);

    public async Task<byte[]> GetAsync(Uri address, CancellationToken cancel)
    {
        string path = PathOf(address);
        try
        {
            if (new FileInfo(path) is { Exists: true } kept && clock.GetUtcNow().UtcDateTime - kept.LastWriteTimeUtc is var age && age < Lasting && await File.ReadAllBytesAsync(path, cancel) is var bytes && MessagePictures.TypeOf(bytes) != null)
            {
                if (age > Fresh) _ = RefreshAsync(address, path);
                return bytes;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (silent.TryGetValue(address.Host, out var until)) if (clock.GetUtcNow() < until) throw new HttpRequestException("This server didn't answer a moment ago."); else silent.TryRemove(address.Host, out _);
        return await FetchAsync(address, path).LetGo().WaitAsync(cancel);
    }
    async Task RefreshAsync(Uri address, string path) { try { await FetchAsync(address, path); } catch (Exception) { } } // the known picture stays
    /// <summary>Two emails that show one logo at the same moment ask for it once. It is fetched to its end, whoever leaves meanwhile: the next email shows it too.</summary>
    Task<byte[]> FetchAsync(Uri address, string path) => running.GetOrAdd(path, _ => new(() => Task.Run(async () =>
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20)); byte[] bytes;
            try { bytes = await fetch(address, limit.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException { StatusCode: null, HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError }) { silent[address.Host] = clock.GetUtcNow() + Rest; throw; }
            if (MessagePictures.TypeOf(bytes) != null) Keep(path, bytes);
            return bytes;
        }
        finally { running.TryRemove(path, out Lazy<Task<byte[]>>? _); }
    }))).Value;
    FileInfo[] All() => Directory.Exists(folder) ? [.. new DirectoryInfo(folder).EnumerateFiles()] : [];
    public long Size() => All().Sum(f => f.Length);
    public void Clear() { foreach (var file in All()) try { file.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    void Keep(string path, byte[] bytes)
    {
        string part = path + "." + Guid.NewGuid().ToString("N")[..6];
        try
        {
            Directory.CreateDirectory(folder); File.WriteAllBytes(part, bytes); File.SetLastWriteTimeUtc(part, clock.GetUtcNow().UtcDateTime); File.Move(part, path, true);
            Tidy();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    /// <summary>Takes out what is beyond the room or too old.</summary>
    public void Tidy()
    {
        try
        {
            var all = All().OrderBy(f => f.LastWriteTimeUtc).ToList(); long size = all.Sum(f => f.Length);
            foreach (var old in all) { if (size <= Budget && clock.GetUtcNow().UtcDateTime - old.LastWriteTimeUtc < Lasting) break; size -= old.Length; old.Delete(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Downloads one picture for the real mailbox. The server learns the address it is asked for and this PC's internet address, nothing else.
/// Names that lead to this PC, the local network or any other non-public place are refused, at every redirect again.
/// </summary>
sealed class WebPictures : IDisposable
{
    const int Largest = 10 * 1024 * 1024, Redirects = 4;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    readonly HttpClient client;

    public WebPictures() : this(Handler(Dns.GetHostAddressesAsync)) { }
    internal WebPictures(HttpMessageHandler handler) => client = new(handler) { Timeout = Limit };

    internal static SocketsHttpHandler Handler(Func<string, CancellationToken, Task<IPAddress[]>> resolve) => new()
    {
        UseCookies = false, UseProxy = false, AllowAutoRedirect = false, Credentials = null, ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(4), MaxResponseHeadersLength = 32,
        // Windows would otherwise fetch missing certificates from any address the server names, also one on this network.
        SslOptions = new() { CertificateChainPolicy = new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck } },
        ConnectCallback = async (context, cancel) =>
        {
            // The connection goes to the very addresses that were checked, so a second answer from the name server changes nothing.
            var found = await resolve(context.DnsEndPoint.Host, cancel);
            if (!Safe(found)) throw new HttpRequestException("Not a public address.");
            return new NetworkStream(await FirstAsync(found, context.DnsEndPoint.Port, cancel), true);
        }
    };
    /// <summary>A server can have several addresses of which some are dead. The next one is tried after a moment and not only when the one before has given up, and the first that answers is taken.</summary>
    internal static async Task<Socket> FirstAsync(IPAddress[] found, int port, CancellationToken cancel)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(cancel); var tries = new List<Task<Socket>>(); Exception? last = null; int next = 0;
        async Task<Socket> Try(IPAddress address)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(address, port, over.Token); return socket; } catch { socket.Dispose(); throw; }
        }
        try
        {
            while (next < found.Length || tries.Count > 0)
            {
                if (next < found.Length) tries.Add(Try(found[next++]));
                var pause = next < found.Length ? Task.Delay(300, over.Token) : null;
                var done = await Task.WhenAny(pause == null ? tries : [.. tries, pause]); if (done == pause) { await pause!; continue; }
                var made = (Task<Socket>)done; tries.Remove(made);
                try { return await made; } catch (Exception ex) when (!cancel.IsCancellationRequested) { last = ex; }
            }
            throw last ?? new HttpRequestException("No address.");
        }
        finally { over.Cancel(); foreach (var late in tries) _ = late.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default); }
    }

    public async Task<byte[]> FetchAsync(Uri address, CancellationToken cancel)
    {
        for (int hop = 0; ; hop++)
        {
            if (MessagePictures.Secure(address.AbsoluteUri) is not { } uri || !Outside(uri)) throw new HttpRequestException("Not a public web address.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
            request.Headers.TryAddWithoutValidation("Accept", "image/png,image/jpeg,image/gif,image/webp,image/bmp");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel); limit.CancelAfter(Limit);
            using var answer = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if ((int)answer.StatusCode is 301 or 302 or 303 or 307 or 308 && answer.Headers.Location is { } next)
            {
                if (hop == Redirects) throw new HttpRequestException("Too many redirects.");
                address = new Uri(uri, next); continue;
            }
            answer.EnsureSuccessStatusCode();
            string type = answer.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            if (type.Contains("svg") || !(type.Length == 0 || type.StartsWith("image/") || type.EndsWith("/octet-stream"))) throw new HttpRequestException("Not a picture.");
            if (answer.Content.Headers.ContentLength > Largest) throw new HttpRequestException("Too large.");
            await using var body = await answer.Content.ReadAsStreamAsync(limit.Token);
            using var picture = new MemoryStream(); var buffer = new byte[65536];
            for (int n; (n = await body.ReadAsync(buffer, limit.Token)) > 0;)
            {
                if (picture.Length + n > Largest) throw new HttpRequestException("Too large.");
                picture.Write(buffer, 0, n);
            }
            return picture.ToArray();
        }
    }

    static readonly string[] Inside = [".example", ".test", ".invalid", ".localhost", ".local", ".internal", ".lan", ".home", ".corp", ".arpa", ".onion"];
    /// <summary>Names that can't be public are never even looked up.</summary>
    internal static bool Outside(Uri uri)
    {
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6) return IPAddress.TryParse(uri.DnsSafeHost, out var ip) && Public(ip);
        string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return host.Contains('.') && !Inside.Any(host.EndsWith);
    }
    /// <summary>One address on the local network is enough to refuse the name, because any of them could be used.</summary>
    internal static bool Safe(IPAddress[] found) => found.Length > 0 && found.All(Public);
    static readonly IPNetwork[] Reserved = [.. """
        0.0.0.0/8 10.0.0.0/8 100.64.0.0/10 127.0.0.0/8 169.254.0.0/16 172.16.0.0/12 192.0.0.0/24 192.0.2.0/24 192.88.99.0/24 192.168.0.0/16
        198.18.0.0/15 198.51.100.0/24 203.0.113.0/24 224.0.0.0/3 2001::/23 2001:db8::/32 2002::/16 3fff::/20
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(n => IPNetwork.Parse(n))];
    static readonly IPNetwork Global = IPNetwork.Parse("2000::/3");
    internal static bool Public(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return (address.AddressFamily == AddressFamily.InterNetwork || address.AddressFamily == AddressFamily.InterNetworkV6 && Global.Contains(address)) && !Reserved.Any(r => r.Contains(address));
    }
    public void Dispose() => client.Dispose();
}
