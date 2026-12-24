using System.Text;

namespace TinyWebView;

internal enum BoxKind { Block, Image, Table, Cell }

/// <summary>A rectangle of the layout: a block, an image, a table or a table cell.</summary>
internal sealed class Box
{
    public BoxKind Kind;
    public Element? El;
    public Style Style = null!;
    public bool Anonymous;
    /// <summary>Floats inside do not reach out, and floats outside do not reach in.</summary>
    public bool IsBfcRoot;

    /// <summary>Block-level children. A box has either these or <see cref="Inlines"/>.</summary>
    public List<Box>? Children;
    public List<InlineItem>? Inlines;
    public List<Line>? Lines;

    // Border box in device pixels: X, Y relative to the parent's border box; Abs* in the document.
    public float X, Y, W, H, AbsX, AbsY;
    public float ML, MT, MR, MB, PL, PT, PR, PB, BL, BT, BR, BB;

    // Horizontal scrolling of content wider than the box (pre, wide tables).
    public Box? Up;            // the containing box; set by the layout
    public Box? Scroller;      // the nearest scrolling ancestor
    public float ScrollX, ScrollMax, BarHeight;

    public string? Marker;     // list item: "1." or a bullet name
    public ImageEntry? Image;
    public string? Alt;
    public int Col, Row, ColSpan = 1, RowSpan = 1;
    public float Grid;         // table: thickness of the lines between the cells, in CSS pixels

    public float ContentLeft => BL + PL;
    public float ContentWidth => Math.Max(0, W - BL - BR - PL - PR);
}

internal enum ItemKind { Text, Atom, Break, Float }

/// <summary>One piece of the inline content of a block, in document order.</summary>
internal sealed class InlineItem
{
    public ItemKind Kind;
    public string Text = "";
    public Style Style = null!;
    public Box? Box;           // Atom, Float

    // Measured for one scale.
    public GdiFont? Font;
    public int[]? Cum;
    public float MeasuredScale;
}

internal sealed class Line
{
    public Box Block = null!;
    public float Y, Height, Baseline;
    public readonly List<Frag> Frags = new();
    /// <summary>The line ended because the text did not fit, not because of a line break.</summary>
    public bool Wrapped;
    /// <summary>The wrap removed a space, which a copy of the text puts back.</summary>
    public bool SpaceDropped;
}

/// <summary>A run of text of one item on one line, or an inline box (image).</summary>
internal sealed class Frag
{
    public InlineItem Item = null!;
    public Line Line = null!;
    public int Start, Length;
    public float X, Y, W, H;   // relative to the block's border box
    public float AbsX, AbsY;
    public Box? Scroller;
    public int Index;          // in the document's list of fragments
}

/// <summary>Builds the box tree from the element tree, and notes what could not be shown.</summary>
internal sealed class BoxBuilder
{
    private readonly StyleResolver _styles;
    private readonly Theme _theme;
    private readonly ImageStore _images;
    private readonly Uri? _base;

    /// <summary>Codes of content the viewer cannot show (see TinyWebViewProtocol.Report).</summary>
    public readonly SortedSet<string> Unsupported = new();
    /// <summary>Visible characters and pictures of the document, without what the host marked data-chrome.</summary>
    public int TextLength, ImageCount;

    public BoxBuilder(Theme theme, ImageStore images, Uri? baseUri)
    {
        _theme = theme;
        _styles = new StyleResolver(theme);
        _images = images;
        _base = baseUri;
    }

    public Box Build(Element body)
    {
        var style = _styles.Root();
        style.SetPadding(0, Len.Px(14));
        style.SetPadding(2, Len.Px(20));
        style.SetPadding(1, Len.Px(18));
        style.SetPadding(3, Len.Px(18));
        var root = new Box { Kind = BoxKind.Block, El = body, Style = style, IsBfcRoot = true };
        BuildChildren(root, body);
        return root;
    }

    public string? Resolve(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return url;
        if (_base != null) return Uri.TryCreate(_base, url, out var resolved) ? resolved.AbsoluteUri : null;
        if (url.StartsWith("//")) url = "https:" + url;
        return Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.AbsoluteUri : null;
    }

