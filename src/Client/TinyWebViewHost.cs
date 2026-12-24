using System.Diagnostics;

namespace TinyWebViewClient;

/// <summary>
/// Shows HTML with TinyWebView.exe, which runs as a separate process and puts its window inside this
/// control. To use it in a program: compile this file and TinyWebViewProtocol.cs into it, and ship
/// TinyWebView.exe (with its dll and json files) next to the program's exe.
/// <para>The viewer process starts when the control gets its window, and again by itself if it ended
/// unexpectedly; the document and theme set here are sent again then.</para>
/// </summary>
public sealed class TinyWebViewHost : Control
{
    private Process? _process;
    private IntPtr _child;
    private string? _html, _baseUrl;
    private (bool Dark, Color Back, Color Text)? _theme;
    private DateTime _lastStart;
    private bool _stopped;

    public TinyWebViewHost()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Selectable, true);
        TabStop = true;
    }

    /// <summary>Full path of TinyWebView.exe. Default: next to the program.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string ExePath { get; set; } = Path.Combine(AppContext.BaseDirectory, "TinyWebView.exe");

    /// <summary>The viewer's window exists and takes commands.</summary>
    public bool IsReady => _child != IntPtr.Zero && TinyWebViewProtocol.IsWindow(_child);

    /// <summary>Why the viewer could not be started, or null.</summary>
    public string? StartError { get; private set; }

    /// <summary>The user clicked a link. The argument is the absolute URL.</summary>
    public event Action<string>? LinkClicked;
    /// <summary>The URL under the mouse, or an empty string.</summary>
    public event Action<string>? StatusTextChanged;
    /// <summary>What the shown document contains that the viewer cannot show: codes such as "iframe",
    /// "video", "svg", "math", "image" (pictures that did not load), "empty". Empty when all was shown.</summary>
    public event Action<IReadOnlyList<string>>? Reported;
    /// <summary>The viewer process ended without being asked to.</summary>
    public event EventHandler? ViewerExited;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x02000000; // WS_CLIPCHILDREN: this control never paints over the viewer
            return cp;
        }
    }

    /// <summary>Shows a document. <paramref name="baseUrl"/> resolves its relative links and pictures.</summary>
    public void SetHtml(string html, string? baseUrl)
    {
        _html = html;
        _baseUrl = baseUrl;
        if (IsReady) SendHtml();
        else EnsureStarted();
    }

    public void SetTheme(bool dark, Color back, Color text)
    {
        _theme = (dark, back, text);
        BackColor = back;
        if (IsReady) SendTheme();
    }

    /// <summary>Copies the selected text to the clipboard.</summary>
    public void Copy() => SendCommand("copy");
    public void SelectAll() => SendCommand("selectall");
    /// <summary>Opens the viewer's find box.</summary>
    public void Find() => SendCommand("find");
    /// <summary>1 is the normal size.</summary>
    public void SetZoom(float zoom) => SendCommand(FormattableString.Invariant($"zoom:{zoom:0.##}"));

    private void SendCommand(string command)
    {
        if (IsReady) TinyWebViewProtocol.Send(_child, Handle, TinyWebViewProtocol.Command, command);
    }

    private void SendHtml()
    {
        if (_html != null) TinyWebViewProtocol.Send(_child, Handle, TinyWebViewProtocol.SetHtml, (_baseUrl ?? "").ReplaceLineEndings(" ") + "\n" + _html, 10000);
    }

    private void SendTheme()
    {
        if (_theme is not var (dark, back, text)) return;
        static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        TinyWebViewProtocol.Send(_child, Handle, TinyWebViewProtocol.SetTheme, $"{(dark ? "dark" : "light")};{Hex(back)};{Hex(text)}");
    }

    // ================= the viewer process =================

    private void EnsureStarted()
    {
        if (_stopped || !IsHandleCreated || _process is { HasExited: false }) return;
        // A viewer that keeps ending is not restarted in a loop.
        if (DateTime.UtcNow - _lastStart < TimeSpan.FromSeconds(3)) return;
        _lastStart = DateTime.UtcNow;
        _process?.Dispose();
        _process = null;
        _child = IntPtr.Zero;

        var process = new Process
        {
            StartInfo = new ProcessStartInfo(ExePath, $"{TinyWebViewProtocol.ParentArgument} 0x{Handle.ToInt64():X}") { UseShellExecute = false },
            EnableRaisingEvents = true,
        };
        process.Exited += (_, _) =>
        {
            // Raised on a thread-pool thread.
            if (!IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (_process != process) return;
                    _child = IntPtr.Zero;
                    Invalidate();
                    if (_stopped) return;
                    ViewerExited?.Invoke(this, EventArgs.Empty);
                    // Shows the document again in a new viewer, unless this one ended right after its start.
                    if (_html != null) EnsureStarted();
                });
            }
            catch (InvalidOperationException) { /* the window is gone */ }
        };
        try
        {
            process.Start();
            _process = process;
            StartError = null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            process.Dispose();
            StartError = ex.Message;
            Invalidate();
        }
    }

    /// <summary>Asks the viewer to close and waits shortly; ends it if it does not. Call this before
    /// the host window is destroyed, so that a viewer that hangs cannot hold up the host.</summary>
    public void Stop()
    {
        _stopped = true;
        var process = _process;
        if (process == null) return;
        _process = null;
        try
        {
            if (!process.HasExited)
            {
                if (_child != IntPtr.Zero) TinyWebViewProtocol.PostMessage(_child, TinyWebViewProtocol.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                if (!process.WaitForExit(2000)) process.Kill();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it ended meanwhile */ }
        finally
        {
            _child = IntPtr.Zero;
            process.Dispose();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // The viewer is a child of this window; a new window needs a new viewer.
        _lastStart = default;
        if (_process is { HasExited: false } old)
        {
            try { old.Kill(); } catch (InvalidOperationException) { }
        }
        EnsureStarted();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == (int)TinyWebViewProtocol.WM_CHILD_READY)
        {
            // Anyone can post this message: only a window of the process started here is accepted.
            TinyWebViewProtocol.GetWindowThreadProcessId(m.WParam, out uint pid);
            if (_process != null && pid == (uint)_process.Id)
            {
                _child = m.WParam;
                FitChild();
                SendTheme();
                SendHtml();
                if (Focused) TinyWebViewProtocol.SetFocus(_child);
            }
            return;
        }
        if (m.Msg == TinyWebViewProtocol.WM_COPYDATA && m.WParam == _child && _child != IntPtr.Zero)
        {
            var (code, text) = TinyWebViewProtocol.Read(m.LParam);
            m.Result = 1;
            // Answer at once; the viewer waits for this message to return.
            BeginInvoke(() =>
            {
                switch (code)
                {
                    case TinyWebViewProtocol.LinkClicked: LinkClicked?.Invoke(text); break;
                    case TinyWebViewProtocol.StatusText: StatusTextChanged?.Invoke(text); break;
                    case TinyWebViewProtocol.Report: Reported?.Invoke(text.Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                }
            });
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        FitChild();
    }

    private void FitChild()
    {
        if (_child != IntPtr.Zero) TinyWebViewProtocol.MoveWindow(_child, 0, 0, ClientSize.Width, ClientSize.Height, true);
    }

    // The keyboard belongs to the viewer whenever this control has it.
    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        if (IsReady) TinyWebViewProtocol.SetFocus(_child);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var back = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(back, ClientRectangle);
        if (StartError == null) return;
        TextRenderer.DrawText(e.Graphics, "TinyWebView.exe를 실행하지 못했습니다: " + StartError, Font, Rectangle.Inflate(ClientRectangle, -12, -12), ForeColor,
            TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Stop();
        base.Dispose(disposing);
    }
}
