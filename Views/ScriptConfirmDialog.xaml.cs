using System.Windows;
using DesktopToolbox.Helpers;
using DesktopToolbox.Services;

namespace DesktopToolbox.Views
{
    public partial class ScriptConfirmDialog : Window
    {
        public bool DontAskAgain { get; private set; }

        public ScriptConfirmDialog(string toolName, LaunchCommandPlan plan, bool isDarkTheme)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);

            TitleText.Text = string.Format("即将启动「{0}」", toolName);
            ModeText.Text = "启动方式：" + (plan.LaunchModeSummary ?? string.Empty);
            NoticeText.Text = string.IsNullOrWhiteSpace(plan.SecurityNotice)
                ? "该工具将以当前用户权限作为独立进程执行本地脚本或命令，请确认脚本来源可靠。"
                : plan.SecurityNotice;
            CommandPreviewBox.Text = plan.MaskedCommand ?? string.Empty;
            WorkDirText.Text = string.IsNullOrWhiteSpace(plan.WorkingDirectory) ? "（系统默认）" : plan.WorkingDirectory;
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            DontAskAgain = DontAskAgainCheckBox.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
