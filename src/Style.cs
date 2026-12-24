using System.Globalization;

namespace TinyWebView;

internal enum Display { Inline, Block, InlineBlock, ListItem, Table, RowGroup, Row, Cell, Caption, None }
internal enum FloatSide { None, Left, Right }
internal enum ClearSide { None, Left, Right, Both }
internal enum WhiteSpace { Normal, NoWrap, Pre, PreWrap, PreLine }
internal enum TextAlign { Left, Center, Right }
internal enum VAlign { Baseline, Middle, Top, Bottom }
internal enum ListType { Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman, None }

/// <summary>A CSS length: automatic, CSS pixels, or a percentage of the containing block.</summary>
internal readonly struct Len
{
    public readonly float Value;
    public readonly byte Unit; // 0 auto, 1 px, 2 percent

    private Len(float value, byte unit)
    {
        Value = value;
        Unit = unit;
    }

    public static readonly Len Auto = default;
    public static Len Px(float value) => new(value, 1);
    public static Len Percent(float value) => new(value, 2);
    public bool IsAuto => Unit == 0;
    public bool IsPercent => Unit == 2;

    /// <summary>CSS pixels; automatic counts as 0.</summary>
    public float Resolve(float percentBase) => Unit == 1 ? Value : Unit == 2 ? Value * percentBase / 100f : 0;
}

/// <summary>Colours of the viewer itself. Author colours are adapted to it (see <see cref="Adapt"/>).</summary>
internal sealed class Theme
{
    public bool Dark;
    public Color Back = Color.White;
    public Color Text = Color.FromArgb(27, 27, 27);

    public Color Link => Dark ? Color.FromArgb(138, 180, 248) : Color.FromArgb(11, 87, 208);
    public Color Muted => Dark ? Color.FromArgb(170, 170, 170) : Color.FromArgb(85, 85, 85);
    public Color Rule => Dark ? Color.FromArgb(85, 85, 85) : Color.FromArgb(204, 204, 204);
    public Color CodeBack => Dark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(244, 244, 244);
    public Color Selection => Dark ? Color.FromArgb(38, 79, 120) : Color.FromArgb(173, 214, 255);
    public Color FindMark => Dark ? Color.FromArgb(110, 90, 20) : Color.FromArgb(255, 235, 130);
    public Color Thumb => Dark ? Color.FromArgb(110, 110, 110) : Color.FromArgb(180, 180, 180);

    /// <summary>An author colour as it is shown. In the dark theme its lightness is mirrored, so black
    /// text on white, written out by the author, becomes light text on dark like everything else.</summary>
    public Color Adapt(Color c)
    {
        if (!Dark || c.A == 0) return c;
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        float l = (max + min) / 2, d = max - min, h = 0, s = 0;
        if (d > 0)
        {
            s = d / (1 - Math.Abs(2 * l - 1));
            h = max == r ? ((g - b) / d + 6) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        }
        l = 0.13f + (1 - l) * 0.77f; // white becomes the dark background, black a soft white
        float chroma = (1 - Math.Abs(2 * l - 1)) * Math.Min(1, s), x = chroma * (1 - Math.Abs(h % 2 - 1)), m = l - chroma / 2;
        (float R, float G, float B) rgb = ((int)h) switch
        {
            0 => (chroma, x, 0f), 1 => (x, chroma, 0f), 2 => (0f, chroma, x), 3 => (0f, x, chroma), 4 => (x, 0f, chroma), _ => (chroma, 0f, x),
        };
        return Color.FromArgb(c.A, Byte(rgb.R + m), Byte(rgb.G + m), Byte(rgb.B + m));
    }

    private static int Byte(float v) => Math.Clamp((int)Math.Round(v * 255), 0, 255);
}

/// <summary>The computed style of an element. Lengths are CSS pixels; the layout scales them.</summary>
internal sealed class Style
{
    public const float BaseFontSize = 15f;

