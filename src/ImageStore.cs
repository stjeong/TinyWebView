using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TinyWebView;

internal enum ImageState { Loading, Ready, Failed }

internal sealed class ImageEntry
{
    public ImageState State;
    public Bitmap? Bitmap;
    /// <summary>The bitmap resized to the size it was last drawn at, so scrolling does not rescale it.</summary>
    public Bitmap? Scaled;
}

/// <summary>Downloads and decodes the images of one document, off the UI thread.</summary>
internal sealed class ImageStore : IDisposable
{
    private const int MaxBytes = 30 * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Gate = new(6);

    private readonly Dictionary<string, ImageEntry> _entries = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SynchronizationContext _context;
    private readonly Action<ImageEntry> _loaded;
    private readonly bool _allowFiles;

    /// <param name="loaded">Called on the UI thread when an image arrived or failed.</param>
    /// <param name="allowFiles">Local files may be read: only for a document that is a local file itself.</param>
    public ImageStore(bool allowFiles, Action<ImageEntry> loaded)
    {
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("Created off the UI thread.");
        _allowFiles = allowFiles;
        _loaded = loaded;
    }

    public int Pending { get; private set; }
    public int Failed { get; private set; }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, MaxConnectionsPerServer = 6 })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        // Some image hosts refuse requests without a browser-like user agent.
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) TinyWebView/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "image/webp,image/png,image/jpeg,image/gif,image/*;q=0.8,*/*;q=0.5");
        return client;
    }

    public ImageEntry Get(string url)
    {
        if (_entries.TryGetValue(url, out var entry)) return entry;
        entry = new ImageEntry();
        _entries[url] = entry;
        Pending++;
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            Bitmap? bitmap = null;
            try
            {
                byte[]? bytes = await FetchAsync(url, token).ConfigureAwait(false);
                if (bytes != null) bitmap = Decode(bytes);
            }
            catch { /* shown as a missing image */ }
            // Through the synchronization context, not the control: a picture can arrive before the
            // control has its window.
            _context.Post(_ =>
            {
                if (token.IsCancellationRequested)
                {
                    bitmap?.Dispose();
                    return;
                }
                entry.Bitmap = bitmap;
                entry.State = bitmap != null ? ImageState.Ready : ImageState.Failed;
                Pending--;
                if (bitmap == null) Failed++;
                _loaded(entry);
            }, null);
        }, token);
        return entry;
    }

    private async Task<byte[]?> FetchAsync(string url, CancellationToken token)
    {
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = url.IndexOf(',');
            if (comma < 0) return null;
            string data = url[(comma + 1)..];
            return url.AsSpan(0, comma).Contains(";base64", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(data.Replace(" ", "").Replace("\n", "").Replace("\r", ""))
                : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data));
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.IsFile)
        {
            if (!_allowFiles || new FileInfo(uri.LocalPath) is not { Exists: true, Length: <= MaxBytes }) return null;
            return await File.ReadAllBytesAsync(uri.LocalPath, token).ConfigureAwait(false);
        }
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        finally { Gate.Release(); }
    }

    /// <summary>GDI+ first (png, jpeg, gif, bmp); the Windows imaging component for the rest (webp, avif...).</summary>
    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            // A copy that no longer needs the stream, in the format that draws fastest.
            var copy = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(copy);
            g.DrawImage(image, 0, 0, image.Width, image.Height);
            return copy;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
        {
            try { return Wic.Decode(bytes); }
            catch { return null; }
        }
    }

    /// <summary>Draws the image at the given size, from a cached copy of that size.</summary>
    public static void Draw(Graphics g, ImageEntry entry, int x, int y, int width, int height)
    {
        if (entry.Bitmap is not { } bitmap || width <= 0 || height <= 0) return;
        if (bitmap.Width == width && bitmap.Height == height)
        {
            g.DrawImageUnscaled(bitmap, x, y);
            return;
        }
        if (entry.Scaled == null || entry.Scaled.Width != width || entry.Scaled.Height != height)
        {
            entry.Scaled?.Dispose();
            entry.Scaled = null;
            if ((long)width * height > 40_000_000) // too large to keep a copy of
            {
                g.DrawImage(bitmap, x, y, width, height);
                return;
            }
            var scaled = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var sg = Graphics.FromImage(scaled))
            {
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.PixelOffsetMode = PixelOffsetMode.Half;
                using var attributes = new ImageAttributes();
                attributes.SetWrapMode(WrapMode.TileFlipXY); // no faded edge
                sg.DrawImage(bitmap, new Rectangle(0, 0, width, height), 0, 0, bitmap.Width, bitmap.Height, GraphicsUnit.Pixel, attributes);
            }
            entry.Scaled = scaled;
        }
        g.DrawImageUnscaled(entry.Scaled, x, y);
    }

    public void Dispose()
    {
        _cts.Cancel();
        foreach (var entry in _entries.Values)
        {
            entry.Bitmap?.Dispose();
            entry.Scaled?.Dispose();
            entry.Bitmap = entry.Scaled = null;
        }
        _entries.Clear();
    }
}

