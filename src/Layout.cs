namespace TinyWebView;

/// <summary>
/// Computes positions and sizes of the box tree for a page width: blocks with collapsing margins,
/// lines of text, floats, tables and boxes that scroll sideways. All results are device pixels.
/// </summary>
internal sealed class Layout
{
    private readonly FontCache _fonts;
    private float _scale = 1;

    public Layout(FontCache fonts) => _fonts = fonts;

    /// <summary>Every text fragment and inline box, in document order. Filled by <see cref="Run"/>.</summary>
    public readonly List<Frag> Frags = new();
    /// <summary>The boxes whose content is wider than they are.</summary>
    public readonly List<Box> Scrollers = new();

    public void Run(Box root, float width, float scale)
    {
        _scale = scale;
        ResolveEdges(root, width);
        LayoutBlock(root, width, null, 0, 0);
        Frags.Clear();
        Scrollers.Clear();
        Place(root, 0, 0, null);
    }

    private float S(float css) => css * _scale;

    /// <summary>A style length in device pixels. Percentages refer to <paramref name="basis"/> (device pixels).</summary>
    private float L(Len len, float basis) => len.IsPercent ? len.Value * basis / 100f : len.Value * _scale;

    private void ResolveEdges(Box b, float containerWidth)
    {
        var s = b.Style;
        b.MT = L(s.M(0), containerWidth); b.MR = L(s.M(1), containerWidth); b.MB = L(s.M(2), containerWidth); b.ML = L(s.M(3), containerWidth);
        b.PT = L(s.P(0), containerWidth); b.PR = L(s.P(1), containerWidth); b.PB = L(s.P(2), containerWidth); b.PL = L(s.P(3), containerWidth);
        b.BT = Border(s.B(0)); b.BR = Border(s.B(1)); b.BB = Border(s.B(2)); b.BL = Border(s.B(3));
    }

    /// <summary>Borders are whole pixels, and a border that exists is at least one.</summary>
    private float Border(float css) => css <= 0 ? 0 : Math.Max(1, MathF.Round(css * _scale));

    // ================= floats =================

    /// <summary>The floats of one block formatting context, in the coordinates of its root box.</summary>
    private sealed class Bfc
    {
        public readonly List<RectangleF> Left = new(), Right = new();
        public float Bottom;
        public bool Any => Left.Count + Right.Count > 0;
    }

    private static void Bounds(Bfc f, float y, float height, ref float left, ref float right)
    {
        float bottom = y + Math.Max(1, height);
        foreach (var r in f.Left)
            if (r.Top < bottom && r.Bottom > y) left = Math.Max(left, r.Right);
        foreach (var r in f.Right)
            if (r.Top < bottom && r.Bottom > y) right = Math.Min(right, r.Left);
    }

    /// <summary>The nearest float bottom below <paramref name="y"/> among the floats beside it, or NaN.</summary>
    private static float NextBottom(Bfc f, float y, float height)
    {
        float bottom = y + Math.Max(1, height), next = float.NaN;
        foreach (var list in new[] { f.Left, f.Right })
            foreach (var r in list)
                if (r.Top < bottom && r.Bottom > y && (float.IsNaN(next) || r.Bottom < next)) next = r.Bottom;
        return next;
    }

    private static float ClearBottom(Bfc f, ClearSide side)
    {
        float y = float.MinValue;
        if (side is ClearSide.Left or ClearSide.Both) foreach (var r in f.Left) y = Math.Max(y, r.Bottom);
        if (side is ClearSide.Right or ClearSide.Both) foreach (var r in f.Right) y = Math.Max(y, r.Bottom);
        return y;
    }

    /// <summary>Lays out a float and puts it at the first height from <paramref name="y"/> where it fits.
    /// <paramref name="ox"/>, <paramref name="oy"/>: the containing block's border box in the context.</summary>
    private void PlaceFloat(Box f, Box container, float contentWidth, Bfc bfc, float ox, float oy, float y)
    {
        ResolveEdges(f, contentWidth);
        if (f.Kind == BoxKind.Image) SizeImage(f, contentWidth);
        else if (f.Kind == BoxKind.Table) LayoutTable(f, contentWidth);
        else
        {
            float width;
            if (f.Style.Width.IsAuto)
            {
                Intrinsic(f, out float min, out float max);
                ResolveEdges(f, contentWidth);
                width = Math.Min(Math.Max(min, contentWidth - f.ML - f.MR), max);
            }
            else width = BlockWidth(f, contentWidth, out _);
            LayoutBlock(f, width, null, 0, 0);
        }

        float outerWidth = f.W + f.ML + f.MR, outerHeight = f.H + f.MT + f.MB;
        float cl = ox + container.ContentLeft, cr = cl + contentWidth, top = oy + y;
        while (true)
        {
            float left = cl, right = cr;
            Bounds(bfc, top, outerHeight, ref left, ref right);
            if (right - left >= outerWidth - 0.5f || (left == cl && right == cr)) 
            {
                float x = f.Style.Float == FloatSide.Left ? left : right - outerWidth;
                var rect = new RectangleF(x, top, outerWidth, outerHeight);
                (f.Style.Float == FloatSide.Left ? bfc.Left : bfc.Right).Add(rect);
                bfc.Bottom = Math.Max(bfc.Bottom, rect.Bottom);
                f.X = x + f.ML - ox;
                f.Y = top + f.MT - oy;
                return;
            }
            float next = NextBottom(bfc, top, outerHeight);
            if (float.IsNaN(next)) { left = cl; right = cr; top += 1; }
            else top = next;
        }
    }

