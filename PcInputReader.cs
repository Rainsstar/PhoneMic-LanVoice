using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace LanVoiceInput;

public static class PcInputReader
{
    public sealed record ReadResult(bool Supported, string Text, string AppName);
    public sealed record FocusStatus(bool IsEditableInput, string AppName, string Reason);

    /// <summary>
    /// 检测当前系统键盘焦点是否位于可编辑输入框内（Win32 Caret + UIA 双层检测）。
    /// </summary>
    public static FocusStatus CheckEditableFocus()
    {
        try
        {
            IntPtr fgHwnd = GetForegroundWindow();
            if (fgHwnd == IntPtr.Zero)
                return new FocusStatus(false, "", "无前台窗口");

            uint fgTid = GetWindowThreadProcessId(fgHwnd, out uint fgPid);
            if (fgPid == (uint)Environment.ProcessId)
                return new FocusStatus(false, "", "本程序窗口");

            string appName = "";
            try
            {
                using var proc = Process.GetProcessById((int)fgPid);
                appName = proc.ProcessName;
            }
            catch { }

            // 1. Win32 原生输入光标 / 焦点控件类名（<0.05ms，兼容经典 Win32 / 记事本 / 终端 / CAD 命令行等）
            bool hasWin32Caret = false;
            var gui = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            if (fgTid != 0 && GetGUIThreadInfo(fgTid, ref gui))
            {
                if (gui.hwndCaret != IntPtr.Zero)
                {
                    hasWin32Caret = true;
                }
                else if (gui.hwndFocus != IntPtr.Zero)
                {
                    string cls = GetWindowClassName(gui.hwndFocus);
                    if (IsClassicEditableClass(cls))
                    {
                        return new FocusStatus(true, appName, $"Win32:{cls}");
                    }
                }
            }

            if (hasWin32Caret)
            {
                return new FocusStatus(true, appName, "Caret");
            }

            // 2. UI Automation 焦点元素检测（兼容 Chrome / Edge / Electron / VS Code / 微信 / WPF / UWP）
            var focused = AutomationElement.FocusedElement;
            if (focused == null)
                return new FocusStatus(false, appName, "无焦点元素");

            int focusPid = focused.Current.ProcessId;
            if (focusPid == Environment.ProcessId)
                return new FocusStatus(false, appName, "本程序窗口");

            if (string.IsNullOrEmpty(appName) && focusPid > 0)
            {
                try
                {
                    using var proc = Process.GetProcessById(focusPid);
                    appName = proc.ProcessName;
                }
                catch { }
            }

            if (!focused.Current.IsEnabled)
                return new FocusStatus(false, appName, "控件已禁用");

            var controlType = focused.Current.ControlType;

            if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valObj) && valObj is ValuePattern vp)
            {
                if (!vp.Current.IsReadOnly &&
                    (controlType == ControlType.Edit
                     || controlType == ControlType.ComboBox
                     || controlType == ControlType.Document
                     || controlType == ControlType.Custom
                     || controlType == ControlType.Pane))
                {
                    return new FocusStatus(true, appName, $"UIA:{controlType.ProgrammaticName}");
                }
                if (vp.Current.IsReadOnly)
                {
                    return new FocusStatus(false, appName, "只读控件");
                }
            }

            if (controlType == ControlType.Edit || controlType == ControlType.ComboBox)
            {
                return new FocusStatus(true, appName, $"UIA:{controlType.ProgrammaticName}");
            }

            if (controlType == ControlType.Document)
            {
                // 网页正文也会报告 Document；仅当明确支持可编辑 TextPattern（非只读）才视为输入框
                try
                {
                    if (focused.TryGetCurrentPattern(TextPattern.Pattern, out var txtObj) && txtObj is TextPattern tp)
                    {
                        var ro = tp.DocumentRange?.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
                        if (ro is bool isRo && !isRo)
                            return new FocusStatus(true, appName, "UIA:EditableDoc");
                    }
                }
                catch { }
                return new FocusStatus(false, appName, "只读文档/网页");
            }

            return new FocusStatus(false, appName, $"非输入控件:{controlType.ProgrammaticName}");
        }
        catch
        {
            return new FocusStatus(false, "", "焦点检测异常");
        }
    }

    private static bool IsClassicEditableClass(string cls)
    {
        if (string.IsNullOrEmpty(cls)) return false;
        return cls.Equals("Edit", StringComparison.OrdinalIgnoreCase)
            || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("Scintilla", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("EXCEL6", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("AfxWnd", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int len = GetClassNameW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    public static ReadResult TryReadFocusedInputViaUia()
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null)
                return new ReadResult(false, "", "");

            int pid = focused.Current.ProcessId;
            if (pid == Environment.ProcessId)
                return new ReadResult(false, "", "");

            string appName = "";
            try
            {
                using var proc = Process.GetProcessById(pid);
                appName = proc.ProcessName;
            }
            catch { }

            var controlType = focused.Current.ControlType;
            bool isTextLike = controlType == ControlType.Edit
                              || controlType == ControlType.Document
                              || controlType == ControlType.ComboBox;

            if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valObj) && valObj is ValuePattern vp)
            {
                if (!vp.Current.IsReadOnly)
                {
                    var val = vp.Current.Value ?? "";
                    if (val.Length > 16000) val = val[..16000];
                    return new ReadResult(true, val, appName);
                }
            }

            if (isTextLike && focused.TryGetCurrentPattern(TextPattern.Pattern, out var txtObj) && txtObj is TextPattern tp)
            {
                var docRange = tp.DocumentRange;
                if (docRange != null)
                {
                    var text = docRange.GetText(16000) ?? "";
                    text = text.TrimEnd('\r', '\n');
                    return new ReadResult(true, text, appName);
                }
            }

            return new ReadResult(false, "", appName);
        }
        catch
        {
            return new ReadResult(false, "", "");
        }
    }

    public static bool TrySetFocusedInputViaUia(string text)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) return false;
            if (focused.Current.ProcessId == Environment.ProcessId) return false;

            if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valObj) && valObj is ValuePattern vp)
            {
                if (!vp.Current.IsReadOnly)
                {
                    vp.SetValue(text ?? "");
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