    // ================= blocks =================

    private void BuildChildren(Box block, Element element)
    {
        var run = new List<InlineItem>();
        var blocks = new List<Box>();
        bool anyBlock = false;

        void Flush()
        {
            Normalize(run);
            if (HasContent(run))
            {
                var style = Style.Inherit(block.Style, true);
                style.Display = Display.Block;
                blocks.Add(new Box { Kind = BoxKind.Block, Style = style, Anonymous = true, Inlines = run });
            }
            run = new List<InlineItem>();
        }

        bool first = true;
        foreach (var child in element.Children)
        {
            // The line break right after <pre> is not part of its text.
            if (first && (element.Tag == "pre" || (element.Tag == "code" && element.Parent is { Tag: "pre" } pre && pre.Children[0] == element)) && child is TextNode { Text: var text } node && text.Length > 0 && text[0] is '\n' or '\r')
                node.Text = text.StartsWith("\r\n") ? text[2..] : text[1..];
            first = false;
            AddNode(child, block.Style, run, box =>
            {
                Flush();
                blocks.Add(box);
                anyBlock = true;
            });
        }

        if (anyBlock)
        {
            Flush();
            block.Children = blocks;
        }
        else
        {
            Normalize(run);
            if (HasContent(run)) block.Inlines = run;
        }
    }

    private void AddNode(Node node, Style parentStyle, List<InlineItem> run, Action<Box> addBlock)
    {
        if (node is TextNode text)
        {
            if (text.Text.Length == 0) return;
            if (text.Text.Contains("$$") || text.Text.Contains("\\(") || text.Text.Contains("\\[") || text.Text.Contains("\\begin{")) Unsupported.Add("math");
            run.Add(new InlineItem { Kind = ItemKind.Text, Text = text.Text, Style = parentStyle });
            return;
        }

        var e = (Element)node;
        if (e.Tag is "input" or "select" or "textarea" or "button")
        {
            if (!(e.Tag == "input" && string.Equals(e.Attr("type"), "hidden", StringComparison.OrdinalIgnoreCase))) Unsupported.Add("form");
            return;
        }
        e = Replace(e);
        var style = _styles.Compute(e, parentStyle);
        if (style.Display == Display.None) return;

        switch (e.Tag)
        {
            case "br":
                run.Add(new InlineItem { Kind = ItemKind.Break, Style = parentStyle });
                return;
            case "wbr":
                run.Add(new InlineItem { Kind = ItemKind.Text, Text = "\u200B", Style = parentStyle });
                return;
            case "img":
            {
                var image = ImageBox(e, style);
                if (style.Float != FloatSide.None) run.Add(new InlineItem { Kind = ItemKind.Float, Box = image, Style = style });
                else if (style.Display == Display.Block) addBlock(image);
                else run.Add(new InlineItem { Kind = ItemKind.Atom, Box = image, Style = style });
                return;
            }
        }

        if (style.Float != FloatSide.None)
        {
            var box = BlockBox(e, style);
            box.IsBfcRoot = true;
            run.Add(new InlineItem { Kind = ItemKind.Float, Box = box, Style = style });
            return;
        }
        if (style.Display == Display.InlineBlock)
        {
            var box = BlockBox(e, style);
            box.IsBfcRoot = true;
            run.Add(new InlineItem { Kind = ItemKind.Atom, Box = box, Style = style });
            return;
        }
        if (style.IsBlockLevel || ContainsBlock(e))
        {
            // An inline element around blocks (a link around a figure) is laid out as a block itself.
            if (style.Display == Display.Inline) style.Display = Display.Block;
            addBlock(BlockBox(e, style));
            return;
        }

        if (e.Tag == "q") run.Add(new InlineItem { Kind = ItemKind.Text, Text = "\u201C", Style = style });
        foreach (var child in e.Children) AddNode(child, style, run, addBlock);
        if (e.Tag == "q") run.Add(new InlineItem { Kind = ItemKind.Text, Text = "\u201D", Style = style });
    }