    // ================= blocks =================

    private static float Collapse(float a, float b) => a >= 0 && b >= 0 ? Math.Max(a, b) : a < 0 && b < 0 ? Math.Min(a, b) : a + b;

    private static bool InFlowBlocks(Box b) => b.Kind == BoxKind.Block && b.Children is { Count: > 0 } && !b.IsBfcRoot;

    /// <summary>The top margin of a box together with the margins of first children that collapse into it.</summary>
    private float CollapsedTop(Box b, float containerWidth)
    {
        float margin = L(b.Style.M(0), containerWidth);
        if (InFlowBlocks(b) && b.Style.B(0) <= 0 && b.Style.P(0).Value <= 0)
            margin = Collapse(margin, CollapsedTop(b.Children![0], containerWidth));
        return margin;
    }

    private float CollapsedBottom(Box b, float containerWidth)
    {
        float margin = L(b.Style.M(2), containerWidth);
        if (InFlowBlocks(b) && b.Style.B(2) <= 0 && b.Style.P(2).Value <= 0 && b.Style.Height.IsAuto)
            margin = Collapse(margin, CollapsedBottom(b.Children![^1], containerWidth));
        return margin;
    }

    /// <summary>The border-box width of a block in a container, and where it starts.</summary>
    private float BlockWidth(Box c, float available, out float offset)
    {
        var s = c.Style;
        float edges = c.BL + c.BR + c.PL + c.PR;
        float room = Math.Max(edges, available - c.ML - c.MR);
        float width = room;
        if (!s.Width.IsAuto) width = L(s.Width, available) + (s.BorderBox ? 0 : edges);
        if (!s.MaxWidth.IsAuto) width = Math.Min(width, L(s.MaxWidth, available) + (s.BorderBox ? 0 : edges));
        if (!s.MinWidth.IsAuto) width = Math.Max(width, L(s.MinWidth, available) + (s.BorderBox ? 0 : edges));
        // A reader never scrolls the page sideways: a fixed width gives way to the window.
        width = Math.Clamp(width, edges, room);
        float free = room - width;
        offset = c.ML + (s.MarginAutoLeft && s.MarginAutoRight ? free / 2 : s.MarginAutoLeft ? free : 0);
        return width;
    }