    // ---- inherited ----
    public Color Color;
    public float FontSize = BaseFontSize;
    public bool Bold, Italic, Mono, Underline, Strike;
    /// <summary>A multiple of the font size when positive, CSS pixels when negative.</summary>
    public float LineHeight = 1.65f;
    public TextAlign Align;
    public WhiteSpace Space;
    public ListType List;
    public float TextIndent;
    public Element? Link;
    /// <summary>Background of the inline element the text is in (code, mark). Reset by every block.</summary>
    public Color InlineBack;
    /// <summary>Raises (sup) or lowers (sub) the text, in CSS pixels.</summary>
    public float Shift;
    /// <summary>Inside an element marked <c>data-chrome</c>: text the host added around the document
    /// (a source line), which does not count as content of the document.</summary>
    public bool Chrome;

    // ---- not inherited ----
    public Display Display;
    public FloatSide Float;
    public ClearSide Clear;
    public Color Back;
    public Len[]? Margin, Padding; // top, right, bottom, left
    public float[]? BorderWidth;
    public Color[]? BorderColor;
    public Len Width, Height, MaxWidth, MinWidth;
    public bool BorderBox, ScrollX, MarginAutoLeft, MarginAutoRight;
    public VAlign VAlign;

    public static Style Inherit(Style parent, bool blockBoundary) => new()
    {
        Color = parent.Color, FontSize = parent.FontSize, Bold = parent.Bold, Italic = parent.Italic, Mono = parent.Mono,
        Underline = parent.Underline, Strike = parent.Strike, LineHeight = parent.LineHeight, Align = parent.Align,
        Space = parent.Space, List = parent.List, TextIndent = parent.TextIndent, Link = parent.Link,
        InlineBack = blockBoundary ? default : parent.InlineBack, Shift = blockBoundary ? 0 : parent.Shift, Chrome = parent.Chrome,
    };

    public Len M(int side) => Margin?[side] ?? Len.Px(0);
    public Len P(int side) => Padding?[side] ?? Len.Px(0);
    public float B(int side) => BorderWidth?[side] ?? 0;

    public void SetMargin(int side, Len value) => (Margin ??= Zero())[side] = value;
    public void SetPadding(int side, Len value) => (Padding ??= Zero())[side] = value;

    public void SetBorder(int side, float width, Color color)
    {
        (BorderWidth ??= new float[4])[side] = width;
        (BorderColor ??= new Color[4])[side] = color;
    }

    private static Len[] Zero() => new[] { Len.Px(0), Len.Px(0), Len.Px(0), Len.Px(0) };

    public bool IsBlockLevel => Display is Display.Block or Display.ListItem or Display.Table or Display.RowGroup or Display.Row or Display.Cell or Display.Caption;
}

/// <summary>Turns an element into a <see cref="Style"/>: built-in defaults by tag, then the HTML
/// presentation attributes, then the element's <c>style</c> attribute.</summary>
internal sealed class StyleResolver
{
    private readonly Theme _theme;

    public StyleResolver(Theme theme) => _theme = theme;

    public Style Root() => new() { Color = _theme.Text, Display = Display.Block };

    private static readonly HashSet<string> BlockTags = new()
    {
        "address", "article", "aside", "blockquote", "body", "center", "dd", "details", "dir", "div", "dl", "dt", "fieldset",
        "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "legend", "main", "menu",
        "nav", "ol", "p", "pre", "section", "summary", "ul", "noscript", "picture",
    };

    private static readonly HashSet<string> HiddenTags = new()
        { "area", "datalist", "dialog", "param", "source", "track", "col", "colgroup", "map", "input", "button", "select", "textarea" };

    /// <summary>The display an element gets, without computing the rest of its style.</summary>
    public static Display QuickDisplay(Element e)
    {
        if (e.Attr("hidden") != null) return Display.None;
        string? style = e.Attr("style");
        if (style != null && style.Contains("display", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (name, value) in Declarations(style))
                if (name == "display" && ParseDisplay(value) is { } parsed) return parsed;
        }
        return DefaultDisplay(e.Tag);
    }

