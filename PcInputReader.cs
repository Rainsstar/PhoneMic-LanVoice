using System.Diagnostics;
using System.Windows.Automation;

namespace LanVoiceInput;

public static class PcInputReader
{
    public sealed record ReadResult(bool Supported, string Text, string AppName);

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