    /// <param name="outer">The context the box lives in; ignored when it starts its own.</param>
    /// <param name="ox">The box's border-box position in that context.</param>
    private void LayoutBlock(Box b, float width, Bfc? outer, float ox, float oy)
    {
        var bfc = outer;
        if (b.IsBfcRoot || bfc == null)
        {
            bfc = new Bfc();
            ox = oy = 0;
        }
        b.W = width;
        b.Lines = null;
        float cx = b.ContentLeft, cw = b.ContentWidth;
        float y = b.BT + b.PT;
        float extent = 0; // right edge of the content, for boxes that scroll sideways

        if (b.Inlines != null)
        {
            y += LayoutInlines(b, y, bfc, ox, oy, out float lineRight);
            extent = lineRight;
        }
        else if (b.Children != null)
        {
            float pending = 0;
            bool first = true;
            bool topOpen = !b.IsBfcRoot && b.BT == 0 && b.PT == 0;
            foreach (var c in b.Children)
            {
                ResolveEdges(c, cw);
                if (c.Style.Clear != ClearSide.None) y = Math.Max(y, ClearBottom(bfc, c.Style.Clear) - oy);
                // The first child's margin already moved the parent itself.
                y += first && topOpen ? 0 : Collapse(pending, CollapsedTop(c, cw));
                first = false;

                // Boxes with their own context (code, tables) and images go beside floats, not under them.
                float left = cx, available = cw;
                if ((c.IsBfcRoot || c.Kind != BoxKind.Block) && bfc.Any)
                {
                    float need = Math.Min(cw, S(120));
                    while (true)
                    {
                        float l = ox + cx, r = ox + cx + cw;
                        Bounds(bfc, oy + y, S(20), ref l, ref r);
                        float next = r - l >= need ? float.NaN : NextBottom(bfc, oy + y, S(20));
                        if (float.IsNaN(next))
                        {
                            left = l - ox;
                            available = Math.Max(0, r - l);
                            break;
                        }
                        y = next - oy;
                    }
                }

                c.Y = y;
                if (c.Kind == BoxKind.Table)
                {
                    LayoutTable(c, available);
                    float free = Math.Max(0, available - c.W - c.ML - c.MR);
                    c.X = left + c.ML + (c.Style.MarginAutoLeft && c.Style.MarginAutoRight ? free / 2 : c.Style.MarginAutoLeft ? free : 0);
                }
                else if (c.Kind == BoxKind.Image)
                {
                    SizeImage(c, available);
                    float free = Math.Max(0, available - c.W - c.ML - c.MR);
                    c.X = left + c.ML + (c.Style.MarginAutoLeft && c.Style.MarginAutoRight ? free / 2 : c.Style.MarginAutoLeft ? free : 0);
                }
                else
                {
                    float w = BlockWidth(c, available, out float offset);
                    c.X = left + offset;
                    LayoutBlock(c, w, bfc, ox + c.X, oy + c.Y);
                }
                extent = Math.Max(extent, c.X + c.W + c.MR);
                y = c.Y + c.H;
                pending = CollapsedBottom(c, cw);
            }
            bool bottomOpen = !b.IsBfcRoot && b.BB == 0 && b.PB == 0 && b.Style.Height.IsAuto;
            if (!bottomOpen) y += Math.Max(0, pending);
        }

        if (b.IsBfcRoot || outer == null) y = Math.Max(y, bfc.Bottom); // a root encloses its floats
        if (!b.Style.Height.IsAuto) y = Math.Max(y, b.BT + b.PT + L(b.Style.Height, 0) - (b.Style.BorderBox ? b.BT + b.PT + b.PB + b.BB : 0));

        b.ScrollMax = 0;
        b.BarHeight = 0;
        if (b.Style.ScrollX && extent > cx + cw + 0.5f)
        {
            b.ScrollMax = extent - (cx + cw);
            b.BarHeight = MathF.Round(S(10));
            y += b.BarHeight;
        }
        b.ScrollX = Math.Clamp(b.ScrollX, 0, b.ScrollMax);
        b.H = y + b.PB + b.BB;
    }

    // ================= images =================

    private void SizeImage(Box b, float containerWidth)
    {
        var s = b.Style;
        float edgesX = b.BL + b.BR + b.PL + b.PR, edgesY = b.BT + b.BB + b.PT + b.PB;
        float naturalWidth = 0, naturalHeight = 0;
        if (b.Image?.Bitmap is { } bitmap)
        {
            naturalWidth = bitmap.Width * _scale;
            naturalHeight = bitmap.Height * _scale;
        }
        float w = s.Width.IsAuto ? -1 : L(s.Width, containerWidth);
        float h = s.Height.IsAuto ? -1 : L(s.Height, 0);
        if (w < 0 && h < 0) { w = naturalWidth; h = naturalHeight; }
        else if (w < 0) w = naturalHeight > 0 ? h * naturalWidth / naturalHeight : h;
        else if (h < 0) h = naturalWidth > 0 ? w * naturalHeight / naturalWidth : 0;

        float max = Math.Max(1, containerWidth - b.ML - b.MR - edgesX);
        if (!s.MaxWidth.IsAuto) max = Math.Min(max, L(s.MaxWidth, containerWidth));
        if (w > max)
        {
            h = h * max / w;
            w = max;
        }

        // No picture (yet, or it failed): room for the alternative text.
        bool missing = b.Image == null || b.Image.State == ImageState.Failed;
        if (missing && !string.IsNullOrWhiteSpace(b.Alt) && (w < 1 || h < 1))
        {
            var font = _fonts.Get(s, _scale);
            w = Math.Min(max, _fonts.Width(font, b.Alt) + S(10));
            h = font.Height + S(6);
        }
        b.W = MathF.Round(Math.Max(0, w)) + edgesX;
        b.H = MathF.Round(Math.Max(0, h)) + edgesY;
    }

    // ================= inline content =================

    private static bool IsCjk(char c) =>
        (c >= 0x1100 && c <= 0x11FF) || (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF)
        || (c >= 0xFF00 && c <= 0xFFEF) || char.IsSurrogate(c) || c == '\u200B';