    private static Display DefaultDisplay(string tag) => tag switch
    {
        "li" => Display.ListItem,
        "table" => Display.Table,
        "thead" or "tbody" or "tfoot" => Display.RowGroup,
        "tr" => Display.Row,
        "td" or "th" => Display.Cell,
        "caption" => Display.Caption,
        _ => BlockTags.Contains(tag) ? Display.Block : HiddenTags.Contains(tag) ? Display.None : Display.Inline,
    };

    private static Display? ParseDisplay(string value) => value switch
    {
        "none" => Display.None,
        "block" or "flex" or "grid" or "flow-root" => Display.Block,
        "inline" or "contents" => Display.Inline,
        "inline-block" or "inline-flex" or "inline-grid" => Display.InlineBlock,
        "list-item" => Display.ListItem,
        "table" => Display.Table,
        "table-row" => Display.Row,
        "table-cell" => Display.Cell,
        "table-caption" => Display.Caption,
        "table-row-group" or "table-header-group" or "table-footer-group" => Display.RowGroup,
        _ => null,
    };

    public Style Compute(Element e, Style parent)
    {
        Display display = DefaultDisplay(e.Tag);
        var s = Style.Inherit(parent, display != Display.Inline);
        s.Display = display;
        ApplyDefaults(e, s, parent);
        ApplyAttributes(e, s);
        if (e.Attr("style") is { Length: > 0 } style)
        {
            // The font size comes first: the other lengths may be in em.
            foreach (var (name, value) in Declarations(style))
                if (name == "font-size") ApplyFontSize(s, value, parent.FontSize);
            foreach (var (name, value) in Declarations(style))
                if (name != "font-size") Apply(s, name, value);
        }
        if (e.Attr("hidden") != null) s.Display = Display.None;
        if (e.Attr("data-chrome") != null) s.Chrome = true;
        if (s.Float != FloatSide.None && s.Display == Display.Inline) s.Display = Display.Block;
        return s;
    }

    // ================= defaults =================

