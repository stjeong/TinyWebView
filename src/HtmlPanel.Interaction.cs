using System.Text;
using TinyWebViewClient;

namespace TinyWebView;

// Selection, copy, find, links and the mouse.
internal sealed partial class HtmlPanel
{
    // The selection survives a new layout: it is kept as positions in the text, and the fragments
    // they fall into are looked up again (_from, _to).
    private (InlineItem Item, int Pos)? _anchor, _focus;
    private (int Frag, int Pos) _from, _to;
    private bool _hasSelection;

    private bool _selecting, _moved;
    private Point _downPoint;
    private Box? _dragBox;
    private float _dragOffset;

    // ================= hit testing =================

    /// <summary>The text position nearest to a point of the window.</summary>
    private (InlineItem Item, int Pos)? CaretAt(Point p)
    {
        Frag? best = null;
        float bestScore = float.MaxValue;
        float docY = p.Y + _scrollY;
        foreach (var frag in _layout.Frags)
        {
            if (frag.Item.Kind != ItemKind.Text || frag.Length == 0) continue;
            float top = frag.AbsY - (frag.Y - frag.Line.Y), bottom = top + frag.Line.Height;
            float x = frag.AbsX - ScrollOf(frag.Scroller);
            float dy = docY < top ? top - docY : docY >= bottom ? docY - bottom : 0;
            float dx = p.X < x ? x - p.X : p.X > x + frag.W ? p.X - (x + frag.W) : 0;
            float score = dy * 10000 + dx;
            if (score < bestScore)
            {
                bestScore = score;
                best = frag;
            }
        }
        if (best == null) return null;

        int[] cum = best.Item.Cum!;
        float target = p.X - (best.AbsX - ScrollOf(best.Scroller)) + cum[best.Start];
        int pos = best.Start;
        while (pos < best.Start + best.Length && (cum[pos] + cum[pos + 1]) / 2f < target) pos++;
        if (pos > best.Start && pos < best.Start + best.Length && char.IsLowSurrogate(best.Item.Text[pos])) pos++;
        return (best.Item, pos);
    }

    /// <summary>The fragment (text or picture) exactly under a point.</summary>
    private Frag? FragAt(Point p)
    {
        float docY = p.Y + _scrollY;
        foreach (var frag in _layout.Frags)
        {
            float x = frag.AbsX - ScrollOf(frag.Scroller);
            if (p.X >= x && p.X < x + frag.W && docY >= frag.AbsY && docY < frag.AbsY + frag.H) return frag;
        }
        return null;
    }

    private Element? LinkAt(Point p)
    {
        if (FragAt(p) is { } frag) return frag.Item.Style.Link;
        return _root == null ? null : ImageLinkAt(_root, p);
    }

    /// <summary>Pictures that are blocks of their own are not on a line; they are found in the tree.</summary>
    private Element? ImageLinkAt(Box b, Point p)
    {
        float x = b.AbsX - ScrollOf(b.Scroller), y = b.AbsY - _scrollY;
        if (b.Kind == BoxKind.Image) return p.X >= x && p.X < x + b.W && p.Y >= y && p.Y < y + b.H ? b.Style.Link : null;
        if (b.Children != null)
            foreach (var child in b.Children)
                if (ImageLinkAt(child, p) is { } link) return link;
        if (b.Inlines != null)
            foreach (var item in b.Inlines)
                if (item.Kind == ItemKind.Float && ImageLinkAt(item.Box!, p) is { } link) return link;
        return null;
    }

    private Box? ScrollerAt(Point p)
    {
        Box? found = null;
        foreach (var b in _layout.Scrollers)
        {
            float x = b.AbsX - ScrollOf(b.Scroller), y = b.AbsY - _scrollY;
            if (p.X >= x && p.X < x + b.W && p.Y >= y && p.Y < y + b.H) found = b; // the innermost comes last
        }
        return found;
    }

    private void ScrollBox(Box b, float value)
    {
        value = Math.Clamp(value, 0, b.ScrollMax);
        if (value == b.ScrollX) return;
        b.ScrollX = value;
        Invalidate();
    }

    // ================= selection =================