    /// <summary>Characters a line must not start with.</summary>
    private static bool NoStart(char c) => ".,!?:;)]}%'\"\u2019\u201D\u3001\u3002\uFF0C\uFF0E\uFF01\uFF1F\uFF09\u300D\u300F\u3011\u2026".Contains(c);

    private static bool NoEnd(char c) => "([{\u2018\u201C\uFF08\u300C\u300E\u3010".Contains(c);

    /// <summary>The number of characters from <paramref name="i"/> that stay together on a line.</summary>
    private static int UnitLength(string s, int i)
    {
        char c = s[i];
        if (c == ' ') return 1;
        int j;
        if (IsCjk(c))
        {
            j = i + (char.IsHighSurrogate(c) && i + 1 < s.Length ? 2 : 1);
            while (j < s.Length && NoStart(s[j])) j++;
            return j - i;
        }
        j = i + 1;
        while (j < s.Length)
        {
            char d = s[j];
            if (d == ' ' || d == '\n' || IsCjk(d)) break;
            j++;
            if (d == '-' && j < s.Length && char.IsLetter(s[j]) && j - i > 2) break; // after a hyphen inside a word
        }
        return j - i;
    }

    private void Measure(InlineItem item)
    {
        if (item.Cum != null && item.MeasuredScale == _scale) return;
        item.Font = _fonts.Get(item.Style, _scale);
        item.Cum = _fonts.Measure(item.Font, item.Text);
        item.MeasuredScale = _scale;
    }

    private float LineHeight(Style s, GdiFont font) =>
        s.LineHeight > 0 ? MathF.Round(s.LineHeight * s.FontSize * _scale) : Math.Max(font.Height * 0.8f, MathF.Round(-s.LineHeight * _scale));