/// <summary>Decodes an image with the Windows Imaging Component, which knows the formats GDI+ does
/// not (WebP, and what installed codecs add).</summary>
internal static class Wic
{
    private static readonly Guid ClsidFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid Pbgra32 = new("6fddc324-4e03-4bfe-b185-3d77768dc910");

    public static Bitmap? Decode(byte[] bytes)
    {
        var factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidFactory)!)!;
        IntPtr memory = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            factory.CreateStream(out var stream);
            stream.InitializeFromMemory(memory, (uint)bytes.Length);
            factory.CreateDecoderFromStream(stream, IntPtr.Zero, 0, out var decoder);
            decoder.GetFrame(0, out var frame);
            factory.CreateFormatConverter(out var converter);
            var format = Pbgra32;
            converter.Initialize(frame, ref format, 0, IntPtr.Zero, 0, 0);
            converter.GetSize(out uint width, out uint height);
            if (width == 0 || height == 0 || width > 20000 || height > 20000) return null;

            var bitmap = new Bitmap((int)width, (int)height, PixelFormat.Format32bppPArgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, (int)width, (int)height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try { converter.CopyPixels(IntPtr.Zero, (uint)data.Stride, (uint)(data.Stride * data.Height), data.Scan0); }
            finally { bitmap.UnlockBits(data); }
            Marshal.ReleaseComObject(converter);
            Marshal.ReleaseComObject(frame);
            Marshal.ReleaseComObject(decoder);
            Marshal.ReleaseComObject(stream);
            return bitmap;
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
            Marshal.FreeHGlobal(memory);
        }
    }

    // Only the methods used are named; the others keep their slot in the interface.

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICImagingFactory
    {
        void CreateDecoderFromFilename();
        void CreateDecoderFromStream(IWICStream stream, IntPtr vendor, uint options, out IWICBitmapDecoder decoder);
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder();
        void CreatePalette();
        void CreateFormatConverter(out IWICFormatConverter converter);
        void CreateBitmapScaler();
        void CreateBitmapClipper();
        void CreateBitmapFlipRotator();
        void CreateStream(out IWICStream stream);
    }

    [ComImport, Guid("135FF860-22B7-4ddf-B0F6-218F4F299A43"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICStream
    {
        // ISequentialStream, IStream
        void Read();
        void Write();
        void Seek();
        void SetSize();
        void CopyTo();
        void Commit();
        void Revert();
        void LockRegion();
        void UnlockRegion();
        void Stat();
        void Clone();
        // IWICStream
        void InitializeFromIStream();
        void InitializeFromFilename();
        void InitializeFromMemory(IntPtr buffer, uint size);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount();
        void GetFrame(uint index, out IWICBitmapSource frame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapSource
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(IntPtr rect, uint stride, uint bufferSize, IntPtr buffer);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICFormatConverter
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(IntPtr rect, uint stride, uint bufferSize, IntPtr buffer);
        void Initialize(IWICBitmapSource source, ref Guid format, int dither, IntPtr palette, double alphaThreshold, int paletteType);
    }
}
