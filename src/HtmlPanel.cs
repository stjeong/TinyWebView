using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using TinyWebViewClient;

namespace TinyWebView;

/// <summary>
/// The viewer control: shows one HTML document, scrolls it, selects and copies text, finds text and
/// reports clicked links. With a foreign parent HWND it is a child window of another process and
/// talks to that host through <see cref="TinyWebViewProtocol"/>.
/// </summary>
internal sealed partial class HtmlPanel : Control
{
    private readonly IntPtr _foreignParent;
    private readonly FontCache _fonts = new();
    private readonly Layout _layout;
    private readonly Theme _theme = new();
    private readonly System.Windows.Forms.Timer _parentWatch = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _relayoutTimer = new() { Interval = 80 };
    private readonly System.Windows.Forms.Timer _dragScroll = new() { Interval = 40 };
    private readonly FindBar _findBar;

    private HtmlDocument? _document;
    private Uri? _baseUri;
    private ImageStore? _images;
    private BoxBuilder? _builder;
    private Box? _root;
    private float _zoom = 1, _scale = 1;
    private int _scrollY, _docHeight;
    private bool _inLayout, _barShown;
    private string _lastReport = "\0", _status = "";

    /// <summary>The host asked to close, or the host's window is gone.</summary>
    public event EventHandler? CloseRequested;
    /// <summary>Raised when not embedded; an embedded view tells its host instead.</summary>
    public event Action<string>? LinkClicked;
    public event Action<string>? StatusChanged;

    public HtmlPanel(IntPtr foreignParent = default)
    {
        _foreignParent = foreignParent;
        _layout = new Layout(_fonts);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.Opaque, true);
        TabStop = true;

        _findBar = new FindBar(this) { Visible = false };
        Controls.Add(_findBar);