    /// <summary>Breaks the inline content of <paramref name="b"/> into lines, starting at <paramref name="top"/>.
    /// Returns the height used; <paramref name="rightEdge"/> is the right end of the longest line.</summary>
    private float LayoutInlines(Box b, float top, Bfc bfc, float ox, float oy, out float rightEdge)
    {
        var items = b.Inlines!;
        var lines = b.Lines = new List<Line>();
        var blockStyle = b.Style;
        var strut = _fonts.Get(blockStyle, _scale);
        float strutHeight = LineHeight(blockStyle, strut);
        float cx = b.ContentLeft, cw = b.ContentWidth;
        float y = top;
        rightEdge = 0;

        int ii = 0, pos = 0;
        bool firstLine = true;
        while (ii < items.Count)
        {
            var line = new Line { Block = b, Y = y };
            float left = cx, right = cx + cw;
            void Recompute()
            {
                float l = ox + cx, r = ox + cx + cw;
                Bounds(bfc, oy + line.Y, strutHeight, ref l, ref r);
                left = l - ox;
                right = Math.Max(left, r - ox);
            }
            Recompute();
            float x = left + (firstLine ? S(blockStyle.TextIndent) : 0);
            firstLine = false;

            // The last place on this line where it may break: (fragments, last fragment, cursor).
            int breakFrags = -1, breakLength = 0, breakItem = 0, breakPos = 0;
            float breakWidth = 0, breakX = 0;
            void MarkBreak()
            {
                if (line.Frags.Count == 0) return;
                var last = line.Frags[^1];
                breakFrags = line.Frags.Count; breakLength = last.Length; breakWidth = last.W; breakX = x; breakItem = ii; breakPos = pos;
            }
            // Moves an empty line below the floats that leave too little room for 'needed'.
            bool MoveDown(float needed)
            {
                if (line.Frags.Count > 0 || needed <= right - x || right - left >= cw - 0.5f) return false;
                float next = NextBottom(bfc, oy + line.Y, strutHeight);
                if (float.IsNaN(next)) return false;
                line.Y = next - oy;
                Recompute();
                x = left;
                return true;
            }
            void Append(InlineItem item, int start, int length, float width)
            {
                if (line.Frags.Count > 0 && line.Frags[^1] is { } last && last.Item == item && item.Kind == ItemKind.Text && last.Start + last.Length == start)
                {
                    last.Length += length;
                    last.W += width;
                }
                else line.Frags.Add(new Frag { Item = item, Line = line, Start = start, Length = length, X = x, W = width });
                x += width;
            }

            bool ended = false, hard = false, rewound = false, previousCjk = false, previousNoEnd = false, afterSpace = true;
            while (ii < items.Count && !ended)
            {
                var item = items[ii];
                switch (item.Kind)
                {
                    case ItemKind.Break:
                        ii++;
                        ended = hard = true;
                        break;

                    case ItemKind.Float:
                        // Beside the current line when it is still empty, otherwise below it.
                        PlaceFloat(item.Box!, b, cw, bfc, ox, oy, line.Frags.Count == 0 ? line.Y : line.Y + strutHeight);
                        ii++;
                        if (line.Frags.Count == 0)
                        {
                            Recompute();
                            x = left;
                        }
                        break;

                    case ItemKind.Atom:
                    {
                        var box = item.Box!;
                        ResolveEdges(box, cw);
                        if (box.Kind == BoxKind.Image) SizeImage(box, cw);
                        else if (box.Kind == BoxKind.Table) LayoutTable(box, cw);
                        else
                        {
                            float width;
                            if (box.Style.Width.IsAuto)
                            {
                                Intrinsic(box, out float min, out float max);
                                ResolveEdges(box, cw);
                                width = Math.Min(Math.Max(min, cw - box.ML - box.MR), max);
                            }
                            else width = BlockWidth(box, cw, out _);
                            LayoutBlock(box, width, null, 0, 0);
                        }
                        float outer = box.W + box.ML + box.MR;
                        bool wraps = item.Style.Space is WhiteSpace.Normal or WhiteSpace.PreWrap or WhiteSpace.PreLine;
                        if (MoveDown(outer)) continue;
                        if (wraps && line.Frags.Count > 0 && x + outer > right + 0.5f)
                        {
                            line.Wrapped = true;
                            ended = true;
                            break;
                        }
                        if (wraps) MarkBreak();
                        Append(item, 0, 0, outer);
                        ii++;
                        pos = 0;
                        if (wraps) MarkBreak();
                        previousCjk = true; // a break is allowed after an image
                        afterSpace = false;
                        break;
                    }

                    case ItemKind.Text:
                    {
                        Measure(item);
                        string text = item.Text;
                        int[] cum = item.Cum!;
                        var mode = item.Style.Space;
                        bool wraps = mode is WhiteSpace.Normal or WhiteSpace.PreWrap or WhiteSpace.PreLine;
                        bool collapses = mode is WhiteSpace.Normal or WhiteSpace.NoWrap or WhiteSpace.PreLine;
                        while (pos < text.Length && !ended)
                        {
                            char c = text[pos];
                            if (c == '\n')
                            {
                                pos++;
                                ended = hard = true;
                                break;
                            }
                            if (c == ' ')
                            {
                                if (collapses && (line.Frags.Count == 0 || afterSpace))
                                {
                                    pos++; // no space at the start of a line
                                    continue;
                                }
                                Append(item, pos, 1, cum[pos + 1] - cum[pos]);
                                pos++;
                                afterSpace = collapses;
                                if (wraps) MarkBreak();
                                previousCjk = previousNoEnd = false;
                                continue;
                            }

                            int length = UnitLength(text, pos);
                            float width = cum[pos + length] - cum[pos];
                            bool cjk = IsCjk(c);
                            if (wraps && (previousCjk || cjk) && !previousNoEnd && !NoStart(c)) MarkBreak();
                            if (wraps && x + width > right + 0.5f)
                            {
                                if (MoveDown(width)) continue;
                                if (breakFrags >= 0)
                                {
                                    // Back to the last place where the line may break.
                                    line.Frags.RemoveRange(breakFrags, line.Frags.Count - breakFrags);
                                    var last = line.Frags[^1];
                                    last.Length = breakLength;
                                    last.W = breakWidth;
                                    x = breakX; ii = breakItem; pos = breakPos;
                                    line.Wrapped = true;
                                    ended = rewound = true;
                                    break;
                                }
                                // One word longer than the line: cut it where the line ends.
                                int fit = 0;
                                while (fit < length && x + (cum[pos + fit + 1] - cum[pos]) <= right) fit++;
                                if (fit == 0 && line.Frags.Count == 0) fit = 1;
                                if (fit > 0 && fit < length && char.IsHighSurrogate(text[pos + fit - 1])) fit++;
                                if (fit > 0) Append(item, pos, fit, cum[pos + fit] - cum[pos]);
                                pos += fit;
                                line.Wrapped = true;
                                ended = true;
                                break;
                            }
                            Append(item, pos, length, width);
                            pos += length;
                            afterSpace = false;
                            char lastChar = text[pos - 1];
                            previousCjk = IsCjk(lastChar) || cjk;
                            previousNoEnd = NoEnd(lastChar);
                        }
                        // The item is used up, unless the line went back to an earlier place.
                        if (!rewound && pos >= text.Length)
                        {
                            ii++;
                            pos = 0;
                        }
                        break;
                    }
                }
            }

            // Nothing but floats or skipped spaces: no line. A line break alone is an empty line.
            if (line.Frags.Count == 0 && !hard) continue;
            FinishLine(line, x, left, right, strut, strutHeight, blockStyle);
            lines.Add(line);
            if (line.Frags.Count > 0) rightEdge = Math.Max(rightEdge, line.Frags[^1].X + line.Frags[^1].W);
            y = line.Y + line.Height;
        }
        return y - top;
    }

