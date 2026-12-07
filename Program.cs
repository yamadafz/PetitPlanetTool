using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Forms;

namespace PetitPlanetTool
{
    internal static class Program
    {
        private const string MutexName = "PetitPlanetTool_Mutex_9F2C";

        [STAThread]
        static void Main()
        {
            // 管理员权限检查：不是管理员就提权重启
            if (!IsAdministrator())
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(psi);
                }
                catch { }
                return;
            }

            using var mutex = new Mutex(true, MutexName, out var isFirst);
            if (!isFirst)
            {
                MessageBox.Show("程序已在运行中。", "星布谷地工具箱", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

            // 全局异常兜底：任何启动期异常/窗体线程异常都弹框显示堆栈，不再静默闪退
            Application.ThreadException += (object? s, System.Threading.ThreadExceptionEventArgs e) =>
                MessageBox.Show(e.Exception.ToString(), "星布谷地工具箱 - 运行时错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "星布谷地工具箱 - 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
