using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using DesktopToolbox.Helpers;
using DesktopToolbox.Services;

namespace DesktopToolbox
{
    public partial class App : Application
    {
        private static readonly object CrashLogSync = new object();

        public App()
        {
            // 在构造函数即绑定全局异常捕获，确保启动阶段（InitializeComponent / OnStartup）异常也可记录完整堆栈
            DispatcherUnhandledException += App_DispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        }

        /// <summary>
        /// 在 App.xaml 加载并初始化 Application.Resources 之后注册全局值转换器，
        /// 避免在 App() 中写入的键被 App.xaml 的 ResourceDictionary 覆盖。
        /// </summary>
        public void EnsureGlobalResources()
        {
            if (Resources == null)
            {
                Resources = new ResourceDictionary();
            }

            if (!Resources.Contains("BoolToVis"))
            {
                Resources["BoolToVis"] = new BoolToVisibilityConverter();
            }
            if (!Resources.Contains("StrNotEmptyToVis"))
            {
                Resources["StrNotEmptyToVis"] = new StringNotEmptyToVisibilityConverter();
            }
            if (!Resources.Contains("HexToBrush"))
            {
                Resources["HexToBrush"] = new HexColorToBrushConverter();
            }
            if (!Resources.Contains("FavStarText"))
            {
                Resources["FavStarText"] = new FavoriteStarTextConverter();
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            EnsureGlobalResources();
            ApplyGlobalWindowStyle();
            base.OnStartup(e);
        }

        /// <summary>
        /// WPF 隐式样式只匹配精确类型，派生窗口（MainWindow 等）默认拿不到 Window 样式。
        /// 这里把统一的字体 / 背景 / 清晰文字渲染设置作为所有窗口的默认样式。
        /// </summary>
        private void ApplyGlobalWindowStyle()
        {
            try
            {
                Style windowStyle = TryFindResource(typeof(Window)) as Style;
                if (windowStyle != null)
                {
                    FrameworkElement.StyleProperty.OverrideMetadata(
                        typeof(Window),
                        new FrameworkPropertyMetadata(windowStyle));
                }
            }
            catch
            {
            }
        }

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            string logPath = WriteCrashDiagnosticLog("DispatcherUnhandledException", e.Exception);
            string summary = BuildUserFriendlySummary(e.Exception, logPath);
            MessageBox.Show(
                "发生未处理的界面异常，已拦截以防止工具箱崩溃：\n\n" + summary,
                "桌面工具箱异常保护",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }

        private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception ex = e.ExceptionObject as Exception;
            if (ex != null)
            {
                string logPath = WriteCrashDiagnosticLog("AppDomain.UnhandledException (IsTerminating=" + e.IsTerminating + ")", ex);
                string summary = BuildUserFriendlySummary(ex, logPath);
                MessageBox.Show(
                    "后台或启动线程发生未处理异常：\n\n" + summary,
                    "桌面工具箱异常诊断",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void TaskScheduler_UnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception != null)
            {
                WriteCrashDiagnosticLog("TaskScheduler.UnobservedTaskException", e.Exception);
            }
            e.SetObserved();
        }

        public static string BuildUserFriendlySummary(Exception ex, string logPath)
        {
            if (ex == null) return string.Empty;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(SensitiveMasker.MaskCommand(ex.Message));

            Exception deepest = ex;
            XamlParseException xamlEx = ex as XamlParseException;
            while (deepest.InnerException != null)
            {
                deepest = deepest.InnerException;
                if (xamlEx == null && deepest is XamlParseException)
                {
                    xamlEx = deepest as XamlParseException;
                }
            }

            if (deepest != ex && !string.IsNullOrWhiteSpace(deepest.Message))
            {
                sb.AppendLine();
                sb.AppendLine("根本原因：" + SensitiveMasker.MaskCommand(deepest.Message));
            }

            if (xamlEx != null)
            {
                sb.AppendLine(string.Format("XAML 位置：第 {0} 行，第 {1} 列（{2}）",
                    xamlEx.LineNumber,
                    xamlEx.LinePosition,
                    xamlEx.BaseUri != null ? xamlEx.BaseUri.ToString() : "未知页面"));
            }

            if (!string.IsNullOrWhiteSpace(logPath))
            {
                sb.AppendLine();
                sb.Append("详细诊断日志已保存至：" + logPath);
            }

            return sb.ToString();
        }

        public static string WriteCrashDiagnosticLog(string source, Exception ex)
        {
            return WriteCrashDiagnosticLog(source, ex, null);
        }

        public static string WriteCrashDiagnosticLog(string source, Exception ex, string customLogDirectory)
        {
            string logDir = string.IsNullOrWhiteSpace(customLogDirectory)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "logs")
                : customLogDirectory;

            string logFilePath = Path.Combine(logDir, "crash.log");
            string content = FormatExceptionDetails(source, ex);

            lock (CrashLogSync)
            {
                try
                {
                    if (!Directory.Exists(logDir))
                    {
                        Directory.CreateDirectory(logDir);
                    }
                    File.AppendAllText(logFilePath, content, Encoding.UTF8);
                    return logFilePath;
                }
                catch
                {
                    try
                    {
                        string fallbackPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log");
                        File.AppendAllText(fallbackPath, content, Encoding.UTF8);
                        return fallbackPath;
                    }
                    catch
                    {
                        return string.Empty;
                    }
                }
            }
        }