    private void FinishLine(Line line, float x, float left, float right, GdiFont strut, float strutHeight, Style blockStyle)
    {
        // A space at the end of a wrapped line is not shown.
        if (line.Wrapped && line.Frags.Count > 0)
        {
            var last = line.Frags[^1];
            var item = last.Item;
            if (item.Kind == ItemKind.Text && last.Length > 0 && item.Text[last.Start + last.Length - 1] == ' '
                && item.Style.Space is WhiteSpace.Normal or WhiteSpace.PreLine)
            {
                float space = item.Cum![last.Start + last.Length] - item.Cum[last.Start + last.Length - 1];
                last.Length--;
                last.W -= space;
                x -= space;
                line.SpaceDropped = true;
                if (last.Length == 0) line.Frags.RemoveAt(line.Frags.Count - 1);
            }
        }

        float leading = (strutHeight - strut.Height) / 2;
        float ascent = strut.Ascent + leading, descent = strut.Descent + leading;
        foreach (var frag in line.Frags)
        {
            var item = frag.Item;
            float a, d;
            if (item.Kind == ItemKind.Text)
            {
                var font = item.Font!;
                float half = (LineHeight(item.Style, font) - font.Height) / 2, shift = S(item.Style.Shift);
                a = font.Ascent + half + shift;
                d = font.Descent + half - shift;
            }
            else
            {
                var box = item.Box!;
                float height = box.H + box.MT + box.MB;
                a = item.Style.VAlign == VAlign.Middle ? height / 2 + strut.Ascent * 0.3f : height;
                d = height - a;
            }
            ascent = Math.Max(ascent, a);
            descent = Math.Max(descent, d);
        }
        ascent = MathF.Round(ascent);
        line.Baseline = ascent;
        line.Height = ascent + MathF.Round(descent);

        float free = right - x;
        float shiftX = free <= 0 ? 0 : blockStyle.Align == TextAlign.Center ? MathF.Round(free / 2) : blockStyle.Align == TextAlign.Right ? free : 0;
        foreach (var frag in line.Frags)
        {
            var item = frag.Item;
            frag.X += shiftX;
            if (item.Kind == ItemKind.Text)
            {
                frag.H = item.Font!.Height;
                frag.Y = line.Y + ascent - item.Font.Ascent - S(item.Style.Shift);
            }
            else
            {
                var box = item.Box!;
                float height = box.H + box.MT + box.MB;
                float a = item.Style.VAlign == VAlign.Middle ? height / 2 + strut.Ascent * 0.3f : height;
                frag.H = height;
                frag.Y = line.Y + ascent - a;
                box.X = frag.X + box.ML;
                box.Y = frag.Y + box.MT;
            }
        }
    }

    // ================= widths that content asks for =================