    private (int Frag, int Pos)? Locate((InlineItem Item, int Pos) caret)
    {
        (int Frag, int Pos)? after = null;
        foreach (var frag in _layout.Frags)
        {
            if (frag.Item != caret.Item) continue;
            if (caret.Pos >= frag.Start && caret.Pos <= frag.Start + frag.Length) return (frag.Index, caret.Pos);
            // The position fell on a space that a line wrap removed: the next fragment starts there.
            if (after == null && frag.Start > caret.Pos) after = (frag.Index, frag.Start);
        }
        return after;
    }

    private void ResolveSelection()
    {
        _hasSelection = false;
        if (_anchor is not { } anchor || _focus is not { } focus) return;
        if (Locate(anchor) is not { } a || Locate(focus) is not { } f || a == f) return;
        bool forward = a.Frag < f.Frag || (a.Frag == f.Frag && a.Pos < f.Pos);
        _from = forward ? a : f;
        _to = forward ? f : a;
        _hasSelection = true;
    }

    private void SelectAll()
    {
        Frag? first = null, last = null;
        foreach (var frag in _layout.Frags)
        {
            if (frag.Item.Kind != ItemKind.Text || frag.Length == 0) continue;
            first ??= frag;
            last = frag;
        }
        if (first == null || last == null) return;
        _anchor = (first.Item, first.Start);
        _focus = (last.Item, last.Start + last.Length);
        ResolveSelection();
        Invalidate();
    }

    /// <summary>What separates two fragments in copied or searched text.</summary>
    private static string Separator(Frag a, Frag b)
    {
        if (a.Line == b.Line) return "";
        if (a.Line.Block == b.Line.Block) return !a.Line.Wrapped ? "\n" : a.Line.SpaceDropped ? " " : "";
        Box? cellA = CellOf(a.Line.Block), cellB = CellOf(b.Line.Block);
        return cellA != null && cellB != null && cellA != cellB && cellA.Up == cellB.Up && cellA.Row == cellB.Row ? "\t" : "\n";
    }

    private static Box? CellOf(Box? b)
    {
        for (; b != null; b = b.Up)
            if (b.Kind == BoxKind.Cell) return b;
        return null;
    }

    private void CopySelection()
    {
        if (!_hasSelection) return;
        var sb = new StringBuilder();
        Frag? previous = null;
        for (int i = _from.Frag; i <= _to.Frag && i < _layout.Frags.Count; i++)
        {
            var frag = _layout.Frags[i];
            if (frag.Item.Kind != ItemKind.Text || frag.Length == 0) continue;
            int from = i == _from.Frag ? Math.Max(_from.Pos, frag.Start) : frag.Start;
            int to = i == _to.Frag ? Math.Min(_to.Pos, frag.Start + frag.Length) : frag.Start + frag.Length;
            if (to <= from) continue;
            if (previous != null) sb.Append(Separator(previous, frag));
            sb.Append(frag.Item.Text, from, to - from);
            previous = frag;
        }
        if (sb.Length == 0) return;
        try { Clipboard.SetText(sb.ToString().Replace("\u200B", "").Replace("\n", "\r\n")); }
        catch (System.Runtime.InteropServices.ExternalException) { /* the clipboard is held by another program */ }
    }

