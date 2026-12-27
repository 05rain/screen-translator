using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace ScreenTranslator
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            using (var mutex = new Mutex(true, @"Local\ScreenTranslator.SingleInstance", out var isFirst))
            {
                if (!isFirst)
                {
                    MessageBox.Show("屏幕翻译已经在运行了，请在任务栏右下角的托盘区域找到它。", "屏幕翻译", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Write("未处理的异常", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("未处理的异常", e.ExceptionObject as Exception);

                var background = args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
                Application.Run(new TrayApp(background));
            }
        }
    }
}
