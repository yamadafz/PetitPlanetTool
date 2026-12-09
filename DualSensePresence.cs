using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PetitPlanetTool
{
    // DualSense (PS5) 手柄检测：XInput 认不到它，只能走 HID。
    // 已配对的蓝牙手柄即使没连，Windows 也留着 HID 接口，所以光看路径不算数，
    // 必须真读到一帧报告才算在位；后台线程每 2 秒刷新一次，UI 只读缓存不阻塞。
    public static class DualSensePresence
    {
        public enum Link { None, Usb, Bluetooth }

        private const uint PresentInterfaces = 0;
        private const uint ShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const uint GenericRead = 0x80000000;
        private const uint FileFlagOverlapped = 0x40000000;
        private const int HidpSuccess = 0x00110000;
        private const int ErrorIoPending = 997;
        private const uint ProbeTimeoutMs = 250;

        private static volatile Link _current = Link.None;

        public static Link Current => _current;
        public static bool IsConnected() => _current != Link.None;

        public static void StartMonitor()
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    _current = Probe();
                    Thread.Sleep(2000);
                }
            })
            { IsBackground = true, Name = "DualSenseProbe" };
            thread.Start();
        }

        private static Link Probe()
        {
            HidD_GetHidGuid(out Guid hidClass);
            if (CM_Get_Device_Interface_List_SizeW(out uint count, ref hidClass, IntPtr.Zero, PresentInterfaces) != 0 || count <= 1)
                return Link.None;

            var interfaces = new char[count];
            if (CM_Get_Device_Interface_ListW(ref hidClass, IntPtr.Zero, interfaces, count, PresentInterfaces) != 0)
                return Link.None;

            foreach (string path in new string(interfaces).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                // USB 路径形如 \?\HID#VID_054C&PID_0CE6&MI_03#...，
                // 蓝牙走 BTHENUM，形如 \?\HID#{00001124-...}_VID&0002054C_PID&0CE6#...，
                // 两种写法不同（&pid_ vs _pid&，蓝牙 VID 多 0002 前缀），且实测蓝牙 PID 仍是 0CE6
                bool bluetooth = path.IndexOf("vid&0002054c", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!bluetooth && path.IndexOf("vid_054c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (HasData(path)) return bluetooth ? Link.Bluetooth : Link.Usb;
            }

            return Link.None;
        }

        // 打开 HID 接口后读一帧（异步 + 超时），读得到说明手柄真的在线
        private static bool HasData(string path)
        {
            using SafeFileHandle handle = CreateFileW(path, GenericRead, ShareReadWrite, IntPtr.Zero,
                OpenExisting, FileFlagOverlapped, IntPtr.Zero);
            if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out IntPtr preparsedData))
                return false;

            int reportLength;
            try
            {
                if (HidP_GetCaps(preparsedData, out HidCaps caps) != HidpSuccess || caps.UsagePage != 1 || caps.Usage != 5)
                    return false;
                reportLength = (int)caps.InputReportByteLength;
            }
            finally
            {
                HidD_FreePreparsedData(preparsedData);
            }
            if (reportLength <= 0) return false;

            IntPtr evt = CreateEventW(IntPtr.Zero, true, false, null);
            if (evt == IntPtr.Zero) return false;

            try
            {
                var buffer = new byte[reportLength];
                var overlapped = new NativeOverlapped { EventHandle = evt };
                if (ReadFile(handle, buffer, (uint)buffer.Length, IntPtr.Zero, ref overlapped))
                    return true;
                if (Marshal.GetLastWin32Error() != ErrorIoPending)
                    return false;
                if (WaitForSingleObject(evt, ProbeTimeoutMs) == 0)
                    return true;
                CancelIo(handle);
                return false;
            }
            finally
            {
                CloseHandle(evt);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeOverlapped
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public int Offset;
            public int OffsetHigh;
            public IntPtr EventHandle;
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct HidCaps
        {
            public ushort Usage;
            public ushort UsagePage;
            public uint InputReportByteLength;
        }

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid interfaceClass, IntPtr deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_Interface_ListW(ref Guid interfaceClass, IntPtr deviceId, [Out] char[] paths, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, IntPtr securityAttributes, uint openMode, uint flags, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, uint toRead, IntPtr bytesRead, ref NativeOverlapped overlapped);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr CreateEventW(IntPtr attributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset,
            [MarshalAs(UnmanagedType.Bool)] bool initialState, string name);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CancelIo(SafeFileHandle handle);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("hid.dll", ExactSpelling = true)]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr preparsedData);

        [DllImport("hid.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [DllImport("hid.dll", ExactSpelling = true)]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out HidCaps caps);
    }
}