    private void ApplyDefaults(Element e, Style s, Style parent)
    {
        float em = s.FontSize;
        void Heading(float size, float margin)
        {
            s.FontSize = parent.FontSize * size;
            s.Bold = true;
            s.LineHeight = 1.3f;
            s.SetMargin(0, Len.Px(s.FontSize * margin));
            s.SetMargin(2, Len.Px(s.FontSize * margin));
        }
        void BlockMargin(float v)
        {
            s.SetMargin(0, Len.Px(v));
            s.SetMargin(2, Len.Px(v));
        }

        switch (e.Tag)
        {
            case "p" or "dl" or "figure" or "fieldset" or "details": BlockMargin(em); break;
            case "h1": Heading(1.8f, 0.6f); break;
            case "h2": Heading(1.5f, 0.7f); break;
            case "h3": Heading(1.25f, 0.8f); break;
            case "h4": Heading(1.1f, 0.9f); break;
            case "h5": Heading(1f, 1f); break;
            case "h6": Heading(0.9f, 1f); break;
            case "blockquote":
                BlockMargin(em);
                s.SetPadding(3, Len.Px(14));
                s.SetBorder(3, 3, _theme.Rule);
                s.Color = _theme.Muted;
                break;
            case "pre":
                BlockMargin(em);
                s.Mono = true;
                s.FontSize = 13;
                s.LineHeight = 1.45f;
                s.Space = WhiteSpace.Pre;
                s.Back = _theme.CodeBack;
                s.ScrollX = true;
                for (int i = 0; i < 4; i++) s.SetPadding(i, Len.Px(10));
                break;
            case "code" or "kbd" or "samp" or "tt":
                if (!parent.Mono)
                {
                    s.Mono = true;
                    s.FontSize = parent.FontSize * 0.92f;
                    s.InlineBack = _theme.CodeBack;
                }
                break;
            case "ul" or "ol" or "menu" or "dir":
                // A list inside a list item has no margin of its own.
                if (e.Parent is not { Tag: "li" }) BlockMargin(em);
                s.SetPadding(3, Len.Px(32));
                s.List = e.Tag == "ol" ? ListType.Decimal : parent.List == ListType.Disc && e.Parent?.Tag == "li" ? ListType.Circle : ListType.Disc;
                if (e.Tag == "ol" && e.Attr("type") is { Length: 1 } type)
                    s.List = type[0] switch { 'a' => ListType.LowerAlpha, 'A' => ListType.UpperAlpha, 'i' => ListType.LowerRoman, 'I' => ListType.UpperRoman, _ => ListType.Decimal };
                break;
            case "dd": s.SetMargin(3, Len.Px(32)); break;
            case "dt": s.Bold = true; break;
            case "hr":
                s.SetBorder(0, 1, _theme.Rule);
                BlockMargin(12);
                break;
            case "a":
                if (e.Attr("href") is { Length: > 0 })
                {
                    s.Link = e;
                    s.Color = _theme.Link;
                    s.Underline = true;
                }
                break;
            case "b" or "strong" or "summary": s.Bold = true; break;
            case "i" or "em" or "cite" or "dfn" or "var" or "address": s.Italic = true; break;
            case "u" or "ins": s.Underline = true; break;
            case "s" or "strike" or "del": s.Strike = true; break;
            case "small": s.FontSize = parent.FontSize * 0.85f; break;
            case "big": s.FontSize = parent.FontSize * 1.17f; break;
            case "sub":
                s.FontSize = parent.FontSize * 0.75f;
                s.Shift = parent.Shift - parent.FontSize * 0.25f;
                break;
            case "sup":
                s.FontSize = parent.FontSize * 0.75f;
                s.Shift = parent.Shift + parent.FontSize * 0.4f;
                break;
            case "mark":
                s.InlineBack = _theme.FindMark;
                break;
            case "center": s.Align = TextAlign.Center; break;
            case "figcaption" or "caption":
                s.Color = _theme.Muted;
                s.FontSize = parent.FontSize * 0.9f;
                s.Align = TextAlign.Center;
                break;
            case "table":
                BlockMargin(em * 0.8f);
                s.Align = TextAlign.Left;
                s.LineHeight = Math.Min(parent.LineHeight > 0 ? parent.LineHeight : 1.65f, 1.45f);
                break;
            case "td" or "th":
                s.SetPadding(0, Len.Px(4));
                s.SetPadding(2, Len.Px(4));
                s.SetPadding(1, Len.Px(8));
                s.SetPadding(3, Len.Px(8));
                s.VAlign = VAlign.Middle;
                if (e.Tag == "th")
                {
                    s.Align = TextAlign.Center;
                    s.Bold = true;
                }
                break;
            case "nobr": s.Space = WhiteSpace.NoWrap; break;
        }
    }

    // ================= HTML attributes =================

    private void ApplyAttributes(Element e, Style s)
    {
        if (e.Attributes == null) return;
        string tag = e.Tag;
        if (e.Attr("align") is { } align)
        {
            switch (align.ToLowerInvariant())
            {
                case "center" or "middle":
                    if (tag is "table" or "img") s.MarginAutoLeft = s.MarginAutoRight = true;
                    else s.Align = TextAlign.Center;
                    break;
                case "right":
                    if (tag is "img" or "table") s.Float = FloatSide.Right;
                    else s.Align = TextAlign.Right;
                    break;
                case "left":
                    if (tag is "img" or "table") s.Float = FloatSide.Left;
                    else s.Align = TextAlign.Left;
                    break;
            }
        }
        if (tag is "img" or "table" or "td" or "th" or "hr" or "video" or "iframe")
        {
            if (e.Attr("width") is { } w && ParseAttrLength(w) is { } width) s.Width = width;
            if (tag is "img" or "td" or "th" && e.Attr("height") is { } h && ParseAttrLength(h) is { } height && !height.IsPercent) s.Height = height;
        }
        if (e.Attr("bgcolor") is { } bg && TryColor(bg, out var back)) s.Back = _theme.Adapt(back);
        if (tag == "font")
        {
            if (e.Attr("color") is { } fc && TryColor(fc, out var color)) s.Color = _theme.Adapt(color);
            if (e.Attr("size") is { } size && int.TryParse(size.TrimStart('+'), out int n))
            {
                if (size.StartsWith('+') || size.StartsWith('-')) n += 3;
                s.FontSize = Math.Clamp(n, 1, 7) switch { 1 => 10, 2 => 13, 3 => Style.BaseFontSize, 4 => 18, 5 => 24, 6 => 32, _ => 40 };
            }
        }
        if (tag is "td" or "th")
        {
            if (e.Attr("valign") is { } valign)
                s.VAlign = valign.ToLowerInvariant() switch { "top" => VAlign.Top, "bottom" => VAlign.Bottom, _ => VAlign.Middle };
            if (e.Attr("nowrap") != null) s.Space = WhiteSpace.NoWrap;
        }
    }