    private static bool ContainsBlock(Element e)
    {
        foreach (var child in e.Children)
        {
            if (child is not Element c) continue;
            var display = StyleResolver.QuickDisplay(c);
            if (display == Display.None || display == Display.InlineBlock) continue;
            if (display != Display.Inline || ContainsBlock(c)) return true;
        }
        return false;
    }

    private Box BlockBox(Element e, Style style)
    {
        if (style.Display == Display.Table) return TableBox(e, style);
        // Table parts outside a table are plain blocks.
        if (style.Display is Display.Row or Display.RowGroup or Display.Cell or Display.Caption) style.Display = Display.Block;

        var box = new Box { Kind = BoxKind.Block, El = e, Style = style, IsBfcRoot = style.ScrollX };
        if (style.Display == Display.ListItem && style.List != ListType.None) box.Marker = MarkerFor(e, style.List);
        BuildChildren(box, e);
        return box;
    }

    private static string MarkerFor(Element li, ListType type)
    {
        if (type is ListType.Disc or ListType.Circle or ListType.Square) return type.ToString();
        int number = 1;
        if (li.Parent is { } list)
        {
            if (int.TryParse(list.Attr("start"), out int start)) number = start;
            foreach (var sibling in list.Children)
            {
                if (sibling is not Element { Tag: "li" } item) continue;
                if (int.TryParse(item.Attr("value"), out int value)) number = value;
                if (item == li) break;
                number++;
            }
        }
        return type switch
        {
            ListType.LowerAlpha => Alpha(number).ToLowerInvariant(),
            ListType.UpperAlpha => Alpha(number),
            ListType.LowerRoman => Roman(number).ToLowerInvariant(),
            ListType.UpperRoman => Roman(number),
            _ => number.ToString(),
        } + ".";
    }

    private static string Alpha(int n)
    {
        if (n <= 0) return n.ToString();
        var sb = new StringBuilder();
        for (; n > 0; n = (n - 1) / 26) sb.Insert(0, (char)('A' + (n - 1) % 26));
        return sb.ToString();
    }

    private static string Roman(int n)
    {
        if (n is <= 0 or >= 4000) return n.ToString();
        var sb = new StringBuilder();
        int[] values = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
        string[] symbols = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
        for (int i = 0; i < values.Length; i++)
            while (n >= values[i])
            {
                sb.Append(symbols[i]);
                n -= values[i];
            }
        return sb.ToString();
    }

    // ================= images =================

    private Box ImageBox(Element e, Style style)
    {
        var box = new Box { Kind = BoxKind.Image, El = e, Style = style, Alt = e.Attr("alt") };
        if (!style.Chrome) ImageCount++;
        string? url = Resolve(PickSource(e));
        if (url == null) return box;
        bool svg = url.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase)
            || (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
        if (svg) Unsupported.Add("svg");
        else box.Image = _images.Get(url);
        return box;
    }

    /// <summary>The image address. Pages that load images by script keep the real one in a data attribute.</summary>
    private static string? PickSource(Element e)
    {
        string? src = e.Attr("src");
        bool placeholder = string.IsNullOrWhiteSpace(src) || src.StartsWith("data:image/gif", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase);
        if (placeholder)
        {
            foreach (string name in new[] { "data-src", "data-lazy-src", "data-original", "data-actualsrc", "data-url" })
                if (e.Attr(name) is { Length: > 0 } lazy) return lazy;
            string? set = e.Attr("srcset") ?? e.Attr("data-srcset");
            if (!string.IsNullOrWhiteSpace(set))
            {
                string firstCandidate = set.Split(',')[0].Trim();
                int space = firstCandidate.IndexOf(' ');
                return space > 0 ? firstCandidate[..space] : firstCandidate;
            }
        }
        return src;
    }

    // ================= what cannot be shown =================

