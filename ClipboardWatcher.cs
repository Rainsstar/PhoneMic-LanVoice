using System.Runtime.InteropServices;

namespace LanVoiceInput;

public sealed class ClipboardWatcher : NativeWindow, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private readonly Func<bool> _isSuppressed;
    private string _lastText = "";
    private DateTime _lastEmitUtc = DateTime.MinValue;
    private bool _disposed;

    public event Action<string>? PcClipboardTextCopied;

    public ClipboardWatcher(Func<bool> isSuppressed)
    {
        _isSuppressed = isSuppressed;
        CreateHandle(new CreateParams
        {
            Caption = "LanVoiceClipboardWatcher",
            Style = 0
        });
        AddClipboardFormatListener(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            HandleClipboardUpdate();
        }
        base.WndProc(ref m);
    }

    private void HandleClipboardUpdate()
    {
        if (_isSuppressed()) return;

        try
        {
            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)) return;
            var text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.Length > 65536) text = text[..65536];

            var now = DateTime.UtcNow;
            if (string.Equals(text, _lastText, StringComparison.Ordinal) &&
                (now - _lastEmitUtc).TotalSeconds < 2)
            {
                return;
            }

            _lastText = text;
            _lastEmitUtc = now;
            PcClipboardTextCopied?.Invoke(text);
        }
        catch
        {
            // Ignore transient clipboard lock from other apps
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(Handle);
            DestroyHandle();
        }
    }
}
