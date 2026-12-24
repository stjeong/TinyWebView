using System.Runtime.InteropServices;

namespace TinyWebViewClient;

/// <summary>
/// What a host program and TinyWebView.exe agree on. Both compile this one file.
/// <para>Flow: the host starts <c>TinyWebView.exe --parent 0x&lt;HWND&gt;</c>; TinyWebView creates its window as a
/// child of that HWND and posts <see cref="WM_CHILD_READY"/> (wParam = its HWND) to it. From then on the
/// host sends commands to that HWND with WM_COPYDATA, and TinyWebView sends notifications back the same way.
/// In every WM_COPYDATA, dwData is the command and lpData a UTF-16 string.</para>
/// </summary>
internal static class TinyWebViewProtocol
{
    public const string ParentArgument = "--parent";

    /// <summary>Posted by the view to its parent when its window exists. wParam = the view's HWND.</summary>
    public static readonly uint WM_CHILD_READY = RegisterWindowMessage("TinyWebView.ChildReady");

    // ---- host → view ----
    /// <summary>Shows a document. Text: the base URL (may be empty), a line feed, then the HTML.
    /// What the host adds around the document itself (a header line) goes into an element with the
    /// attribute <c>data-chrome</c>, so that it does not count when the view reports an empty document.</summary>
    public const int SetHtml = 1;
    /// <summary>Colours. Text: "dark" or "light", then ";#rrggbb" for the background and the text.</summary>
    public const int SetTheme = 2;
    /// <summary>Text: "copy", "selectall", "find", "top" or "zoom:1.25".</summary>
    public const int Command = 3;

    // ---- view → host ----
    /// <summary>The user clicked a link. Text: the absolute URL. The host decides what to do with it.</summary>
    public const int LinkClicked = 101;
    /// <summary>Text for a status bar: the URL under the mouse, or empty.</summary>
    public const int StatusText = 102;
    /// <summary>What the view could not show in the current document. Text: codes separated by commas
    /// (iframe, video, audio, object, svg, math, canvas, form, image, empty), or empty when all was shown.</summary>
    public const int Report = 103;

    public const int WM_CLOSE = 0x0010;
    public const int WM_COPYDATA = 0x004A;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_SYSKEYDOWN = 0x0104;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public nint dwData;
        public int cbData;
        public IntPtr lpData;
    }

    /// <summary>Sends a command with its text and waits for it to be handled, at most
    /// <paramref name="timeoutMs"/>. False when the target is gone, hung or refused the command.</summary>
    public static bool Send(IntPtr target, IntPtr sender, int command, string text, uint timeoutMs = 3000)
    {
        if (target == IntPtr.Zero || !IsWindow(target)) return false;
        IntPtr buffer = Marshal.StringToHGlobalUni(text);
        try
        {
            var data = new COPYDATASTRUCT { dwData = command, cbData = (text.Length + 1) * sizeof(char), lpData = buffer };
            IntPtr sent = SendMessageTimeout(target, WM_COPYDATA, sender, ref data, SMTO_ABORTIFHUNG, timeoutMs, out IntPtr result);
            return sent != IntPtr.Zero && result != IntPtr.Zero;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Reads a received WM_COPYDATA. The memory is only valid while the message is handled.</summary>
    public static (int Command, string Text) Read(IntPtr lParam)
    {
        var data = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        string text = data.lpData == IntPtr.Zero || data.cbData <= 0
            ? ""
            : Marshal.PtrToStringUni(data.lpData, data.cbData / sizeof(char)).TrimEnd('\0');
        return ((int)data.dwData, text);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, ref COPYDATASTRUCT lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, [MarshalAs(UnmanagedType.Bool)] bool repaint);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);
}
