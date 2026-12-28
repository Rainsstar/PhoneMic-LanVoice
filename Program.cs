namespace LanVoiceInput;

internal static class Program
{
    private const string MutexName = "Global\\LanVoiceInput_SingleInstance_Mutex";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, MutexName, out bool isNew);
        if (!isNew)
        {
            MessageBox.Show(
                "局域网语音输入联动已在运行，请查看右下角系统托盘图标。",
                "局域网语音输入联动",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}