        public static string FormatExceptionDetails(string source, Exception ex)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("========================================================================");
            sb.AppendLine("Time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            sb.AppendLine("Source: " + (source ?? "Unknown"));
            sb.AppendLine("OS: " + Environment.OSVersion + " | 64BitProcess=" + Environment.Is64BitProcess);
            sb.AppendLine("Runtime: .NET " + Environment.Version);
            sb.AppendLine();

            AppendExceptionRecursive(sb, ex, 0);
            sb.AppendLine();
            return sb.ToString();
        }

        private static void AppendExceptionRecursive(StringBuilder sb, Exception ex, int depth)
        {
            if (ex == null) return;

            string indent = new string(' ', depth * 2);
            sb.AppendLine(string.Format("{0}[Level {1}] Type: {2}", indent, depth, ex.GetType().FullName));
            sb.AppendLine(string.Format("{0}Message: {1}", indent, SensitiveMasker.MaskCommand(ex.Message)));

            XamlParseException xamlEx = ex as XamlParseException;
            if (xamlEx != null)
            {
                sb.AppendLine(string.Format("{0}XamlParseLocation: Line={1}, Position={2}, BaseUri={3}, KeyContext={4}",
                    indent,
                    xamlEx.LineNumber,
                    xamlEx.LinePosition,
                    xamlEx.BaseUri != null ? xamlEx.BaseUri.ToString() : "<null>",
                    xamlEx.KeyContext != null ? SensitiveMasker.MaskCommand(xamlEx.KeyContext.ToString()) : "<null>"));
            }

            if (!string.IsNullOrEmpty(ex.StackTrace))
            {
                sb.AppendLine(indent + "StackTrace:");
                string sanitizedStack = SensitiveMasker.MaskCommand(ex.StackTrace);
                string[] lines = sanitizedStack.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                for (int i = 0; i < lines.Length; i++)
                {
                    sb.AppendLine(indent + "  " + lines[i]);
                }
            }

            AggregateException agg = ex as AggregateException;
            if (agg != null && agg.InnerExceptions != null && agg.InnerExceptions.Count > 1)
            {
                for (int i = 0; i < agg.InnerExceptions.Count; i++)
                {
                    sb.AppendLine(string.Format("{0}--- AggregateInner[{1}] ---", indent, i));
                    AppendExceptionRecursive(sb, agg.InnerExceptions[i], depth + 1);
                }
            }
            else
            {
                ReflectionTypeLoadException rtle = ex as ReflectionTypeLoadException;
                if (rtle != null && rtle.LoaderExceptions != null)
                {
                    for (int i = 0; i < rtle.LoaderExceptions.Length; i++)
                    {
                        if (rtle.LoaderExceptions[i] != null)
                        {
                            sb.AppendLine(string.Format("{0}--- LoaderException[{1}] ---", indent, i));
                            AppendExceptionRecursive(sb, rtle.LoaderExceptions[i], depth + 1);
                        }
                    }
                }

                if (ex.InnerException != null)
                {
                    sb.AppendLine(indent + "--- InnerException ---");
                    AppendExceptionRecursive(sb, ex.InnerException, depth + 1);
                }
            }
        }
    }
}
