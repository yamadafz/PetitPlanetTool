using System;
using System.Runtime.InteropServices;
using System.Text;

namespace PetitPlanetTool
{
    /// <summary>
    /// 手柄模式：注入 gamepad_hook.dll 到游戏进程。
    /// DLL 内部已实现双向自动切换（按手柄->手柄，按键盘->键鼠）。
    /// </summary>
    internal class GamepadService
    {
        private const uint Access = 0x0400 | 0x0010 | 0x0020 | 0x0008 | 0x0002; // + CREATE_THREAD
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint MEM_RELEASE = 0x8000;

        public string LastError { get; private set; } = string.Empty;
        public bool Injected { get; private set; }

        private const string DllPrefix = "PetitPlanetTool_gamepad_";

        private string _dllPath;

        /// <summary>当前这次释放出来的 DLL 路径</summary>
        public string DllPath => _dllPath;

        public GamepadService()
        {
            CleanupOldDlls(null);
            _dllPath = ExtractDll();
        }

        /// <summary>删除临时目录里旧的 gamepad DLL；游戏进程还加载着的会删不掉，直接跳过</summary>
        public static int CleanupOldDlls(string keepPath)
        {
            int deleted = 0;
            try
            {
                var temp = System.IO.Path.GetTempPath();
                foreach (var file in System.IO.Directory.GetFiles(temp, DllPrefix + "*.dll"))
                {
                    if (keepPath != null && string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        System.IO.File.Delete(file);
                        deleted++;
                    }
                    catch { }
                }
            }
            catch { }
            return deleted;
        }

        /// <summary>从嵌入资源释放 gamepad_hook.dll 到临时目录（每次随机文件名，避免旧 DLL 残留导致 LoadLibrary 不重新加载）</summary>
        private static string ExtractDll()
        {
            var name = DllPrefix + Guid.NewGuid().ToString("N").Substring(0, 8) + ".dll";
            var tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name);
            try
            {
                var assembly = typeof(GamepadService).Assembly;
                using var stream = assembly.GetManifestResourceStream("PetitPlanetTool.gamepad_hook.dll");
                if (stream == null) return tempPath;
                using var fs = new System.IO.FileStream(tempPath, System.IO.FileMode.Create, System.IO.FileAccess.Write);
                stream.CopyTo(fs);
            }
            catch { }
            return tempPath;
        }

        public bool Inject(int pid)
        {
            LastError = string.Empty;
            if (!System.IO.File.Exists(_dllPath))
            {
                LastError = $"找不到手柄 DLL：{_dllPath}";
                return false;
            }

            var handle = Native.OpenProcess(Access, false, (uint)pid);
            if (handle == IntPtr.Zero)
            {
                LastError = $"无法打开游戏进程 (pid {pid})，错误码 {Marshal.GetLastWin32Error()}。请以管理员身份运行。";
                return false;
            }

            try
            {
                var dllName = System.IO.Path.GetFileName(_dllPath);

                var kernel32 = Native.GetModuleHandle("kernel32.dll");
                var loadLibrary = Native.GetProcAddress(kernel32, "LoadLibraryW");
                if (loadLibrary == IntPtr.Zero)
                {
                    LastError = "找不到 LoadLibraryW";
                    return false;
                }

                var remoteMem = Native.VirtualAllocEx(handle, IntPtr.Zero, 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (remoteMem == IntPtr.Zero)
                {
                    LastError = $"VirtualAllocEx 失败，错误码 {Marshal.GetLastWin32Error()}";
                    return false;
                }

                var bytes = Encoding.Unicode.GetBytes(_dllPath);
                if (!Native.WriteProcessMemory(handle, remoteMem, bytes, bytes.Length, out _))
                {
                    LastError = "WriteProcessMemory 失败";
                    Native.VirtualFreeEx(handle, remoteMem, 0, MEM_RELEASE);
                    return false;
                }

                var thread = Native.CreateRemoteThread(handle, IntPtr.Zero, 0, loadLibrary, remoteMem, 0, out _);
                if (thread == IntPtr.Zero)
                {
                    LastError = $"CreateRemoteThread 失败，错误码 {Marshal.GetLastWin32Error()}";
                    Native.VirtualFreeEx(handle, remoteMem, 0, MEM_RELEASE);
                    return false;
                }

                Native.WaitForSingleObject(thread, 10000);
                Native.CloseHandle(thread);
                Native.VirtualFreeEx(handle, remoteMem, 0, MEM_RELEASE);

                // 验证 DLL 是否真正加载进游戏进程（CreateRemoteThread 成功 ≠ LoadLibrary 成功）
                if (!IsModuleLoaded(pid, dllName))
                {
                    LastError = "注入未生效：DLL 未加载进游戏进程，多半被杀毒软件拦截。请把本程序加入杀软白名单后重试。";
                    return false;
                }

                Injected = true;
                return true;
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }

        /// <summary>枚举目标进程模块，确认指定 DLL 已加载</summary>
        private static bool IsModuleLoaded(int pid, string moduleName)
        {
            var h = Native.OpenProcess(Access, false, (uint)pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                var modules = new IntPtr[2048];
                uint needed = 0;
                if (!Native.EnumProcessModules(h, modules, (uint)(modules.Length * IntPtr.Size), out needed))
                    return false;
                int count = (int)(needed / (uint)IntPtr.Size);
                var sb = new StringBuilder(260);
                for (int i = 0; i < count && i < modules.Length; i++)
                {
                    sb.Clear();
                    if (Native.GetModuleBaseName(h, modules[i], sb, (uint)sb.Capacity) > 0 &&
                        sb.ToString().Equals(moduleName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            finally
            {
                Native.CloseHandle(h);
            }
            return false;
        }
    }
}
