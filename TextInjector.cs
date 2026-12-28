using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace LanVoiceInput;

public sealed class TextInjector : IDisposable
{
    private readonly Control _staInvoker;
    private readonly Func<AppConfig> _getConfig;
    private readonly Channel<Func<Task>> _queue = Channel.CreateUnbounded<Func<Task>>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _workerTask;
    private long _suppressClipboardUntilTicks;
    private long _suppressInputReaderUntilTicks;
    private ClipboardSnapshot? _pendingRestoreSnapshot;
    private CancellationTokenSource? _pendingRestoreCts;
    private string? _ephemeralPhoneClipText;
    private CancellationTokenSource? _ephemeralPhoneClipCts;
    private IntPtr _kbHookHandle = IntPtr.Zero;
    private LowLevelKeyboardProc? _kbHookProc;

    public bool IsSuppressingClipboardMonitor => DateTime.UtcNow.Ticks < Interlocked.Read(ref _suppressClipboardUntilTicks);
    public bool IsSuppressingInputReader => DateTime.UtcNow.Ticks < Interlocked.Read(ref _suppressInputReaderUntilTicks);

    public static string ScreenshotsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "LanVoiceScreenshots");

    public TextInjector(Control staInvoker, Func<AppConfig> getConfig)
    {
        _staInvoker = staInvoker;
        _getConfig = getConfig;
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    private void SuppressClipboardMonitor(int milliseconds = 2200)
    {
        Interlocked.Exchange(ref _suppressClipboardUntilTicks, DateTime.UtcNow.AddMilliseconds(milliseconds).Ticks);
    }

    private void SuppressInputReader(int milliseconds = 1500)
    {
        Interlocked.Exchange(ref _suppressInputReaderUntilTicks, DateTime.UtcNow.AddMilliseconds(milliseconds).Ticks);
    }

    public Task SetClipboardTextFromPhoneAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return Task.CompletedTask;
        return InvokeOnStaAsync(() =>
        {
            CancelEphemeralPhoneClipboardOnSta();
            _ephemeralPhoneClipText = text;
            SuppressClipboardMonitor(2500);
            // 使用真实窗口句柄 + 显式 CanIncludeInClipboardHistory=1 写入，确保 Win+V 面板立刻可见，粘贴一次后再双双删除
            SetVisibleClipboardTextWithRetry(text, _staInvoker.Handle);
            InstallPasteBurnHookOnSta();
            StartEphemeralPhoneClipboardTimer(text, 60_000);
        });
    }

    public void CancelEphemeralPhoneClipboard()
    {
        _ = InvokeOnStaAsync(CancelEphemeralPhoneClipboardOnSta);
    }

    public Task<string?> TryReadCurrentClipboardTextAsync()
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = InvokeOnStaAsync(() =>
        {
            try
            {
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                {
                    var text = Clipboard.GetText(TextDataFormat.UnicodeText);
                    if (!string.IsNullOrWhiteSpace(text) && !string.Equals(text, _ephemeralPhoneClipText, StringComparison.Ordinal))
                    {
                        if (text.Length > 65536) text = text[..65536];
                        tcs.TrySetResult(text);
                        return;
                    }
                }
            }
            catch { }
            tcs.TrySetResult(null);
        });
        return tcs.Task;
    }

    private void CancelEphemeralPhoneClipboardOnSta()
    {
        _ephemeralPhoneClipCts?.Cancel();
        _ephemeralPhoneClipCts?.Dispose();
        _ephemeralPhoneClipCts = null;
        _ephemeralPhoneClipText = null;
        UninstallPasteBurnHookOnSta();
    }

    private void InstallPasteBurnHookOnSta()
    {
        if (_kbHookHandle != IntPtr.Zero) return;
        _kbHookProc ??= OnLowLevelKeyboardEvent;
        _kbHookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _kbHookProc, IntPtr.Zero, 0);
    }

    private void UninstallPasteBurnHookOnSta()
    {
        if (_kbHookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_kbHookHandle);
            _kbHookHandle = IntPtr.Zero;
        }
    }

    private IntPtr OnLowLevelKeyboardEvent(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            int vkCode = Marshal.ReadInt32(lParam);
            if (vkCode == VK_V && (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 && (GetAsyncKeyState(VK_MENU) & 0x8000) == 0)
            {
                var expected = _ephemeralPhoneClipText;
                if (!string.IsNullOrEmpty(expected))
                {
                    UninstallPasteBurnHookOnSta();
                    StartEphemeralPhoneClipboardTimer(expected, 120);
                }
            }
        }
        return CallNextHookEx(_kbHookHandle, nCode, wParam, lParam);
    }

    private void StartEphemeralPhoneClipboardTimer(string expectedText, int delayMs)
    {
        _ephemeralPhoneClipCts?.Cancel();
        _ephemeralPhoneClipCts?.Dispose();
        var cts = new CancellationTokenSource();
        _ephemeralPhoneClipCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, cts.Token);
                bool shouldDeleteHistory = false;
                await InvokeOnStaAsync(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    if (!string.Equals(_ephemeralPhoneClipText, expectedText, StringComparison.Ordinal)) return;
                    UninstallPasteBurnHookOnSta();
                    _ephemeralPhoneClipText = null;
                    shouldDeleteHistory = true;
                    try
                    {
                        if (Clipboard.ContainsText(TextDataFormat.UnicodeText) &&
                            string.Equals(Clipboard.GetText(TextDataFormat.UnicodeText), expectedText, StringComparison.Ordinal))
                        {
                            SuppressClipboardMonitor(1500);
                            Clipboard.Clear();
                        }
                    }
                    catch { }
                });
                if (shouldDeleteHistory)
                {
                    await DeleteMatchingWinVHistoryItemAsync(expectedText);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private static async Task DeleteMatchingWinVHistoryItemAsync(string expectedText)
    {
        try
        {
            const string script = """
                $target = $env:LANVOICE_BURN_TEXT
                if ([string]::IsNullOrEmpty($target)) { exit 0 }
                Add-Type -AssemblyName System.Runtime.WindowsRuntime
                $null = [Windows.ApplicationModel.DataTransfer.Clipboard, Windows.ApplicationModel.DataTransfer, ContentType = WindowsRuntime]
                $asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
                    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
                })[0]
                function Await-WinRT($op, $type) {
                    $m = $asTaskGeneric.MakeGenericMethod($type)
                    $t = $m.Invoke($null, @($op))
                    $t.Wait(2000) | Out-Null
                    return $t.Result
                }
                $res = Await-WinRT ([Windows.ApplicationModel.DataTransfer.Clipboard]::GetHistoryItemsAsync()) ([Windows.ApplicationModel.DataTransfer.ClipboardHistoryItemsResult])
                if ($null -eq $res -or $res.Items.Count -eq 0) { exit 0 }
                foreach ($item in $res.Items) {
                    try {
                        if ($item.Content.Contains([Windows.ApplicationModel.DataTransfer.StandardDataFormats]::Text)) {
                            $txt = Await-WinRT ($item.Content.GetTextAsync()) ([string])
                            if ($txt -ceq $target) {
                                [Windows.ApplicationModel.DataTransfer.Clipboard]::DeleteItemFromHistory($item) | Out-Null
                                break
                            }
                        }
                    } catch {}
                }
                """;

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))}",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.Environment["LANVOICE_BURN_TEXT"] = expectedText;
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc != null)
            {
                using var timeoutCts = new CancellationTokenSource(3000);
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
        }
        catch { }
    }

    public Task<string> SetClipboardImageFromPhoneAsync(byte[] imageBytes)
    {
        Directory.CreateDirectory(ScreenshotsDirectory);
        var fileName = $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
        var savedPath = Path.Combine(ScreenshotsDirectory, fileName);

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = InvokeOnStaAsync(() =>
        {
            try
            {
                using var ms = new MemoryStream(imageBytes);
                using var srcImg = Image.FromStream(ms);
                using var bmp = new Bitmap(srcImg);
                bmp.Save(savedPath, System.Drawing.Imaging.ImageFormat.Png);

                SuppressClipboardMonitor();
                for (int i = 0; i < 6; i++)
                {
                    try
                    {
                        Clipboard.SetImage(bmp);
                        break;
                    }
                    catch (ExternalException)
                    {
                        Thread.Sleep(25);
                    }
                }
                tcs.TrySetResult(savedPath);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    public void EnqueueText(string text, bool? overrideAutoEnter = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        _queue.Writer.TryWrite(async () =>
        {
            SuppressInputReader(1200);
            var cfg = _getConfig();
            if (cfg.Mode == InjectionMode.ClipboardRestore)
            {
                await PasteWithClipboardRestoreAsync(text);
            }
            else
            {
                ReleaseStuckModifiers();
                SendUnicodeText(text);
            }

            var sendEnter = overrideAutoEnter ?? cfg.AutoEnter;
            if (sendEnter)
            {
                await Task.Delay(15);
                SendVirtualKey(VK_RETURN);
            }
        });
    }

    public void EnqueueReplaceText(string text, bool? overrideAutoEnter = null)
    {
        _queue.Writer.TryWrite(async () =>
        {
            SuppressInputReader(1600);
            bool setViaUia = PcInputReader.TrySetFocusedInputViaUia(text ?? "");
            if (!setViaUia)
            {
                SendChord(VK_CONTROL, VK_A);
                await Task.Delay(25);
                if (string.IsNullOrEmpty(text))
                {
                    SendVirtualKey(VK_BACK);
                }
                else
                {
                    var cfg = _getConfig();
                    if (cfg.Mode == InjectionMode.ClipboardRestore)
                    {
                        await PasteWithClipboardRestoreAsync(text);
                    }
                    else
                    {
                        SendUnicodeText(text);
                    }
                }
            }

            if (overrideAutoEnter == true)
            {
                await Task.Delay(20);
                SendVirtualKey(VK_RETURN);
            }
        });
    }

    public Task<string> PullFocusedInputTextViaClipboardAsync()
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Writer.TryWrite(async () =>
        {
            try
            {
                SuppressClipboardMonitor(2500);
                SuppressInputReader(1500);
                ClipboardSnapshot? snapshot = null;
                await InvokeOnStaAsync(() =>
                {
                    snapshot = CaptureClipboard();
                    try { Clipboard.Clear(); } catch { }
                });

                SendChord(VK_CONTROL, VK_A);
                await Task.Delay(35);
                SendChord(VK_CONTROL, VK_C);
                await Task.Delay(80);
                SendVirtualKey(VK_RIGHT);

                string pulled = "";
                await InvokeOnStaAsync(() =>
                {
                    try
                    {
                        if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                            pulled = Clipboard.GetText(TextDataFormat.UnicodeText) ?? "";
                    }
                    catch { }

                    if (snapshot != null)
                    {
                        SuppressClipboardMonitor(2000);
                        RestoreClipboard(snapshot);
                    }
                });

                tcs.TrySetResult(pulled);
            }
            catch
            {
                tcs.TrySetResult("");
            }
        });
        return tcs.Task;
    }

    public void EnqueueDiff(int backspaces, string appendText)
    {
        if (backspaces <= 0 && string.IsNullOrEmpty(appendText)) return;
        _queue.Writer.TryWrite(async () =>
        {
            SuppressInputReader(1200);
            if (backspaces > 0)
            {
                SendBackspaces(backspaces);
                await Task.Delay(10);
            }

            if (!string.IsNullOrEmpty(appendText))
            {
                var cfg = _getConfig();
                if (cfg.Mode == InjectionMode.ClipboardRestore && appendText.Length > 2)
                {
                    await PasteWithClipboardRestoreAsync(appendText);
                }
                else
                {
                    SendUnicodeText(appendText);
                }
            }
        });
    }

    public void EnqueueKeyAction(string action, int count = 1)
    {
        _queue.Writer.TryWrite(() =>
        {
            count = Math.Clamp(count, 1, 50);
            switch (action)
            {
                case "enter":
                    SendVirtualKey(VK_RETURN);
                    break;
                case "newline":
                    SendChord(VK_SHIFT, VK_RETURN);
                    break;
                case "backspace":
                    SendBackspaces(count);
                    break;
                case "space":
                    SendVirtualKey(VK_SPACE);
                    break;
                case "undo":
                    SendChord(VK_CONTROL, VK_Z);
                    break;
                case "clear_input":
                    SendChord(VK_CONTROL, VK_A);
                    Thread.Sleep(25);
                    SendVirtualKey(VK_BACK);
                    break;
            }
            return Task.CompletedTask;
        });
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var work in _queue.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    await work();
                }
                catch
                {
                    // Keep worker alive on transient clipboard or input errors
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task PasteWithClipboardRestoreAsync(string text)
    {
        // 取消上一次尚未执行的异步剪贴板还原，确保连续上屏零阻塞
        _pendingRestoreCts?.Cancel();
        _pendingRestoreCts?.Dispose();
        _pendingRestoreCts = null;

        bool clipboardHasImage = false;
        SuppressClipboardMonitor(2500);

        await InvokeOnStaAsync(() =>
        {
            try { clipboardHasImage = Clipboard.ContainsImage(); } catch { }
            if (!clipboardHasImage)
            {
                // 仅在没有待还原快照时抓取用户原始剪贴板，避免连续上屏反复读写剪贴板
                _pendingRestoreSnapshot ??= CaptureClipboard();
                SetClipboardTextWithRetry(text);
            }
        });

        // 若剪贴板正存着大图/截图，直接走 Unicode 直输：零大图内存拷贝且完整保留截图
        if (clipboardHasImage)
        {
            ReleaseStuckModifiers();
            SendUnicodeText(text);
            return;
        }

        // 整句原子 Ctrl+V 粘贴（不依赖鼠标位置，直达闪烁光标焦点，避免逐字 SendInput 在中文输入法/浏览器下卡顿）
        ReleaseStuckModifiers();
        SendChord(VK_CONTROL, VK_V);

        // 异步延迟还原用户原剪贴板，不阻塞本次上屏和下一句入队
        var snapshotToRestore = _pendingRestoreSnapshot;
        if (snapshotToRestore != null)
        {
            var restoreCts = new CancellationTokenSource();
            _pendingRestoreCts = restoreCts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(140, restoreCts.Token);
                    SuppressClipboardMonitor(2500);
                    await InvokeOnStaAsync(() =>
                    {
                        if (!restoreCts.IsCancellationRequested && _pendingRestoreSnapshot == snapshotToRestore)
                        {
                            RestoreClipboard(snapshotToRestore);
                            _pendingRestoreSnapshot = null;
                        }
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
            });
        }
    }

    private static void ReleaseStuckModifiers()
    {
        var releases = new List<INPUT>(2);
        if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0)
            releases.Add(MakeVkInput(VK_SHIFT, true));
        if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0)
            releases.Add(MakeVkInput(VK_MENU, true));
        if (releases.Count > 0)
            SendInput((uint)releases.Count, releases.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private Task InvokeOnStaAsync(Action action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_staInvoker.IsDisposed || !_staInvoker.IsHandleCreated)
        {
            tcs.TrySetResult();
            return tcs.Task;
        }

        _staInvoker.BeginInvoke(() =>
        {
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private sealed class ClipboardSnapshot
    {
        public Dictionary<string, object> Formats { get; } = new();
    }

    private static ClipboardSnapshot? CaptureClipboard()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data == null) return null;

            var snapshot = new ClipboardSnapshot();
            // 仅快照轻量格式，避免每次上屏反复拷贝大图/富文本造成延迟与内存抖动
            string[] safeFormats =
            [
                DataFormats.UnicodeText,
                DataFormats.FileDrop
            ];

            foreach (var fmt in safeFormats)
            {
                try
                {
                    if (data.GetDataPresent(fmt, false))
                    {
                        var val = data.GetData(fmt, false);
                        if (val != null)
                        {
                            snapshot.Formats[fmt] = val;
                        }
                    }
                }
                catch
                {
                    // Skip unreadable format
                }
            }

            return snapshot.Formats.Count > 0 ? snapshot : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SetClipboardTextWithRetry(string text)
    {
        // 语音上屏内部粘贴仍走无痕标记，避免刷屏污染 Win+V 历史
        SetEphemeralClipboardTextWithRetry(text);
    }

    private static void SetVisibleClipboardTextWithRetry(string text, IntPtr ownerHwnd)
    {
        for (int i = 0; i < 6; i++)
        {
            if (TrySetWin32UnicodeText(text, includeInHistory: true, ownerHwnd))
                return;
            Thread.Sleep(20);
        }
        for (int i = 0; i < 3; i++)
        {
            try
            {
                Clipboard.SetText(text, TextDataFormat.UnicodeText);
                return;
            }
            catch (ExternalException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static void SetEphemeralClipboardTextWithRetry(string text)
    {
        // 直接调用原生 Win32 Clipboard API 写入 CF_UNICODETEXT + 4字节 DWORD=0 的官方无痕标记
        for (int i = 0; i < 6; i++)
        {
            if (TrySetWin32UnicodeText(text, includeInHistory: false, IntPtr.Zero))
                return;
            Thread.Sleep(20);
        }

        for (int i = 0; i < 3; i++)
        {
            try
            {
                Clipboard.SetText(text, TextDataFormat.UnicodeText);
                return;
            }
            catch (ExternalException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static bool TrySetWin32UnicodeText(string text, bool includeInHistory, IntPtr ownerHwnd)
    {
        if (!OpenClipboard(ownerHwnd)) return false;
        try
        {
            if (!EmptyClipboard()) return false;

            int byteCount = (text.Length + 1) * 2;
            IntPtr hText = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)byteCount);
            if (hText == IntPtr.Zero) return false;

            IntPtr ptr = GlobalLock(hText);
            if (ptr == IntPtr.Zero)
            {
                GlobalFree(hText);
                return false;
            }
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                Marshal.WriteInt16(ptr, text.Length * 2, 0);
            }
            finally
            {
                GlobalUnlock(hText);
            }

            if (SetClipboardData(CF_UNICODETEXT, hText) == IntPtr.Zero)
            {
                GlobalFree(hText);
                return false;
            }

            if (includeInHistory)
            {
                // 显式允许进入 Windows 10/11 Win+V 历史（同时不上传云剪贴板），确保用户按 Win+V 立即可见
                SetClipboardDwordFormat("CanIncludeInClipboardHistory", 1);
                SetClipboardDwordFormat("CanUploadClipboardContentToCloud", 0);
            }
            else
            {
                // 语音上屏内部粘贴走无痕标记：不进 Win+V 历史、不上传云剪贴板
                SetClipboardDwordFormat("CanIncludeInClipboardHistory", 0);
                SetClipboardDwordFormat("CanUploadClipboardContentToCloud", 0);
                SetClipboardDwordFormat("ExcludeClipboardContentFromMonitorProcessing", 0);
            }
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void SetClipboardDwordFormat(string formatName, int value)
    {
        uint fmt = RegisterClipboardFormat(formatName);
        if (fmt == 0) return;
        IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)4);
        if (hMem == IntPtr.Zero) return;
        IntPtr ptr = GlobalLock(hMem);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(hMem);
            return;
        }
        try
        {
            Marshal.WriteInt32(ptr, value);
        }
        finally
        {
            GlobalUnlock(hMem);
        }
        if (SetClipboardData(fmt, hMem) == IntPtr.Zero)
        {
            GlobalFree(hMem);
        }
    }

    private static void RestoreClipboard(ClipboardSnapshot snapshot)
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                var dataObj = new DataObject();
                foreach (var kv in snapshot.Formats)
                {
                    dataObj.SetData(kv.Key, false, kv.Value);
                }
                Clipboard.SetDataObject(dataObj, true);
                return;
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
        }
    }

    private static void SendUnicodeText(string text)
    {
        var inputs = new List<INPUT>(text.Length * 2);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                inputs.Add(MakeVkInput(VK_RETURN, false));
                inputs.Add(MakeVkInput(VK_RETURN, true));
                continue;
            }

            inputs.Add(MakeUnicodeInput(ch, false));
            inputs.Add(MakeUnicodeInput(ch, true));
        }

        if (inputs.Count > 0)
        {
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        }
    }

    private static void SendBackspaces(int count)
    {
        var inputs = new INPUT[count * 2];
        for (int i = 0; i < count; i++)
        {
            inputs[i * 2] = MakeVkInput(VK_BACK, false);
            inputs[i * 2 + 1] = MakeVkInput(VK_BACK, true);
        }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendVirtualKey(ushort vk)
    {
        var inputs = new[]
        {
            MakeVkInput(vk, false),
            MakeVkInput(vk, true)
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendChord(ushort modifierVk, ushort keyVk)
    {
        var inputs = new[]
        {
            MakeVkInput(modifierVk, false),
            MakeVkInput(keyVk, false),
            MakeVkInput(keyVk, true),
            MakeVkInput(modifierVk, true)
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT MakeVkInput(ushort vk, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = keyUp ? KEYEVENTF_KEYUP : 0,
                time = 0,
                dwExtraInfo = IntPtr.Zero
            }
        }
    };

    private static INPUT MakeUnicodeInput(char ch, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = KEYEVENTF_UNICODE | (keyUp ? KEYEVENTF_KEYUP : 0),
                time = 0,
                dwExtraInfo = IntPtr.Zero
            }
        }
    };

    public void Dispose()
    {
        CancelEphemeralPhoneClipboard();
        _pendingRestoreCts?.Cancel();
        _pendingRestoreCts?.Dispose();
        _pendingRestoreCts = null;
        _queue.Writer.TryComplete();
        _cts.Cancel();
        try { _workerTask.Wait(500); } catch { }
        _cts.Dispose();
    }

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private const ushort VK_BACK = 0x08;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_SPACE = 0x20;
    private const ushort VK_RIGHT = 0x27;
    private const ushort VK_A = 0x41;
    private const ushort VK_C = 0x43;
    private const ushort VK_V = 0x56;
    private const ushort VK_Z = 0x5A;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamR;
    }
}
