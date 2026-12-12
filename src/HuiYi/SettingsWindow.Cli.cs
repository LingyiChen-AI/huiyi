using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using HuiYi.Cli;
using HuiYi.Localization;

namespace HuiYi.App;

/// The 命令行工具 row of the 通用 page: puts the folder with huiyi.exe on the user's PATH, or takes it off again.
public partial class SettingsWindow
{
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout,
        out IntPtr result);

    /// The folder beside the running app: Velopack's `current` folder, which stays put across updates, whatever place the
    /// person chose to install into.
    private static string CliFolder => Path.Combine(AppContext.BaseDirectory, "cli");

    private static bool CliShipped => File.Exists(Path.Combine(CliFolder, "huiyi.exe"));

    private static bool CliOnPath =>
        CliInstall.PathHas(Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User), CliFolder);

    private void RenderCli()
    {
        if (!CliShipped)
        {
            UiText.Set(CliState, "Text", () => L.T("未添加到 PATH"));
            UiText.Set(CliHelp, "Text", () => L.T("当前不是安装版（开发版），没有命令行工具。"));
            CliBtn.IsEnabled = false;
            UiText.Set(CliBtn, "Content", () => L.T("添加到 PATH"));
            return;
        }
        var on = CliOnPath;
        UiText.Set(CliState, "Text", () => on ? L.T("已添加到 PATH") : L.T("未添加到 PATH"));
        UiText.Set(CliBtn, "Content", () => on ? L.T("从 PATH 移除") : L.T("添加到 PATH"));
        UiText.Set(CliHelp, "Text",
            () => L.T("在终端或脚本里用 huiyi 命令管理会议，输入 huiyi help 查看用法。重新打开终端后生效。"));
        CliBtn.IsEnabled = true;
    }

    private void Cli_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User);
            var next = CliOnPath ? CliInstall.PathRemove(path, CliFolder) : CliInstall.PathAdd(path, CliFolder);
            Environment.SetEnvironmentVariable("Path", next, EnvironmentVariableTarget.User);
            // Tells running programs (Explorer, which starts new terminals) to read the environment again.
            SendMessageTimeout(new IntPtr(0xFFFF), WmSettingChange, IntPtr.Zero, "Environment", SmtoAbortIfHung, 2000, out _);
        }
        catch (Exception ex)
        {
            Dialog.Confirm(this, L.T("命令行工具"), L.F("命令行工具操作失败：{0}", ex.Message));
        }
        RenderCli();
    }
}