    // ================= mouse =================

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Right)
        {
            ShowContextMenu(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        // The bar of a box that scrolls sideways.
        foreach (var b in _layout.Scrollers)
        {
            var (track, thumb) = BarRects(b);
            if (!track.Contains(e.Location)) continue;
            if (!thumb.Contains(e.Location)) ScrollBox(b, b.ScrollX + (e.X < thumb.X ? -1 : 1) * (b.W - b.BL - b.BR) * 0.8f);
            else
            {
                _dragBox = b;
                _dragOffset = e.X - thumb.X;
            }
            return;
        }

        _downPoint = e.Location;
        _moved = false;
        _selecting = true;
        var caret = CaretAt(e.Location);
        if (e.Clicks >= 2 && caret is { } c)
        {
            // Double click: the word.
            string text = c.Item.Text;
            int left = Math.Min(c.Pos, text.Length), right = left;
            while (left > 0 && char.IsLetterOrDigit(text[left - 1])) left--;
            while (right < text.Length && char.IsLetterOrDigit(text[right])) right++;
            _anchor = (c.Item, left);
            _focus = (c.Item, right);
            _selecting = false;
            _moved = true;
        }
        else if ((ModifierKeys & Keys.Shift) != 0 && _anchor != null) _focus = caret;
        else _anchor = _focus = caret;
        ResolveSelection();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragBox is { } box)
        {
            float width = box.W - box.BL - box.BR, total = width + box.ScrollMax;
            float thumbWidth = Math.Max(20 * _scale, width * width / total);
            float x = e.X - _dragOffset - (box.AbsX - ScrollOf(box.Scroller) + box.BL);
            ScrollBox(box, width - thumbWidth <= 0 ? 0 : x * box.ScrollMax / (width - thumbWidth));
            return;
        }
        if (_selecting)
        {
            var drag = SystemInformation.DragSize;
            if (!_moved && Math.Abs(e.X - _downPoint.X) < drag.Width && Math.Abs(e.Y - _downPoint.Y) < drag.Height) return;
            _moved = true;
            _focus = CaretAt(e.Location);
            ResolveSelection();
            _dragScroll.Enabled = e.Y < 0 || e.Y >= ClientSize.Height;
            Invalidate();
            return;
        }

        var link = LinkAt(e.Location);
        Cursor = link != null ? Cursors.Hand : FragAt(e.Location) is { Item.Kind: ItemKind.Text } ? Cursors.IBeam : Cursors.Default;
        SetStatus(link != null ? _builder?.Resolve(link.Attr("href")) ?? "" : "");
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragScroll.Stop();
        if (_dragBox != null)
        {
            _dragBox = null;
            return;
        }
        if (e.Button != MouseButtons.Left || !_selecting) return;
        _selecting = false;
        if (!_moved && LinkAt(e.Location) is { } link) OpenLink(link.Attr("href"));
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        // The button was released somewhere this window was not told about.
        _selecting = false;
        _dragBox = null;
        _dragScroll.Stop();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetStatus("");
    }

    /// <summary>While the mouse is dragged outside the window, the page follows it.</summary>
    private void DragScrollTick()
    {
        if (!_selecting)
        {
            _dragScroll.Stop();
            return;
        }
        var p = PointToClient(Cursor.Position);
        if (p.Y < 0) ScrollTo(_scrollY - LineStep);
        else if (p.Y >= ClientSize.Height) ScrollTo(_scrollY + LineStep);
        _focus = CaretAt(new Point(p.X, Math.Clamp(p.Y, 0, ClientSize.Height - 1)));
        ResolveSelection();
        Invalidate();
    }

    private void SetStatus(string text)
    {
        if (text == _status) return;
        _status = text;
        if (IsEmbedded) Notify(TinyWebViewProtocol.StatusText, text);
        else StatusChanged?.Invoke(text);
    }

    private void OpenLink(string? href)
    {
        if (string.IsNullOrWhiteSpace(href)) return;
        href = href.Trim();
        if (href.StartsWith('#'))
        {
            ScrollToAnchor(href[1..]);
            return;
        }
        if (_builder?.Resolve(href) is not { } url) return;
        if (IsEmbedded) Notify(TinyWebViewProtocol.LinkClicked, url);
        else LinkClicked?.Invoke(url);
    }

    /// <summary>Scrolls to the element with this id or name: links within the page (footnotes).</summary>
    private void ScrollToAnchor(string id)
    {
        if (id.Length == 0 || _root == null)
        {
            ScrollTo(0);
            return;
        }
        static bool Named(Element? e, string id) => e != null && (e.Attr("id") == id || e.Attr("name") == id);
        foreach (var frag in _layout.Frags)
        {
            if (!Named(frag.Item.Style.Link, id) && !Named(frag.Item.Box?.El, id) && !Named(frag.Line.Block.El, id)) continue;
            ScrollTo((int)frag.AbsY - LineStep / 2);
            return;
        }
    }

    private void ShowContextMenu(Point location)
    {
        var link = LinkAt(location);
        string? url = link == null ? null : _builder?.Resolve(link.Attr("href"));
        var menu = new ContextMenuStrip();
        if (_theme.Dark)
        {
            menu.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
            menu.ForeColor = Color.FromArgb(230, 230, 230);
        }
        menu.Items.Add(new ToolStripMenuItem("복사(&C)", null, (_, _) => CopySelection()) { Enabled = _hasSelection, ShortcutKeyDisplayString = "Ctrl+C" });
        menu.Items.Add(new ToolStripMenuItem("모두 선택(&A)", null, (_, _) => SelectAll()) { ShortcutKeyDisplayString = "Ctrl+A" });
        if (url != null)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("링크 열기(&O)", null, (_, _) => OpenLink(link!.Attr("href")));
            menu.Items.Add("링크 주소 복사(&L)", null, (_, _) =>
            {
                try { Clipboard.SetText(url); }
                catch (System.Runtime.InteropServices.ExternalException) { }
            });
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("찾기(&F)...", null, (_, _) => ShowFind()) { ShortcutKeyDisplayString = "Ctrl+F" });
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, location);
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        private static readonly Color Back = Color.FromArgb(43, 43, 43), Highlight = Color.FromArgb(65, 65, 65), Line = Color.FromArgb(80, 80, 80);
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Highlight;
        public override Color MenuItemSelected => Highlight;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Line;
    }

    // ================= find =================

    // Pieces of matches by fragment: a match can run over several fragments (a line wrap, bold text).
    private readonly Dictionary<int, List<(int Start, int Length, int Match)>> _matches = new();
    private readonly List<int> _matchFrags = new(); // the first fragment of each match
    private int _currentMatch = -1;

    private IEnumerable<(int Index, int Start, int Length, bool Current)> MatchesOn(Frag frag)
    {
        if (_matches.Count == 0 || !_matches.TryGetValue(frag.Index, out var pieces)) yield break;
        foreach (var (start, length, match) in pieces) yield return (match, start, length, match == _currentMatch);
    }

    private void ShowFind()
    {
        _findBar.Visible = true;
        _findBar.Place(_scale / _zoom);
        _findBar.FocusBox();
        RunFind(true);
    }

    private void HideFind()
    {
        _findBar.Visible = false;
        _matches.Clear();
        _matchFrags.Clear();
        _currentMatch = -1;
        Focus();
        Invalidate();
    }

    /// <summary>Finds every occurrence of the text in the find box.</summary>
    /// <param name="restart">Start at the first match on or below the current scroll position.</param>
    private void RunFind(bool restart)
    {
        _matches.Clear();
        _matchFrags.Clear();
        string query = _findBar.Query;
        if (query.Length > 0)
        {
            // All text with its separators, and where each fragment starts in it.
            var sb = new StringBuilder();
            var map = new List<(Frag Frag, int Offset)>();
            Frag? previous = null;
            foreach (var frag in _layout.Frags)
            {
                if (frag.Item.Kind != ItemKind.Text || frag.Length == 0) continue;
                if (previous != null) sb.Append(Separator(previous, frag));
                map.Add((frag, sb.Length));
                sb.Append(frag.Item.Text, frag.Start, frag.Length);
                previous = frag;
            }
            string all = sb.ToString();
            int entry = 0;
            for (int at = all.IndexOf(query, StringComparison.CurrentCultureIgnoreCase); at >= 0;
                 at = all.IndexOf(query, at + query.Length, StringComparison.CurrentCultureIgnoreCase))
            {
                int end = at + query.Length, match = _matchFrags.Count;
                while (entry + 1 < map.Count && map[entry + 1].Offset <= at) entry++;
                bool first = true;
                for (int k = entry; k < map.Count && map[k].Offset < end; k++)
                {
                    var (frag, offset) = map[k];
                    int from = Math.Max(at, offset), to = Math.Min(end, offset + frag.Length);
                    if (to <= from) continue;
                    if (!_matches.TryGetValue(frag.Index, out var pieces)) _matches[frag.Index] = pieces = new();
                    pieces.Add((frag.Start + from - offset, to - from, match));
                    if (first) _matchFrags.Add(frag.Index);
                    first = false;
                }
                if (first) _matchFrags.Add(map[entry].Frag.Index); // only separators matched
            }
        }

        if (_matchFrags.Count == 0) _currentMatch = -1;
        else if (restart || _currentMatch < 0)
        {
            _currentMatch = 0;
            for (int i = 0; i < _matchFrags.Count; i++)
                if (_layout.Frags[_matchFrags[i]].AbsY + _layout.Frags[_matchFrags[i]].H > _scrollY)
                {
                    _currentMatch = i;
                    break;
                }
            RevealMatch();
        }
        else _currentMatch = Math.Min(_currentMatch, _matchFrags.Count - 1);
        _findBar.SetCount(_currentMatch + 1, _matchFrags.Count);
        Invalidate();
    }

    private void FindNext(bool forward)
    {
        if (!_findBar.Visible || _matchFrags.Count == 0) return;
        _currentMatch = (_currentMatch + (forward ? 1 : -1) + _matchFrags.Count) % _matchFrags.Count;
        _findBar.SetCount(_currentMatch + 1, _matchFrags.Count);
        RevealMatch();
        Invalidate();
    }

    private void RevealMatch()
    {
        if (_currentMatch < 0) return;
        var frag = _layout.Frags[_matchFrags[_currentMatch]];
        if (frag.AbsY < _scrollY + _findBar.Height || frag.AbsY + frag.H > _scrollY + ClientSize.Height)
            ScrollTo((int)frag.AbsY - ClientSize.Height / 3);
        // Inside a box that scrolls sideways, bring the match into its visible part.
        for (var box = frag.Scroller; box != null; box = box.Scroller)
        {
            float x = frag.AbsX - (box.AbsX + box.BL), visible = box.W - box.BL - box.BR;
            if (x < box.ScrollX || x + frag.W > box.ScrollX + visible) ScrollBox(box, x - visible / 3);
        }
    }

    /// <summary>The small box at the top right that Ctrl+F opens.</summary>
    private sealed class FindBar : Panel
    {
        private readonly HtmlPanel _owner;
        private readonly TextBox _box = new() { BorderStyle = BorderStyle.FixedSingle };
        private readonly Label _count = new() { TextAlign = ContentAlignment.MiddleRight, AutoSize = false };
        private float _fontScale;

        public FindBar(HtmlPanel owner)
        {
            _owner = owner;
            Controls.Add(_box);
            Controls.Add(_count);
            _box.TextChanged += (_, _) => _owner.RunFind(true);
            _box.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape) _owner.HideFind();
                else if (e.KeyCode is Keys.Enter or Keys.F3) _owner.FindNext(!e.Shift);
                else return;
                e.Handled = e.SuppressKeyPress = true;
            };
            ApplyTheme(owner._theme);
        }

        public string Query => _box.Text;

        public void Reset() => SetCount(0, 0);

        public void FocusBox()
        {
            _box.Focus();
            _box.SelectAll();
        }

        public void SetCount(int current, int total) =>
            _count.Text = _box.TextLength == 0 ? "" : total == 0 ? "없음" : $"{current}/{total}";

        public void ApplyTheme(Theme theme)
        {
            BackColor = theme.CodeBack;
            _box.BackColor = theme.Back;
            _box.ForeColor = _count.ForeColor = theme.Text;
            _count.BackColor = theme.CodeBack;
        }

        /// <summary>Sizes and places the bar for the window's scale.</summary>
        public void Place(float scale)
        {
            if (!Visible || scale <= 0) return;
            if (scale != _fontScale)
            {
                _fontScale = scale;
                var old = _box.Font;
                _box.Font = _count.Font = new Font("Segoe UI", 12f * scale, GraphicsUnit.Pixel);
                if (old != DefaultFont) old.Dispose();
            }
            int pad = (int)Math.Round(5 * scale), countWidth = (int)Math.Round(64 * scale);
            int width = Math.Min(_owner.ClientSize.Width, (int)Math.Round(290 * scale));
            SetBounds(Math.Max(0, _owner.ClientSize.Width - width - pad), 0, width, _box.PreferredHeight + 2 * pad);
            _box.SetBounds(pad, pad, Math.Max(10, width - countWidth - 3 * pad), _box.PreferredHeight);
            _count.SetBounds(_box.Right + pad, pad, countWidth, _box.Height);
        }
    }
}