    /// <summary>Returns a note with a link for content the viewer cannot show; otherwise the element itself.</summary>
    private Element Replace(Element e)
    {
        string? code, what, url = null;
        switch (e.Tag)
        {
            case "iframe":
                code = "iframe";
                what = "임베드된 콘텐츠";
                url = Resolve(e.Attr("src") ?? e.Attr("data-src"));
                if (url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Contains("youtube", StringComparison.OrdinalIgnoreCase)
                    && u.AbsolutePath.StartsWith("/embed/", StringComparison.OrdinalIgnoreCase))
                {
                    what = "YouTube 동영상";
                    url = "https://www.youtube.com/watch?v=" + u.AbsolutePath["/embed/".Length..].Trim('/');
                }
                break;
            case "video" or "audio":
                code = e.Tag;
                what = e.Tag == "video" ? "동영상" : "오디오";
                url = Resolve(e.Attr("src") ?? e.Children.OfType<Element>().FirstOrDefault(c => c.Tag == "source")?.Attr("src"));
                break;
            case "object" or "embed" or "applet":
                code = "object";
                what = "플러그인 콘텐츠";
                url = Resolve(e.Attr("data") ?? e.Attr("src"));
                break;
            case "canvas": code = "canvas"; what = "스크립트로 그리는 그림"; break;
            case "svg": code = "svg"; what = "SVG 그림"; break;
            case "math": code = "math"; what = "수식"; break;
            default: return e;
        }
        Unsupported.Add(code);

        var note = new Element("div")
        {
            Attributes = new Dictionary<string, string>
            {
                ["style"] = "border:1px dashed #999;padding:6px 12px;margin:10px 0;color:#777;font-size:13px;line-height:1.5",
            },
        };
        note.Add(new TextNode { Text = $"[{what}: 이 뷰어에서는 표시할 수 없습니다]" });
        if (e.Tag == "video" && Resolve(e.Attr("poster")) is { } poster)
        {
            note.Add(new Element("br"));
            note.Add(new Element("img") { Attributes = new Dictionary<string, string> { ["src"] = poster } });
        }
        if (url != null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            note.Add(new Element("br"));
            var link = new Element("a") { Attributes = new Dictionary<string, string> { ["href"] = url } };
            link.Add(new TextNode { Text = url });
            note.Add(link);
        }
        note.Parent = e.Parent;
        return note;
    }

    // ================= tables =================

