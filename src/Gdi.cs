using System.Runtime.InteropServices;

namespace TinyWebView;

/// <summary>A GDI font with the metrics the layout needs.</summary>
internal sealed class GdiFont
{
    public IntPtr Handle;
    public int Ascent, Descent;
    public int Height => Ascent + Descent;
}

/// <summary>Creates, caches and measures with GDI fonts. Text is measured and drawn with the same
/// GDI calls, so the layout and the picture always agree.</summary>
internal sealed unsafe class FontCache : IDisposable
{
    private readonly Dictionary<(bool Mono, int Pixels, bool Bold, bool Italic), GdiFont> _fonts = new();
    private readonly IntPtr _dc = Gdi.CreateCompatibleDC(IntPtr.Zero);
    private IntPtr _selected;

    public GdiFont Get(Style style, float scale)
    {
        int pixels = Math.Max(6, (int)Math.Round(style.FontSize * scale));
        var key = (style.Mono, pixels, style.Bold, style.Italic);
        if (_fonts.TryGetValue(key, out var font)) return font;

        // Segoe UI and Consolas have no Korean glyphs; GDI links to Malgun Gothic for those.
        IntPtr handle = Gdi.CreateFontW(-pixels, 0, 0, 0, style.Bold ? 700 : 400, style.Italic ? 1u : 0u, 0, 0, 1 /* DEFAULT_CHARSET */,
            0, 0, 5 /* CLEARTYPE_QUALITY */, 0, style.Mono ? "Consolas" : "Segoe UI");
        Select(handle);
        Gdi.GetTextMetricsW(_dc, out var metrics);
        font = new GdiFont { Handle = handle, Ascent = metrics.tmAscent, Descent = metrics.tmDescent };
        _fonts[key] = font;
        return font;
    }

    private void Select(IntPtr handle)
    {
        if (_selected == handle) return;
        Gdi.SelectObject(_dc, handle);
        _selected = handle;
    }

    /// <summary>Cumulative widths: result[i] is the width of the first i characters.</summary>
    public int[] Measure(GdiFont font, string text)
    {
        var result = new int[text.Length + 1];
        if (text.Length == 0) return result;
        Select(font.Handle);
        const int Chunk = 4096;
        fixed (char* chars = text)
        fixed (int* widths = &result[1])
        {
            int offset = 0;
            for (int start = 0; start < text.Length; start += Chunk)
            {
                int count = Math.Min(Chunk, text.Length - start);
                Gdi.SIZE size;
                int fit;
                Gdi.GetTextExtentExPointW(_dc, chars + start, count, int.MaxValue, &fit, widths + start, &size);
                if (offset != 0)
                    for (int i = 0; i < count; i++) widths[start + i] += offset;
                offset = widths[start + count - 1];
            }
        }
        return result;
    }

    public int Width(GdiFont font, string text) => Measure(font, text)[text.Length];

    public void Dispose()
    {
        Gdi.DeleteDC(_dc);
        foreach (var font in _fonts.Values) Gdi.DeleteObject(font.Handle);
        _fonts.Clear();
    }
}

internal static unsafe class Gdi
{
    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TEXTMETRICW
    {
        public int tmHeight, tmAscent, tmDescent, tmInternalLeading, tmExternalLeading, tmAveCharWidth, tmMaxCharWidth, tmWeight,
            tmOverhang, tmDigitizedAspectX, tmDigitizedAspectY;
        public char tmFirstChar, tmLastChar, tmDefaultChar, tmBreakChar;
        public byte tmItalic, tmUnderlined, tmStruckOut, tmPitchAndFamily, tmCharSet;
    }

    public const int TRANSPARENT = 1;
    public const uint ETO_OPAQUE = 2;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool GetTextMetricsW(IntPtr dc, out TEXTMETRICW metrics);
    [DllImport("gdi32.dll")] public static extern bool GetTextExtentExPointW(IntPtr dc, char* text, int count, int maxExtent, int* fit, int* dx, SIZE* size);
    [DllImport("gdi32.dll")] public static extern bool ExtTextOutW(IntPtr dc, int x, int y, uint options, RECT* rect, char* text, uint count, int* dx);
    [DllImport("gdi32.dll")] public static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] public static extern uint SetBkColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] public static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] public static extern int SaveDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool RestoreDC(IntPtr dc, int saved);
    [DllImport("gdi32.dll")] public static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);

    public static uint ColorRef(Color c) => (uint)(c.R | (c.G << 8) | (c.B << 16));

    public static void Text(IntPtr dc, int x, int y, string text, int start, int length)
    {
        if (length <= 0) return;
        fixed (char* chars = text) ExtTextOutW(dc, x, y, 0, null, chars + start, (uint)length, null);
    }

    /// <summary>Fills a rectangle with a solid colour.</summary>
    public static void Fill(IntPtr dc, int x, int y, int width, int height, Color color)
    {
        if (width <= 0 || height <= 0) return;
        var rect = new RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
        SetBkColor(dc, ColorRef(color));
        ExtTextOutW(dc, 0, 0, ETO_OPAQUE, &rect, null, 0, null);
    }
}