    /// <summary>The narrowest width that does not cut a word, and the width that puts all on one line.
    /// Border box, without margins.</summary>
    private void Intrinsic(Box b, out float min, out float max)
    {
        ResolveEdges(b, 0);
        float edges = b.BL + b.BR + b.PL + b.PR;
        min = max = 0;
        if (b.Kind == BoxKind.Image)
        {
            SizeImage(b, 100000);
            max = b.W;
            min = Math.Min(b.W, S(48) + edges);
            return;
        }
        if (b.Kind == BoxKind.Table)
        {
            TableColumns(b, out _, out var mins, out var maxes);
            float lines = Border(b.Grid) * (mins.Length + 1) + edges;
            min = mins.Sum() + lines;
            max = maxes.Sum() + lines;
            return;
        }

        if (b.Inlines != null)
        {
            float current = 0, word = 0; // the running line, and the running unbreakable stretch
            foreach (var item in b.Inlines)
            {
                switch (item.Kind)
                {
                    case ItemKind.Break:
                        max = Math.Max(max, current);
                        current = word = 0;
                        break;
                    case ItemKind.Atom or ItemKind.Float:
                        Intrinsic(item.Box!, out float atomMin, out float atomMax);
                        float margins = item.Box!.ML + item.Box.MR;
                        min = Math.Max(min, atomMin + margins);
                        if (item.Kind == ItemKind.Float) max = Math.Max(max, atomMax + margins);
                        else current += atomMax + margins;
                        word = 0;
                        break;
                    case ItemKind.Text:
                        Measure(item);
                        string text = item.Text;
                        bool wraps = item.Style.Space is WhiteSpace.Normal or WhiteSpace.PreWrap or WhiteSpace.PreLine;
                        for (int pos = 0; pos < text.Length;)
                        {
                            if (text[pos] == '\n')
                            {
                                max = Math.Max(max, current);
                                current = word = 0;
                                pos++;
                                continue;
                            }
                            int length = UnitLength(text, pos);
                            float width = item.Cum![pos + length] - item.Cum[pos];
                            current += width;
                            if (text[pos] == ' ' && wraps) word = 0;
                            else
                            {
                                word = wraps && IsCjk(text[pos]) ? width : word + width;
                                min = Math.Max(min, word);
                            }
                            pos += length;
                        }
                        break;
                }
            }
            max = Math.Max(max, current);
        }
        else if (b.Children != null)
        {
            foreach (var c in b.Children)
            {
                Intrinsic(c, out float childMin, out float childMax);
                min = Math.Max(min, childMin + c.ML + c.MR);
                max = Math.Max(max, childMax + c.ML + c.MR);
            }
        }

        var s = b.Style;
        if (!s.Width.IsAuto && !s.Width.IsPercent)
        {
            float fixedWidth = S(s.Width.Value) - (s.BorderBox ? edges : 0);
            max = Math.Max(min, fixedWidth);
        }
        min += edges;
        max += edges;
    }

    // ================= tables =================

    /// <summary>Assigns the cells to grid columns and returns the widths each column asks for.</summary>
    private void TableColumns(Box table, out List<Box> cells, out float[] mins, out float[] maxes)
    {
        cells = table.Children!.Where(c => c.Kind == BoxKind.Cell).ToList();
        var taken = new HashSet<(int Row, int Col)>();
        int columns = 0, lastRow = -1, cursor = 0;
        foreach (var cell in cells)
        {
            if (cell.Row != lastRow)
            {
                lastRow = cell.Row;
                cursor = 0;
            }
            while (taken.Contains((cell.Row, cursor))) cursor++;
            cell.Col = cursor;
            for (int r = 0; r < cell.RowSpan; r++)
                for (int c = 0; c < cell.ColSpan; c++) taken.Add((cell.Row + r, cursor + c));
            cursor += cell.ColSpan;
            columns = Math.Max(columns, cursor);
        }

        mins = new float[columns];
        maxes = new float[columns];
        var wants = new Dictionary<Box, (float Min, float Max)>();
        foreach (var cell in cells)
        {
            Intrinsic(cell, out float min, out float max);
            wants[cell] = (min, max);
            if (cell.ColSpan != 1) continue;
            mins[cell.Col] = Math.Max(mins[cell.Col], min);
            maxes[cell.Col] = Math.Max(maxes[cell.Col], max);
        }
        float line = Border(table.Grid);
        foreach (var cell in cells)
        {
            if (cell.ColSpan == 1) continue;
            var (min, max) = wants[cell];
            Spread(mins, cell, min - line * (cell.ColSpan - 1));
            Spread(maxes, cell, max - line * (cell.ColSpan - 1));
        }
        for (int c = 0; c < columns; c++) maxes[c] = Math.Max(maxes[c], mins[c]);
    }

    /// <summary>Widens the columns a spanning cell covers until together they have room for it.</summary>
    private static void Spread(float[] widths, Box cell, float needed)
    {
        float have = 0;
        for (int c = 0; c < cell.ColSpan; c++) have += widths[cell.Col + c];
        if (have >= needed) return;
        float extra = (needed - have) / cell.ColSpan;
        for (int c = 0; c < cell.ColSpan; c++) widths[cell.Col + c] += extra;
    }

