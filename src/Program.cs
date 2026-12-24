using System.Diagnostics;
using System.Globalization;
using System.Text;
using TinyWebViewClient;

namespace TinyWebView;

internal static class Program
{
    /// <summary>
    /// <c>TinyWebView.exe --parent 0x1234</c>: the viewer as a child window of that window (of another process).
    /// <c>TinyWebView.exe [file.html]</c>: a window of its own, for trying the viewer out.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        IntPtr parent = ParseParent(args);
        if (parent == IntPtr.Zero)
        {
            Application.Run(new StandaloneForm(args.FirstOrDefault(a => !a.StartsWith("--"))));
            return;
        }

        // Embedded: no Form. A Form is a top-level window and would set an owner, which on a child
        // window replaces the parent. The panel alone is the child; the context runs the messages.
        using var context = new ApplicationContext();
        using var panel = new HtmlPanel(parent);
        panel.HandleDestroyed += (_, _) => context.ExitThread(); // the host destroyed its window
        panel.CloseRequested += (_, _) => context.ExitThread();
        panel.CreateControl();
        Application.Run(context);
    }

    private static IntPtr ParseParent(string[] args)
    {
        int i = Array.IndexOf(args, TinyWebViewProtocol.ParentArgument);
        if (i < 0 || i + 1 >= args.Length) return IntPtr.Zero;
        string text = args[i + 1];
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return long.TryParse(hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? new IntPtr(value)
            : IntPtr.Zero;
    }
}

/// <summary>The viewer in a window of its own: opens the file given on the command line or dropped on it.</summary>
internal sealed class StandaloneForm : Form
{
    private readonly HtmlPanel _panel = new() { Dock = DockStyle.Fill };
    private readonly StatusStrip _statusStrip = new();
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    /// <summary>"TinyWebView 1.0.2": the name and the Version of the csproj, for the title bar.</summary>
    private static readonly string AppTitle = "TinyWebView " + (typeof(StandaloneForm).Assembly.GetName().Version?.ToString(3) ?? "");

    public StandaloneForm(string? path)
    {
        Text = AppTitle;
        using (var icon = typeof(StandaloneForm).Assembly.GetManifestResourceStream("TinyWebView.ico"))
            if (icon != null) Icon = new Icon(icon);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(900, 700);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        _statusStrip.Items.Add(_status);
        Controls.Add(_panel);
        Controls.Add(_statusStrip);

        _panel.StatusChanged += text => _status.Text = text;
        _panel.LinkClicked += url =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) Open(files[0]);
        };

        if (Environment.GetEnvironmentVariable("TINYWEBVIEW_DARK") == "1") _panel.SetTheme(true, Color.FromArgb(32, 32, 32), Color.FromArgb(224, 224, 224));
        if (path != null) Open(path);
        else _panel.SetHtml("<p>HTML 파일을 이 창에 끌어다 놓거나, <code>TinyWebView.exe 파일.html</code>로 실행하세요.</p>", null);
    }

    private void Open(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            _panel.SetHtml(File.ReadAllText(full), new Uri(full).AbsoluteUri);
            Text = Path.GetFileName(full) + " - " + AppTitle;
        }
        catch (Exception ex)
        {
            _panel.SetHtml("<p>파일을 열 수 없습니다: " + System.Net.WebUtility.HtmlEncode(ex.Message) + "</p>", null);
        }
    }
}