        _relayoutTimer.Tick += (_, _) =>
        {
            _relayoutTimer.Stop();
            Relayout();
            SendReport();
        };
        _dragScroll.Tick += (_, _) => DragScrollTick();
        if (IsEmbedded)
        {
            _parentWatch.Tick += (_, _) =>
            {
                if (!TinyWebViewProtocol.IsWindow(_foreignParent)) CloseRequested?.Invoke(this, EventArgs.Empty);
            };
            _parentWatch.Start();
        }
    }

    private bool IsEmbedded => _foreignParent != IntPtr.Zero;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= WS_CLIPCHILDREN; // the scroll bar is added when the document needs it
            if (IsEmbedded)
            {
                cp.Parent = _foreignParent;
                cp.Style |= WS_CHILD | WS_CLIPSIBLINGS;
                cp.X = cp.Y = 0;
            }
            return cp;
        }
    }

    // ================= document =================

    public void SetHtml(string html, string? baseUrl)
    {
        _images?.Dispose();
        _baseUri = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ? uri : null;
        _document = HtmlParser.Parse(html);
        if (_document.BaseHref is { } href)
        {
            if (_baseUri != null ? Uri.TryCreate(_baseUri, href, out var inner) : Uri.TryCreate(href, UriKind.Absolute, out inner)) _baseUri = inner;
        }
        _images = new ImageStore(_baseUri?.IsFile == true, _ =>
        {
            // Pictures arrive one by one; lay out once for a burst of them.
            _relayoutTimer.Stop();
            _relayoutTimer.Start();
        });
        _scrollY = 0;
        _lastReport = "\0";
        _findBar.Reset();
        Rebuild();
    }

    public void SetTheme(bool dark, Color back, Color text)
    {
        _theme.Dark = dark;
        _theme.Back = back;
        _theme.Text = text;
        if (IsHandleCreated) _ = SetWindowTheme(Handle, dark ? "DarkMode_Explorer" : null, null);
        _findBar.ApplyTheme(_theme);
        Rebuild(); // the colours are part of the computed styles
        Invalidate();
    }

    private void Rebuild()
    {
        if (_document == null || _images == null) return;
        _builder = new BoxBuilder(_theme, _images, _baseUri);
        _root = _builder.Build(_document.Body);
        _anchor = _focus = null;
        _hasSelection = false;
        _matches.Clear();
        Relayout();
        SendReport();
    }

    /// <summary>Tells the host what the document contains that this viewer cannot show.</summary>
    private void SendReport()
    {
        if (_builder == null || _images == null) return;
        var codes = new SortedSet<string>(_builder.Unsupported);
        if (_images.Pending == 0 && _images.Failed > 0) codes.Add("image");
        if (_builder.TextLength == 0 && _builder.ImageCount == 0 && _document!.Body.Children.Count > 0) codes.Add("empty");
        string report = string.Join(",", codes);
        if (report == _lastReport) return;
        _lastReport = report;
        Notify(TinyWebViewProtocol.Report, report);
    }

    private void Notify(int code, string text)
    {
        if (IsEmbedded && IsHandleCreated) TinyWebViewProtocol.Send(_foreignParent, Handle, code, text, 1000);
    }

    // ================= layout and scrolling =================

    private void Relayout()
    {
        if (_root == null || !IsHandleCreated || _inLayout || Width < 4 || Height < 4) return;
        _inLayout = true;
        try
        {
            var anchor = ScrollAnchor();
            uint dpi = TinyWebViewProtocol.GetDpiForWindow(Handle);
            if (dpi == 0) dpi = 96;
            _scale = dpi / 96f * _zoom;
            int full = Width, height = Height, bar = GetSystemMetricsForDpi(SM_CXVSCROLL, dpi);

            // The vertical scroll bar takes width, and the width decides whether it is needed.
            bool need = _barShown && _docHeight > height * 1.5f;
            _layout.Run(_root, Math.Max(40, full - (need ? bar : 0)), _scale);
            if (!need && _root.H > height)
            {
                need = true;
                _layout.Run(_root, Math.Max(40, full - bar), _scale);
            }
            else if (need && _root.H <= height)
            {
                need = false;
                _layout.Run(_root, full, _scale);
            }
            _docHeight = (int)Math.Ceiling(_root.H);
            if (need != _barShown)
            {
                _barShown = need;
                ShowScrollBar(Handle, SB_VERT, need);
            }

            if (anchor is var (item, start, delta))
            {
                foreach (var frag in _layout.Frags)
                    if (frag.Item == item && frag.Start + Math.Max(1, frag.Length) > start)
                    {
                        _scrollY = (int)Math.Round(frag.AbsY + delta);
                        break;
                    }
            }
            ResolveSelection();
            if (_findBar.Visible) RunFind(false);
            UpdateScroll();
            _findBar.Place(_scale / _zoom);
        }
        finally { _inLayout = false; }
        Invalidate();
    }

    /// <summary>The first text on screen and how far it is scrolled, so a new layout can keep it in place.</summary>
    private (InlineItem Item, int Start, float Delta)? ScrollAnchor()
    {
        if (_scrollY <= 0) return null;
        foreach (var frag in _layout.Frags)
            if (frag.AbsY + frag.H > _scrollY) return (frag.Item, frag.Start, _scrollY - frag.AbsY);
        return null;
    }

    private int MaxScroll => Math.Max(0, _docHeight - ClientSize.Height);

    private void UpdateScroll()
    {
        _scrollY = Math.Clamp(_scrollY, 0, MaxScroll);
        if (!IsHandleCreated) return;
        var info = new SCROLLINFO
        {
            cbSize = Marshal.SizeOf<SCROLLINFO>(), fMask = SIF_RANGE | SIF_PAGE | SIF_POS,
            nMin = 0, nMax = Math.Max(0, _docHeight - 1), nPage = ClientSize.Height, nPos = _scrollY,
        };
        SetScrollInfo(Handle, SB_VERT, ref info, true);
    }

    private void ScrollTo(int y)
    {
        y = Math.Clamp(y, 0, MaxScroll);
        if (y == _scrollY) return;
        _scrollY = y;
        UpdateScroll();
        Invalidate();
    }

    private int LineStep => (int)Math.Round(40 * _scale);
    private int PageStep => Math.Max(LineStep, ClientSize.Height - LineStep);

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_inLayout) return;
        Relayout();
        _findBar.Place(_scale / _zoom);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _barShown = false;
        if (_theme.Dark) _ = SetWindowTheme(Handle, "DarkMode_Explorer", null);
        if (IsEmbedded) TinyWebViewProtocol.PostMessage(_foreignParent, TinyWebViewProtocol.WM_CHILD_READY, Handle, IntPtr.Zero);
        Relayout();
    }

    // The host's window may move to a monitor with another scale; this window is told afterwards.
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Relayout();
    }

    private void SetZoom(float zoom)
    {
        zoom = Math.Clamp(MathF.Round(zoom * 20) / 20, 0.5f, 3f);
        if (zoom == _zoom) return;
        _zoom = zoom;
        Relayout();
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case TinyWebViewProtocol.WM_CLOSE when IsEmbedded:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;

            case TinyWebViewProtocol.WM_COPYDATA:
                // Commands come from the host only.
                if (IsEmbedded && m.WParam != _foreignParent && GetAncestor(m.WParam, GA_ROOT) != GetAncestor(_foreignParent, GA_ROOT)) break;
                var (command, text) = TinyWebViewProtocol.Read(m.LParam);
                m.Result = HandleCommand(command, text) ? 1 : 0;
                return;

            case WM_VSCROLL:
                switch ((int)m.WParam & 0xFFFF)
                {
                    case SB_LINEUP: ScrollTo(_scrollY - LineStep); break;
                    case SB_LINEDOWN: ScrollTo(_scrollY + LineStep); break;
                    case SB_PAGEUP: ScrollTo(_scrollY - PageStep); break;
                    case SB_PAGEDOWN: ScrollTo(_scrollY + PageStep); break;
                    case SB_TOP: ScrollTo(0); break;
                    case SB_BOTTOM: ScrollTo(MaxScroll); break;
                    case SB_THUMBTRACK or SB_THUMBPOSITION:
                        var info = new SCROLLINFO { cbSize = Marshal.SizeOf<SCROLLINFO>(), fMask = SIF_TRACKPOS };
                        GetScrollInfo(Handle, SB_VERT, ref info);
                        ScrollTo(info.nTrackPos);
                        break;
                }
                return;

            case WM_MOUSEHWHEEL:
                if (ScrollerAt(PointToClient(Cursor.Position)) is { } wide)
                    ScrollBox(wide, wide.ScrollX + (short)((long)m.WParam >> 16) / 120f * LineStep * 2);
                m.Result = 1;
                return;
        }
        base.WndProc(ref m);
    }

    private bool HandleCommand(int command, string text)
    {
        switch (command)
        {
            case TinyWebViewProtocol.SetHtml:
                int newline = text.IndexOf('\n');
                if (newline < 0) return false;
                SetHtml(text[(newline + 1)..], text[..newline].Trim());
                return true;
            case TinyWebViewProtocol.SetTheme:
                var parts = text.Split(';');
                if (parts.Length < 3 || !StyleResolver.TryColor(parts[1], out var back) || !StyleResolver.TryColor(parts[2], out var fore)) return false;
                SetTheme(parts[0] == "dark", back, fore);
                return true;
            case TinyWebViewProtocol.Command:
                return Execute(text);
            default:
                return false; // a command of a newer host: refused, not ignored
        }
    }

    public bool Execute(string command)
    {
        switch (command)
        {
            case "copy": CopySelection(); return true;
            case "selectall": SelectAll(); return true;
            case "find": ShowFind(); return true;
            case "top": ScrollTo(0); return true;
            default:
                if (command.StartsWith("zoom:") && float.TryParse(command.AsSpan(5), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float zoom))
                {
                    SetZoom(zoom);
                    return true;
                }
                return false;
        }
    }

    // ================= keyboard =================

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Keys typed into the find box arrive here as well.
        if (msg.HWnd != Handle) return base.ProcessCmdKey(ref msg, keyData);
        if (HandleKey(keyData)) return true;
        if (IsEmbedded)
        {
            // Not a key of the viewer: the host gets it, so its shortcuts and menus work while the
            // viewer has the keyboard.
            TinyWebViewProtocol.PostMessage(_foreignParent, (uint)msg.Msg, msg.WParam, msg.LParam);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool HandleKey(Keys key)
    {
        switch (key)
        {
            case Keys.Down: ScrollTo(_scrollY + LineStep); return true;
            case Keys.Up: ScrollTo(_scrollY - LineStep); return true;
            case Keys.PageDown or Keys.Space: ScrollTo(_scrollY + PageStep); return true;
            case Keys.PageUp or (Keys.Shift | Keys.Space): ScrollTo(_scrollY - PageStep); return true;
            case Keys.Home or (Keys.Control | Keys.Home): ScrollTo(0); return true;
            case Keys.End or (Keys.Control | Keys.End): ScrollTo(MaxScroll); return true;
            case Keys.Control | Keys.A: SelectAll(); return true;
            case Keys.Control | Keys.C or (Keys.Control | Keys.Insert): CopySelection(); return true;
            case Keys.Control | Keys.F: ShowFind(); return true;
            case Keys.F3: FindNext(true); return _findBar.Visible;
            case Keys.Shift | Keys.F3: FindNext(false); return _findBar.Visible;
            case Keys.Control | Keys.Oemplus or (Keys.Control | Keys.Add): SetZoom(_zoom + 0.1f); return true;
            case Keys.Control | Keys.OemMinus or (Keys.Control | Keys.Subtract): SetZoom(_zoom - 0.1f); return true;
            case Keys.Control | Keys.D0 or (Keys.Control | Keys.NumPad0): SetZoom(1); return true;
            case Keys.Escape:
                if (_findBar.Visible)
                {
                    HideFind();
                    return true;
                }
                return false;
            default: return false;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0) SetZoom(_zoom + (e.Delta > 0 ? 0.1f : -0.1f));
        else if ((ModifierKeys & Keys.Shift) != 0 && ScrollerAt(e.Location) is { } wide) ScrollBox(wide, wide.ScrollX - e.Delta / 120f * LineStep * 2);
        else ScrollTo(_scrollY - (int)Math.Round(e.Delta / 120f * LineStep * 2.5f));
        base.OnMouseWheel(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _parentWatch.Dispose();
            _relayoutTimer.Dispose();
            _dragScroll.Dispose();
            _images?.Dispose();
            _fonts.Dispose();
        }
        base.Dispose(disposing);
    }

    // ================= painting =================

    private Graphics _g = null!;
    private IntPtr _dc, _dcFont;
    private uint _dcColor;
    private Rectangle _clip;
    private readonly List<Box> _floats = new();

    private float ScrollOf(Box? scroller)
    {
        float sum = 0;
        for (; scroller != null; scroller = scroller.Scroller) sum += scroller.ScrollX;
        return sum;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var back = new SolidBrush(_theme.Back)) g.FillRectangle(back, e.ClipRectangle);
        if (_root == null) return;
        _g = g;
        _clip = e.ClipRectangle;
        PaintBox(_root, 0);
        // Floats lie on top of the backgrounds of the blocks they reach into.
        for (int i = 0; i < _floats.Count; i++) PaintBox(_floats[i], 0);
        _floats.Clear();

        // Text is drawn with GDI, the way it was measured.
        _dc = g.GetHdc();
        try
        {
            Gdi.SetBkMode(_dc, Gdi.TRANSPARENT);
            _dcFont = IntPtr.Zero;
            _dcColor = uint.MaxValue;
            PaintBox(_root, 1);
        }
        finally { g.ReleaseHdc(_dc); }
    }

    private void Fill(Color color, float x, float y, float width, float height)
    {
        if (color.A == 0 || width <= 0 || height <= 0) return;
        using var brush = new SolidBrush(color);
        _g.FillRectangle(brush, x, y, width, height);
    }

    private void UseFont(GdiFont font)
    {
        if (_dcFont == font.Handle) return;
        Gdi.SelectObject(_dc, font.Handle);
        _dcFont = font.Handle;
    }

    private void UseColor(Color color)
    {
        uint value = Gdi.ColorRef(color);
        if (_dcColor == value) return;
        Gdi.SetTextColor(_dc, value);
        _dcColor = value;
    }

    /// <summary>pass 0: backgrounds, borders, pictures and selection, with GDI+. pass 1: text, with GDI.</summary>
    private void PaintBox(Box b, int pass)
    {
        float fx = b.AbsX - ScrollOf(b.Scroller), fy = b.AbsY - _scrollY;
        int x = (int)MathF.Round(fx), y = (int)MathF.Round(fy), w = (int)MathF.Round(b.W), h = (int)MathF.Round(b.H);
        var s = b.Style;

        // Floats may hang out of the bottom of their block, so only what lies above is skipped early.
        if (y > _clip.Bottom) return;
        bool visible = y + h >= _clip.Top;

        if (pass == 0 && visible)
        {
            Fill(s.Back, x, y, w, h);
            if (s.BorderColor is { } colors)
            {
                Fill(colors[0], x, y, w, b.BT);
                Fill(colors[2], x, y + h - b.BB, w, b.BB);
                Fill(colors[3], x, y, b.BL, h);
                Fill(colors[1], x + w - b.BR, y, b.BR, h);
            }
            if (b.Kind == BoxKind.Image)
            {
                int ix = x + (int)(b.BL + b.PL), iy = y + (int)(b.BT + b.PT);
                int iw = w - (int)(b.BL + b.BR + b.PL + b.PR), ih = h - (int)(b.BT + b.BB + b.PT + b.PB);
                if (b.Image?.Bitmap != null) ImageStore.Draw(_g, b.Image, ix, iy, iw, ih);
                else if (iw > 2 && ih > 2 && !string.IsNullOrWhiteSpace(b.Alt))
                {
                    using var pen = new Pen(_theme.Rule) { DashStyle = DashStyle.Dot };
                    _g.DrawRectangle(pen, ix, iy, iw - 1, ih - 1);
                }
            }
            if (b.Kind == BoxKind.Table && b.Grid > 0)
            {
                float line = Math.Max(1, MathF.Round(b.Grid * _scale));
                foreach (var cell in b.Children!)
                {
                    if (cell.Kind != BoxKind.Cell) continue;
                    float cx = MathF.Round(x + cell.X) - line, cy = MathF.Round(y + cell.Y) - line, cw = MathF.Round(cell.W) + 2 * line, ch = MathF.Round(cell.H) + 2 * line;
                    Fill(_theme.Rule, cx, cy, cw, line);
                    Fill(_theme.Rule, cx, cy + ch - line, cw, line);
                    Fill(_theme.Rule, cx, cy, line, ch);
                    Fill(_theme.Rule, cx + cw - line, cy, line, ch);
                }
            }
        }
        if (visible && b.Marker != null) PaintMarker(b, x, pass);
        if (pass == 1 && visible && b.Kind == BoxKind.Image && b.Image?.Bitmap == null && !string.IsNullOrWhiteSpace(b.Alt) && w > 4)
        {
            var font = _fonts.Get(s, _scale);
            UseFont(font);
            UseColor(_theme.Muted);
            int saved = Gdi.SaveDC(_dc);
            Gdi.IntersectClipRect(_dc, x, y, x + w, y + h);
            Gdi.Text(_dc, x + (int)(b.BL + b.PL + 5 * _scale), y + (int)(b.BT + b.PT + 3 * _scale), b.Alt!, 0, b.Alt!.Length);
            Gdi.RestoreDC(_dc, saved);
            _dcFont = IntPtr.Zero;
            _dcColor = uint.MaxValue;
        }

        // Content wider than the box is cut at its edges and scrolls inside.
        bool clipped = b.ScrollMax > 0;
        GraphicsState? state = null;
        int savedDc = 0;
        if (clipped)
        {
            var inner = new Rectangle(x + (int)b.BL, y + (int)b.BT, w - (int)(b.BL + b.BR), h - (int)(b.BT + b.BB + b.BarHeight));
            if (pass == 0)
            {
                state = _g.Save();
                _g.SetClip(inner, CombineMode.Intersect);
            }
            else
            {
                savedDc = Gdi.SaveDC(_dc);
                Gdi.IntersectClipRect(_dc, inner.Left, inner.Top, inner.Right, inner.Bottom);
            }
        }

        if (b.Lines != null)
        {
            foreach (var line in b.Lines)
            {
                float top = b.AbsY + line.Y - _scrollY;
                if (top > _clip.Bottom) break;
                if (top + line.Height < _clip.Top) continue;
                foreach (var frag in line.Frags) PaintFrag(frag, pass);
            }
        }
        if (b.Children != null)
            foreach (var child in b.Children) PaintBox(child, pass);
        if (b.Inlines != null)
        {
            foreach (var item in b.Inlines)
            {
                if (item.Kind != ItemKind.Float) continue; // inline boxes are painted with their line
                if (pass == 0) _floats.Add(item.Box!);
                else PaintBox(item.Box!, pass);
            }
        }

        if (clipped)
        {
            if (pass == 0)
            {
                _g.Restore(state!);
                var (track, thumb) = BarRects(b);
                Fill(Color.FromArgb(40, _theme.Thumb), track.X, track.Y, track.Width, track.Height);
                Fill(_theme.Thumb, thumb.X, thumb.Y, thumb.Width, thumb.Height);
            }
            else
            {
                Gdi.RestoreDC(_dc, savedDc);
                _dcFont = IntPtr.Zero;
                _dcColor = uint.MaxValue;
            }
        }
    }

    /// <summary>The scroll bar of a box that scrolls sideways, in window coordinates.</summary>
    private (RectangleF Track, RectangleF Thumb) BarRects(Box b)
    {
        float x = b.AbsX - ScrollOf(b.Scroller) + b.BL, y = b.AbsY - _scrollY + b.H - b.BB - b.BarHeight;
        float width = b.W - b.BL - b.BR, total = width + b.ScrollMax;
        float thumbWidth = Math.Max(20 * _scale, width * width / total);
        float thumbX = b.ScrollMax <= 0 ? 0 : (width - thumbWidth) * b.ScrollX / b.ScrollMax;
        float inset = MathF.Round(2 * _scale);
        return (new RectangleF(x, y, width, b.BarHeight), new RectangleF(x + thumbX, y + inset, thumbWidth, b.BarHeight - 2 * inset));
    }

    private void PaintMarker(Box b, int x, int pass)
    {
        var s = b.Style;
        var font = _fonts.Get(s, _scale);
        // On the base line of the item's first line of text.
        float baseline = b.AbsY - _scrollY + b.BT + b.PT + font.Ascent + (s.LineHeight > 0 ? (s.LineHeight * s.FontSize * _scale - font.Height) / 2 : 0);
        for (var box = b; box != null; box = box.Children is { Count: > 0 } children ? children[0] : null)
        {
            if (box.Lines is not { Count: > 0 } lines) continue;
            baseline = box.AbsY - _scrollY + lines[0].Y + lines[0].Baseline;
            break;
        }
        float right = x - 7 * _scale;
        if (b.Marker is "Disc" or "Circle" or "Square")
        {
            if (pass != 0) return;
            float size = MathF.Round(s.FontSize * _scale * 0.36f), top = baseline - s.FontSize * _scale * 0.34f - size / 2;
            var mode = _g.SmoothingMode;
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(s.Color);
            using var pen = new Pen(s.Color, Math.Max(1, _scale));
            if (b.Marker == "Disc") _g.FillEllipse(brush, right - size, top, size, size);
            else if (b.Marker == "Circle") _g.DrawEllipse(pen, right - size, top, size, size);
            else _g.FillRectangle(brush, right - size, top, size, size);
            _g.SmoothingMode = mode;
            return;
        }
        if (pass != 1) return;
        UseFont(font);
        UseColor(s.Color);
        int width = _fonts.Width(font, b.Marker!);
        Gdi.Text(_dc, (int)MathF.Round(right - width), (int)MathF.Round(baseline - font.Ascent), b.Marker!, 0, b.Marker!.Length);
    }

    private void PaintFrag(Frag frag, int pass)
    {
        var item = frag.Item;
        if (item.Kind != ItemKind.Text)
        {
            PaintBox(item.Box!, pass);
            return;
        }
        if (frag.Length == 0) return;
        float fx = frag.AbsX - ScrollOf(frag.Scroller), fy = frag.AbsY - _scrollY;
        int x = (int)MathF.Round(fx), y = (int)MathF.Round(fy);
        var s = item.Style;
        int[] cum = item.Cum!;

        if (pass == 0)
        {
            Fill(s.InlineBack, x, y, frag.W, frag.H);
            foreach (var (index, start, length, current) in MatchesOn(frag))
                Fill(current ? _theme.Selection : _theme.FindMark, x + cum[start] - cum[frag.Start], y, cum[start + length] - cum[start], frag.H);
            if (_hasSelection && frag.Index >= _from.Frag && frag.Index <= _to.Frag)
            {
                int from = frag.Index == _from.Frag ? Math.Max(_from.Pos, frag.Start) : frag.Start;
                int to = frag.Index == _to.Frag ? Math.Min(_to.Pos, frag.Start + frag.Length) : frag.Start + frag.Length;
                if (to > from) Fill(_theme.Selection, x + cum[from] - cum[frag.Start], y, cum[to] - cum[from], frag.H);
            }
            return;
        }

        var font = item.Font!;
        UseFont(font);
        UseColor(s.Color);
        Gdi.Text(_dc, x, y, item.Text, frag.Start, frag.Length);
        if (s.Underline || s.Strike)
        {
            int thickness = Math.Max(1, (int)MathF.Round(s.FontSize * _scale / 14f));
            int width = (int)MathF.Round(frag.W);
            if (s.Underline) Gdi.Fill(_dc, x, y + font.Ascent + thickness, width, thickness, s.Color);
            if (s.Strike) Gdi.Fill(_dc, x, y + (int)(font.Ascent * 0.68f), width, thickness, s.Color);
        }
    }

    // ================= native =================

    private const int WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x04000000, WS_CLIPCHILDREN = 0x02000000;
    private const int WM_VSCROLL = 0x0115, WM_MOUSEHWHEEL = 0x020E;
    private const int SB_VERT = 1, SB_LINEUP = 0, SB_LINEDOWN = 1, SB_PAGEUP = 2, SB_PAGEDOWN = 3, SB_THUMBPOSITION = 4, SB_THUMBTRACK = 5, SB_TOP = 6, SB_BOTTOM = 7;
    private const int SIF_RANGE = 1, SIF_PAGE = 2, SIF_POS = 4, SIF_TRACKPOS = 16;
    private const int SM_CXVSCROLL = 2;
    private const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SCROLLINFO
    {
        public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos;
    }

    [DllImport("user32.dll")] private static extern int SetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info, bool redraw);
    [DllImport("user32.dll")] private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);
    [DllImport("user32.dll")] private static extern bool ShowScrollBar(IntPtr hwnd, int bar, bool show);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? ids);
}