    private Box TableBox(Element e, Style style)
    {
        var table = new Box { Kind = BoxKind.Table, El = e, Style = style, IsBfcRoot = true, Children = new List<Box>() };
        float? cellPadding = float.TryParse(e.Attr("cellpadding"), out float cp) ? cp : null;
        bool hasHeader = false, authorBorders = style.BorderWidth != null;
        int row = 0;

        void AddRow(Element tr, Style groupStyle)
        {
            var rowStyle = _styles.Compute(tr, groupStyle);
            if (rowStyle.Display == Display.None) return;
            bool any = false;
            foreach (var child in tr.Children)
            {
                if (child is not Element ce || StyleResolver.QuickDisplay(ce) != Display.Cell) continue;
                var cellStyle = _styles.Compute(ce, rowStyle);
                if (cellStyle.Display == Display.None) continue;
                if (cellStyle.Back.A == 0) cellStyle.Back = rowStyle.Back;
                if (cellPadding is { } pad && ce.Attr("style")?.Contains("padding") != true)
                    for (int side = 0; side < 4; side++) cellStyle.SetPadding(side, Len.Px(pad));
                hasHeader |= ce.Tag == "th";
                authorBorders |= cellStyle.BorderWidth != null;
                var cell = new Box
                {
                    Kind = BoxKind.Cell, El = ce, Style = cellStyle, IsBfcRoot = true, Row = row,
                    ColSpan = Math.Clamp(int.TryParse(ce.Attr("colspan"), out int cs) ? cs : 1, 1, 100),
                    RowSpan = Math.Clamp(int.TryParse(ce.Attr("rowspan"), out int rs) ? rs : 1, 1, 1000),
                };
                BuildChildren(cell, ce);
                table.Children!.Add(cell);
                any = true;
            }
            if (any) row++;
        }

        foreach (var child in e.Children)
        {
            if (child is not Element c) continue;
            switch (StyleResolver.QuickDisplay(c))
            {
                case Display.Row:
                    AddRow(c, style);
                    break;
                case Display.RowGroup:
                    var groupStyle = _styles.Compute(c, style);
                    foreach (var tr in c.Children.OfType<Element>())
                        if (StyleResolver.QuickDisplay(tr) == Display.Row) AddRow(tr, groupStyle);
                    break;
                case Display.Caption:
                    var captionStyle = _styles.Compute(c, style);
                    captionStyle.Display = Display.Block;
                    var caption = new Box { Kind = BoxKind.Block, El = c, Style = captionStyle, IsBfcRoot = true };
                    BuildChildren(caption, c);
                    table.Children.Add(caption);
                    break;
            }
        }

        // Lines between the cells: asked for with border="1", or a data table (it has header cells)
        // whose author left the look to a style sheet this viewer does not read.
        string? border = e.Attr("border");
        bool lines = border != null ? border != "0" : hasHeader && !authorBorders;
        if (lines)
        {
            table.Grid = 1;
            foreach (var cell in table.Children)
                if (cell is { Kind: BoxKind.Cell, El.Tag: "th" } && cell.Style.Back.A == 0) cell.Style.Back = _theme.CodeBack;
        }

        if (style.Float != FloatSide.None) return table;

        // A table wider than the page scrolls inside this box instead of being cut off.
        var wrapStyle = Style.Inherit(style, true);
        wrapStyle.Display = Display.Block;
        wrapStyle.ScrollX = true;
        wrapStyle.SetMargin(0, style.M(0));
        wrapStyle.SetMargin(2, style.M(2));
        style.SetMargin(0, Len.Px(0));
        style.SetMargin(2, Len.Px(0));
        return new Box { Kind = BoxKind.Block, Style = wrapStyle, Anonymous = true, IsBfcRoot = true, Children = new List<Box> { table } };
    }

    // ================= white space =================

    /// <summary>Applies the white-space rules to the text of a run: collapses spaces across items,
    /// or keeps them for preformatted text.</summary>
    private void Normalize(List<InlineItem> run)
    {
        bool previousSpace = true;
        var sb = new StringBuilder();
        for (int i = 0; i < run.Count; i++)
        {
            var item = run[i];
            if (item.Kind == ItemKind.Atom) previousSpace = false;
            else if (item.Kind == ItemKind.Break) previousSpace = true;
            if (item.Kind != ItemKind.Text) continue;

            sb.Clear();
            var mode = item.Style.Space;
            if (mode is WhiteSpace.Pre or WhiteSpace.PreWrap)
            {
                int column = 0;
                foreach (char c in item.Text)
                {
                    switch (c)
                    {
                        case '\r': break;
                        case '\n': sb.Append('\n'); column = 0; break;
                        case '\t':
                            int spaces = 8 - column % 8;
                            sb.Append(' ', spaces);
                            column += spaces;
                            break;
                        default: sb.Append(c); column++; break;
                    }
                }
                previousSpace = false;
            }
            else
            {
                foreach (char c in item.Text)
                {
                    if (c == '\n' && mode == WhiteSpace.PreLine)
                    {
                        sb.Append('\n');
                        previousSpace = true;
                    }
                    else if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                    {
                        if (!previousSpace) sb.Append(' ');
                        previousSpace = true;
                    }
                    else if (c != '\u00AD') // soft hyphen
                    {
                        sb.Append(c);
                        previousSpace = false;
                    }
                }
            }
            if (sb.Length == 0)
            {
                run.RemoveAt(i--);
                continue;
            }
            item.Text = sb.ToString();
            if (!item.Style.Chrome)
                foreach (char c in item.Text)
                    if (c != ' ' && c != '\n') TextLength++;
        }
    }

    private static bool HasContent(List<InlineItem> run)
    {
        foreach (var item in run)
            if (item.Kind != ItemKind.Text || item.Text != " ") return true;
        return false;
    }
}
