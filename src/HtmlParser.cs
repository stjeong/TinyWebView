using System.Net;

namespace TinyWebView;

internal abstract class Node
{
    public Element? Parent;
}

internal sealed class TextNode : Node
{
    public string Text = "";
}

internal sealed class Element : Node
{
    public readonly string Tag;
    public Dictionary<string, string>? Attributes;
    public readonly List<Node> Children = new();

    public Element(string tag) => Tag = tag;

    public string? Attr(string name) => Attributes != null && Attributes.TryGetValue(name, out var value) ? value : null;

    public void Add(Node node)
    {
        node.Parent = this;
        Children.Add(node);
    }
}

internal sealed class HtmlDocument
{
    public readonly Element Body = new("body");
    public string? BaseHref;
}

/// <summary>
/// A forgiving HTML parser for article markup: it never fails, closes what the author left open, and
/// drops what a reader cannot use (scripts, style sheets, the head).
/// </summary>
internal static class HtmlParser
{
    private static readonly HashSet<string> Void = new()
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };

    /// <summary>Their content is not markup and is not shown.</summary>
    private static readonly HashSet<string> Skipped = new()
        { "script", "style", "template", "title", "textarea", "iframe", "noembed", "noframes", "select" };

    /// <summary>Starting one of these ends an open paragraph.</summary>
    private static readonly HashSet<string> EndsParagraph = new()
    {
        "address", "article", "aside", "blockquote", "center", "details", "dir", "div", "dl", "fieldset", "figcaption", "figure",
        "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "menu", "nav", "ol", "p", "pre",
        "section", "summary", "table", "ul",
    };

    private static readonly string[] ParagraphScope = { "td", "th", "caption", "table", "button", "object" };
    private static readonly string[] CellScope = { "td", "th", "caption", "table" };

    public static HtmlDocument Parse(string html)
    {
        var doc = new HtmlDocument();
        var stack = new List<Element> { doc.Body };
        int i = 0, n = html.Length;

        void AddText(int from, int to)
        {
            if (to > from) stack[^1].Add(new TextNode { Text = WebUtility.HtmlDecode(html.Substring(from, to - from)) });
        }

        // Closes the nearest open element named in targets, unless one of the boundaries is met first.
        void CloseImplied(string[] targets, string[] boundaries)
        {
            for (int k = stack.Count - 1; k > 0; k--)
            {
                string tag = stack[k].Tag;
                if (Array.IndexOf(targets, tag) >= 0)
                {
                    stack.RemoveRange(k, stack.Count - k);
                    return;
                }
                if (Array.IndexOf(boundaries, tag) >= 0) return;
            }
        }

        while (i < n)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0)
            {
                AddText(i, n);
                break;
            }
            AddText(i, lt);
            i = lt;

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (string.CompareOrdinal(html, i, "<![CDATA[", 0, 9) == 0)
            {
                int end = html.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                int stop = end < 0 ? n : end;
                stack[^1].Add(new TextNode { Text = html.Substring(i + 9, stop - i - 9) });
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (i + 1 < n && (html[i + 1] == '!' || html[i + 1] == '?'))
            {
                int end = html.IndexOf('>', i);
                i = end < 0 ? n : end + 1;
                continue;
            }

            bool closing = i + 1 < n && html[i + 1] == '/';
            int nameStart = i + (closing ? 2 : 1);
            if (nameStart >= n || !char.IsAsciiLetter(html[nameStart]))
            {
                // A lone "<" is text.
                stack[^1].Add(new TextNode { Text = "<" });
                i++;
                continue;
            }
            int p = nameStart;
            while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>' && html[p] != '/') p++;
            string name = html.Substring(nameStart, p - nameStart).ToLowerInvariant();

            if (closing)
            {
                int end = html.IndexOf('>', p);
                i = end < 0 ? n : end + 1;
                if (name == "br")
                {
                    stack[^1].Add(new Element("br"));
                    continue;
                }
                bool structural = name is "table" or "tr" or "td" or "th" or "thead" or "tbody" or "tfoot" or "caption";
                for (int k = stack.Count - 1; k > 0; k--)
                {
                    string tag = stack[k].Tag;
                    if (tag == name)
                    {
                        stack.RemoveRange(k, stack.Count - k);
                        break;
                    }
                    // An end tag inside a table cell never closes something outside that cell.
                    if (!structural && Array.IndexOf(CellScope, tag) >= 0) break;
                }
                continue;
            }

            // ---- attributes ----
            Dictionary<string, string>? attributes = null;
            bool selfClosing = false;
            while (p < n)
            {
                while (p < n && char.IsWhiteSpace(html[p])) p++;
                if (p >= n) break;
                if (html[p] == '>')
                {
                    p++;
                    break;
                }
                if (html[p] == '/')
                {
                    selfClosing = p + 1 < n && html[p + 1] == '>';
                    p++;
                    continue;
                }
                int attrStart = p;
                while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '=' && html[p] != '>' && html[p] != '/') p++;
                string attrName = html.Substring(attrStart, p - attrStart).ToLowerInvariant();
                while (p < n && char.IsWhiteSpace(html[p])) p++;
                string value = "";
                if (p < n && html[p] == '=')
                {
                    p++;
                    while (p < n && char.IsWhiteSpace(html[p])) p++;
                    if (p < n && (html[p] == '"' || html[p] == '\''))
                    {
                        char quote = html[p];
                        int close = html.IndexOf(quote, p + 1);
                        if (close < 0) close = n;
                        value = html.Substring(p + 1, close - p - 1);
                        p = Math.Min(n, close + 1);
                    }
                    else
                    {
                        int valueStart = p;
                        while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>') p++;
                        value = html.Substring(valueStart, p - valueStart);
                    }
                }
                if (attrName.Length == 0)
                {
                    if (p == attrStart) p++; // a stray character: skip it
                    continue;
                }
                (attributes ??= new Dictionary<string, string>()).TryAdd(attrName, value.Contains('&') ? WebUtility.HtmlDecode(value) : value);
            }
            i = p;

            if (name is "html" or "head" or "body" or "meta" or "link") continue;
            if (name == "base")
            {
                if (attributes != null && attributes.TryGetValue("href", out var href)) doc.BaseHref ??= href;
                continue;
            }
            if (name is "svg" or "math")
            {
                // Kept as one opaque element: the layout shows a note in its place.
                if (!selfClosing) i = SkipNested(html, i, name);
                stack[^1].Add(new Element(name) { Attributes = attributes });
                continue;
            }
            if (Skipped.Contains(name))
            {
                if (!selfClosing)
                {
                    int end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                    int close = end < 0 ? -1 : html.IndexOf('>', end);
                    i = close < 0 ? n : close + 1;
                }
                if (name is "iframe" or "select" or "textarea") stack[^1].Add(new Element(name) { Attributes = attributes });
                continue;
            }

            if (EndsParagraph.Contains(name)) CloseImplied(new[] { "p" }, ParagraphScope);
            switch (name)
            {
                case "li": CloseImplied(new[] { "li" }, new[] { "ul", "ol", "menu", "dir", "table", "td", "th" }); break;
                case "dt" or "dd": CloseImplied(new[] { "dt", "dd" }, new[] { "dl", "table", "td", "th" }); break;
                case "tr": CloseImplied(new[] { "tr" }, new[] { "table" }); break;
                case "td" or "th": CloseImplied(new[] { "td", "th" }, new[] { "tr", "table" }); break;
                case "thead" or "tbody" or "tfoot": CloseImplied(new[] { "thead", "tbody", "tfoot" }, new[] { "table" }); break;
                case "option": CloseImplied(new[] { "option" }, new[] { "select" }); break;
                case "a": CloseImplied(new[] { "a" }, new[] { "td", "th", "table", "div", "p", "li", "blockquote" }); break;
            }

            var element = new Element(name) { Attributes = attributes };
            stack[^1].Add(element);
            if (!Void.Contains(name)) stack.Add(element);
        }
        return doc;
    }

    /// <summary>Returns the position after the end tag that closes <paramref name="name"/>, counting nested ones.</summary>
    private static int SkipNested(string html, int from, string name)
    {
        int depth = 1, i = from;
        while (depth > 0)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0) return html.Length;
            bool closing = lt + 1 < html.Length && html[lt + 1] == '/';
            int start = lt + (closing ? 2 : 1);
            if (string.Compare(html, start, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                int after = start + name.Length;
                if (after >= html.Length || !char.IsLetterOrDigit(html[after])) depth += closing ? -1 : 1;
            }
            int gt = html.IndexOf('>', lt);
            if (gt < 0) return html.Length;
            i = gt + 1;
        }
        return i;
    }
}