    private void LayoutTable(Box t, float available)
    {
        ResolveEdges(t, available);
        TableColumns(t, out var cells, out var mins, out var maxes);
        int columns = mins.Length;
        float line = Border(t.Grid);
        float edges = t.BL + t.BR + t.PL + t.PR + line * (columns + 1);
        float sumMin = mins.Sum(), sumMax = maxes.Sum();
        float room = Math.Max(0, available - t.ML - t.MR - edges);

        float target = t.Style.Width.IsAuto ? Math.Min(sumMax, room) : Math.Min(room, L(t.Style.Width, available) - (t.Style.BorderBox ? edges : 0));
        target = Math.Max(target, sumMin); // never narrower than the words: the table scrolls instead
        var widths = new float[columns];
        for (int c = 0; c < columns; c++)
        {
            if (target >= sumMax) widths[c] = sumMax > 0 ? maxes[c] + (target - sumMax) * maxes[c] / sumMax : target / columns;
            else widths[c] = sumMax - sumMin > 0 ? mins[c] + (target - sumMin) * (maxes[c] - mins[c]) / (sumMax - sumMin) : mins[c];
            widths[c] = MathF.Floor(widths[c]);
        }
        var xs = new float[columns + 1];
        xs[0] = t.BL + t.PL + line;
        for (int c = 0; c < columns; c++) xs[c + 1] = xs[c] + widths[c] + line;
        t.W = columns == 0 ? t.BL + t.BR + t.PL + t.PR : xs[columns] + t.PR + t.BR;

        // Captions above, then the rows.
        float y = t.BT + t.PT;
        foreach (var caption in t.Children!)
        {
            if (caption.Kind == BoxKind.Cell) continue;
            ResolveEdges(caption, t.W);
            caption.X = caption.ML;
            caption.Y = y + caption.MT;
            LayoutBlock(caption, Math.Max(0, t.W - caption.ML - caption.MR), null, 0, 0);
            y = caption.Y + caption.H + caption.MB;
        }

        int rows = cells.Count == 0 ? 0 : cells.Max(c => c.Row + c.RowSpan);
        var heights = new float[rows];
        foreach (var cell in cells)
        {
            float width = xs[cell.Col + cell.ColSpan] - xs[cell.Col] - line;
            ResolveEdges(cell, width);
            LayoutBlock(cell, width, null, 0, 0);
            if (cell.RowSpan == 1) heights[cell.Row] = Math.Max(heights[cell.Row], cell.H);
        }
        foreach (var cell in cells)
        {
            if (cell.RowSpan == 1) continue;
            float have = line * (cell.RowSpan - 1);
            for (int r = 0; r < cell.RowSpan; r++) have += heights[cell.Row + r];
            if (have < cell.H) heights[cell.Row + cell.RowSpan - 1] += cell.H - have;
        }
        var ys = new float[rows + 1];
        ys[0] = y + line;
        for (int r = 0; r < rows; r++) ys[r + 1] = ys[r] + MathF.Ceiling(heights[r]) + line;

        foreach (var cell in cells)
        {
            float height = ys[cell.Row + cell.RowSpan] - ys[cell.Row] - line;
            float extra = height - cell.H;
            float offset = cell.Style.VAlign == VAlign.Middle ? MathF.Floor(extra / 2) : cell.Style.VAlign == VAlign.Bottom ? extra : 0;
            if (offset > 0) ShiftContent(cell, offset);
            cell.X = xs[cell.Col];
            cell.Y = ys[cell.Row];
            cell.H = height;
        }
        t.H = (rows == 0 ? y : ys[rows]) + t.PB + t.BB;
    }

    private static void ShiftContent(Box b, float dy)
    {
        if (b.Children != null)
            foreach (var c in b.Children) c.Y += dy;
        if (b.Lines != null)
            foreach (var line in b.Lines)
            {
                line.Y += dy;
                foreach (var frag in line.Frags)
                {
                    frag.Y += dy;
                    if (frag.Item.Box != null) frag.Item.Box.Y += dy;
                }
            }
        if (b.Inlines != null)
            foreach (var item in b.Inlines)
                if (item.Kind == ItemKind.Float) item.Box!.Y += dy;
    }

    // ================= document positions =================

    private void Place(Box b, float ax, float ay, Box? scroller)
    {
        b.AbsX = ax;
        b.AbsY = ay;
        b.Scroller = scroller;
        var inner = scroller;
        if (b.ScrollMax > 0)
        {
            inner = b;
            Scrollers.Add(b);
        }
        if (b.Children != null)
            foreach (var c in b.Children)
            {
                c.Up = b;
                Place(c, ax + c.X, ay + c.Y, inner);
            }
        if (b.Lines != null)
            foreach (var line in b.Lines)
                foreach (var frag in line.Frags)
                {
                    frag.AbsX = ax + frag.X;
                    frag.AbsY = ay + frag.Y;
                    frag.Scroller = inner;
                    frag.Index = Frags.Count;
                    Frags.Add(frag);
                    if (frag.Item.Box is { } atom)
                    {
                        atom.Up = b;
                        Place(atom, ax + atom.X, ay + atom.Y, inner);
                    }
                }
        if (b.Inlines != null)
            foreach (var item in b.Inlines)
                if (item.Kind == ItemKind.Float)
                {
                    item.Box!.Up = b;
                    Place(item.Box, ax + item.Box.X, ay + item.Box.Y, inner);
                }
    }
}