    private static Len? ParseAttrLength(string text)
    {
        text = text.Trim();
        bool percent = text.EndsWith('%');
        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2];
        if (!float.TryParse(percent ? text[..^1] : text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || v < 0) return null;
        return percent ? Len.Percent(v) : Len.Px(v);
    }

    // ================= style attribute =================

    /// <summary>Splits "a: b; c: d" into lower-case names and values. Semicolons inside parentheses
    /// or quotes (url(data:...;base64,...)) do not split.</summary>
    public static IEnumerable<(string Name, string Value)> Declarations(string style)
    {
        int start = 0, depth = 0;
        char quote = '\0';
        for (int i = 0; i <= style.Length; i++)
        {
            char c = i < style.Length ? style[i] : ';';
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                if (i < style.Length) continue;
            }
            else if (c is '"' or '\'') { quote = c; continue; }
            else if (c == '(') depth++;
            else if (c == ')') depth = Math.Max(0, depth - 1);
            if (c != ';' || (depth > 0 && i < style.Length)) continue;

            int colon = style.IndexOf(':', start, i - start);
            if (colon > start)
            {
                string name = style.Substring(start, colon - start).Trim().ToLowerInvariant();
                string value = style.Substring(colon + 1, i - colon - 1).Trim();
                int important = value.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
                if (important >= 0) value = value[..important].TrimEnd();
                if (name.Length > 0 && value.Length > 0) yield return (name, value.ToLowerInvariant());
            }
            start = i + 1;
        }
    }

    private static void ApplyFontSize(Style s, string value, float parentSize)
    {
        float? size = value switch
        {
            "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" => Style.BaseFontSize, "large" => 18, "x-large" => 24, "xx-large" => 32,
            "smaller" => parentSize * 0.85f, "larger" => parentSize * 1.2f,
            _ => TryLength(value, parentSize, out var len) && !len.IsAuto ? len.Resolve(parentSize) : null,
        };
        if (size is { } px && px > 0) s.FontSize = Math.Clamp(px, 9, 72);
    }

    private void Apply(Style s, string name, string value)
    {
        float em = s.FontSize;
        switch (name)
        {
            case "color":
                if (TryColor(value, out var color)) s.Color = _theme.Adapt(color);
                break;
            case "background-color" or "background":
                foreach (string token in Tokens(value))
                {
                    if (!TryColor(token, out var back)) continue;
                    back = _theme.Adapt(back);
                    if (s.Display == Display.Inline) s.InlineBack = back;
                    else s.Back = back;
                    break;
                }
                break;
            case "font-weight":
                s.Bold = value is "bold" or "bolder" || (int.TryParse(value, out int weight) && weight >= 600);
                break;
            case "font-style": s.Italic = value is "italic" or "oblique"; break;
            case "font-family":
                s.Mono = value.Contains("mono") || value.Contains("consolas") || value.Contains("courier") || value.Contains("d2coding") || value.Contains("menlo");
                break;
            case "text-align":
                s.Align = value switch { "center" => TextAlign.Center, "right" or "end" => TextAlign.Right, _ => TextAlign.Left };
                break;
            case "text-decoration" or "text-decoration-line":
                if (value.Contains("none")) s.Underline = s.Strike = false;
                if (value.Contains("underline")) s.Underline = true;
                if (value.Contains("line-through")) s.Strike = true;
                break;
            case "line-height":
                if (value == "normal") s.LineHeight = 1.3f;
                else if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float factor)) s.LineHeight = Math.Clamp(factor, 0.8f, 4f);
                else if (TryLength(value, em, out var lh) && !lh.IsAuto) s.LineHeight = lh.IsPercent ? Math.Clamp(lh.Value / 100f, 0.8f, 4f) : -Math.Max(1, lh.Value);
                break;
            case "white-space":
                s.Space = value switch { "nowrap" => WhiteSpace.NoWrap, "pre" => WhiteSpace.Pre, "pre-wrap" or "break-spaces" => WhiteSpace.PreWrap, "pre-line" => WhiteSpace.PreLine, _ => WhiteSpace.Normal };
                break;
            case "text-indent":
                if (TryLength(value, em, out var indent) && !indent.IsPercent) s.TextIndent = indent.Value;
                break;
            case "vertical-align":
                switch (value)
                {
                    case "sub": s.Shift -= em * 0.25f; break;
                    case "super": s.Shift += em * 0.4f; break;
                    case "middle": s.VAlign = VAlign.Middle; break;
                    case "top" or "text-top": s.VAlign = VAlign.Top; break;
                    case "bottom" or "text-bottom": s.VAlign = VAlign.Bottom; break;
                    case "baseline": s.VAlign = VAlign.Baseline; break;
                }
                break;
            case "list-style" or "list-style-type":
                foreach (string token in Tokens(value))
                {
                    ListType? type = token switch
                    {
                        "none" => ListType.None, "disc" => ListType.Disc, "circle" => ListType.Circle, "square" => ListType.Square,
                        "decimal" or "decimal-leading-zero" => ListType.Decimal, "lower-alpha" or "lower-latin" => ListType.LowerAlpha,
                        "upper-alpha" or "upper-latin" => ListType.UpperAlpha, "lower-roman" => ListType.LowerRoman, "upper-roman" => ListType.UpperRoman,
                        _ => null,
                    };
                    if (type != null) s.List = type.Value;
                }
                break;
            case "display":
                if (ParseDisplay(value) is { } display) s.Display = display;
                break;
            case "visibility":
                if (value is "hidden" or "collapse") s.Display = Display.None;
                break;
            case "float":
                s.Float = value switch { "left" => FloatSide.Left, "right" => FloatSide.Right, _ => FloatSide.None };
                break;
            case "clear":
                s.Clear = value switch { "left" => ClearSide.Left, "right" => ClearSide.Right, "both" => ClearSide.Both, _ => ClearSide.None };
                break;
            case "box-sizing": s.BorderBox = value == "border-box"; break;
            case "overflow" or "overflow-x":
                if (value.Contains("auto") || value.Contains("scroll")) s.ScrollX = true;
                break;
            case "width": if (TryLength(value, em, out var w)) s.Width = w; break;
            case "height": if (TryLength(value, em, out var h) && !h.IsPercent) s.Height = h; break;
            case "max-width": if (TryLength(value, em, out var maxWidth)) s.MaxWidth = maxWidth; break;
            case "min-width": if (TryLength(value, em, out var minWidth)) s.MinWidth = minWidth; break;

            case "margin" or "padding":
            {
                var parts = Tokens(value).ToArray();
                if (parts.Length is < 1 or > 4) break;
                var sides = new Len[4];
                bool[] auto = new bool[4];
                bool ok = true;
                for (int i = 0; i < parts.Length && ok; i++)
                {
                    ok = TryLength(parts[i], em, out sides[i]);
                    auto[i] = ok && sides[i].IsAuto;
                }
                if (!ok) break;
                // 1 value: all; 2: vertical horizontal; 3: top horizontal bottom; 4: top right bottom left.
                int[] map = parts.Length switch { 1 => new[] { 0, 0, 0, 0 }, 2 => new[] { 0, 1, 0, 1 }, 3 => new[] { 0, 1, 2, 1 }, _ => new[] { 0, 1, 2, 3 } };
                for (int side = 0; side < 4; side++) SetEdge(s, name, side, sides[map[side]]);
                break;
            }
            case "margin-top" or "margin-right" or "margin-bottom" or "margin-left"
                or "padding-top" or "padding-right" or "padding-bottom" or "padding-left":
                if (TryLength(value, em, out var edge)) SetEdge(s, name[..name.IndexOf('-')], SideOf(name), edge);
                break;

            case "border" or "border-top" or "border-right" or "border-bottom" or "border-left":
            {
                float width = 3;
                Color? borderColor = null;
                bool none = false;
                foreach (string token in Tokens(value))
                {
                    if (token is "none" or "hidden") none = true;
                    else if (BorderWidth(token, em) is { } bw) width = bw;
                    else if (TryColor(token, out var c)) borderColor = _theme.Adapt(c);
                }
                if (none) width = 0;
                for (int side = 0; side < 4; side++)
                    if (name == "border" || side == SideOf(name)) s.SetBorder(side, width, borderColor ?? s.Color);
                break;
            }
            case "border-width":
            {
                var parts = Tokens(value).Select(t => BorderWidth(t, em)).ToArray();
                if (parts.Length is < 1 or > 4 || parts.Any(p => p == null)) break;
                int[] map = parts.Length switch { 1 => new[] { 0, 0, 0, 0 }, 2 => new[] { 0, 1, 0, 1 }, 3 => new[] { 0, 1, 2, 1 }, _ => new[] { 0, 1, 2, 3 } };
                for (int side = 0; side < 4; side++) s.SetBorder(side, parts[map[side]]!.Value, s.BorderColor?[side] ?? s.Color);
                break;
            }
            case "border-color":
                if (TryColor(Tokens(value).FirstOrDefault() ?? "", out var all))
                    for (int side = 0; side < 4; side++) s.SetBorder(side, s.B(side), _theme.Adapt(all));
                break;
            case "border-style":
                if (value is "none" or "hidden")
                    for (int side = 0; side < 4; side++) s.SetBorder(side, 0, default);
                break;
            case "border-top-width" or "border-right-width" or "border-bottom-width" or "border-left-width":
                if (BorderWidth(value, em) is { } sideWidth) s.SetBorder(SideOf(name), sideWidth, s.BorderColor?[SideOf(name)] ?? s.Color);
                break;
            case "border-top-color" or "border-right-color" or "border-bottom-color" or "border-left-color":
                if (TryColor(value, out var sideColor)) s.SetBorder(SideOf(name), s.B(SideOf(name)), _theme.Adapt(sideColor));
                break;
        }
    }

    private static void SetEdge(Style s, string kind, int side, Len value)
    {
        if (kind == "padding")
        {
            if (!value.IsAuto && value.Value >= 0) s.SetPadding(side, value);
            return;
        }
        if (side == 1) s.MarginAutoRight = value.IsAuto;
        if (side == 3) s.MarginAutoLeft = value.IsAuto;
        s.SetMargin(side, value.IsAuto ? Len.Px(0) : value);
    }

    private static int SideOf(string name) =>
        name.Contains("top") ? 0 : name.Contains("right") ? 1 : name.Contains("bottom") ? 2 : 3;

    private static float? BorderWidth(string token, float em) => token switch
    {
        "thin" => 1, "medium" => 3, "thick" => 5,
        _ => char.IsDigit(token[0]) || token[0] == '.' ? TryLength(token, em, out var len) && !len.IsPercent && !len.IsAuto ? len.Value : null : null,
    };

    /// <summary>Splits a value at spaces, keeping "rgb(1, 2, 3)" together.</summary>
    private static IEnumerable<string> Tokens(string value)
    {
        int start = -1, depth = 0;
        for (int i = 0; i <= value.Length; i++)
        {
            char c = i < value.Length ? value[i] : ' ';
            if (c == '(') depth++;
            else if (c == ')') depth = Math.Max(0, depth - 1);
            bool separator = (c == ' ' || c == '\t' || c == '\n') && (depth == 0 || i == value.Length);
            if (!separator && start < 0) start = i;
            else if (separator && start >= 0)
            {
                yield return value.Substring(start, i - start);
                start = -1;
            }
        }
    }

    private static bool TryLength(string text, float em, out Len len)
    {
        len = Len.Auto;
        if (text == "auto") return true;
        int unitStart = text.Length;
        while (unitStart > 0 && (char.IsLetter(text[unitStart - 1]) || text[unitStart - 1] == '%')) unitStart--;
        if (unitStart == 0 || !float.TryParse(text.AsSpan(0, unitStart), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) return false;
        switch (text[unitStart..])
        {
            case "px" or "": len = Len.Px(v); return true;
            case "%": len = Len.Percent(v); return true;
            case "em": len = Len.Px(v * em); return true;
            case "rem": len = Len.Px(v * Style.BaseFontSize); return true;
            case "ex" or "ch": len = Len.Px(v * em / 2); return true;
            case "pt": len = Len.Px(v * 96f / 72f); return true;
            case "pc": len = Len.Px(v * 16); return true;
            case "in": len = Len.Px(v * 96); return true;
            case "cm": len = Len.Px(v * 96f / 2.54f); return true;
            case "mm": len = Len.Px(v * 96f / 25.4f); return true;
            default: return false; // vw, vh, calc(), ...
        }
    }

    public static bool TryColor(string text, out Color color)
    {
        color = default;
        text = text.Trim().ToLowerInvariant();
        if (text.Length == 0) return false;
        if (text == "transparent")
        {
            color = Color.FromArgb(0, 0, 0, 0);
            return true;
        }
        if (text[0] == '#')
        {
            string hex = text[1..];
            if (hex.Length is 3 or 4) hex = string.Concat(hex.Select(c => $"{c}{c}"));
            if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;
            color = hex.Length == 6
                ? Color.FromArgb(255, (int)(v >> 16) & 255, (int)(v >> 8) & 255, (int)v & 255)
                : Color.FromArgb((int)v & 255, (int)(v >> 24) & 255, (int)(v >> 16) & 255, (int)(v >> 8) & 255);
            return true;
        }
        int open = text.IndexOf('(');
        if (open > 0 && text.EndsWith(')'))
        {
            string function = text[..open];
            var parts = text[(open + 1)..^1].Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return false;
            float Number(string part, float percentOf)
            {
                bool percent = part.EndsWith('%');
                if (part.EndsWith("deg")) part = part[..^3];
                return float.TryParse(percent ? part[..^1] : part, NumberStyles.Float, CultureInfo.InvariantCulture, out float n) ? percent ? n * percentOf / 100f : n : 0;
            }
            int alpha = parts.Length > 3 ? Math.Clamp((int)Math.Round(Number(parts[3], 1) * 255), 0, 255) : 255;
            if (function is "rgb" or "rgba")
            {
                color = Color.FromArgb(alpha, Clamp(Number(parts[0], 255)), Clamp(Number(parts[1], 255)), Clamp(Number(parts[2], 255)));
                return true;
            }
            if (function is "hsl" or "hsla")
            {
                float h = (Number(parts[0], 360) % 360 + 360) % 360 / 60f, sat = Math.Clamp(Number(parts[1], 1), 0, 1), l = Math.Clamp(Number(parts[2], 1), 0, 1);
                float chroma = (1 - Math.Abs(2 * l - 1)) * sat, x = chroma * (1 - Math.Abs(h % 2 - 1)), m = l - chroma / 2;
                (float R, float G, float B) rgb = ((int)h) switch
                {
                    0 => (chroma, x, 0f), 1 => (x, chroma, 0f), 2 => (0f, chroma, x), 3 => (0f, x, chroma), 4 => (x, 0f, chroma), _ => (chroma, 0f, x),
                };
                color = Color.FromArgb(alpha, Clamp((rgb.R + m) * 255), Clamp((rgb.G + m) * 255), Clamp((rgb.B + m) * 255));
                return true;
            }
            return false;
        }
        if (!text.All(char.IsAsciiLetter)) return false;
        var named = Color.FromName(text.Replace("grey", "gray"));
        if (!named.IsKnownColor || named.IsSystemColor) return false;
        color = Color.FromArgb(named.A, named.R, named.G, named.B);
        return true;
    }

    private static int Clamp(float v) => Math.Clamp((int)Math.Round(v), 0, 255);
}
