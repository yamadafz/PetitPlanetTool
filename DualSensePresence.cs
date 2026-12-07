using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PetitPlanetTool
{
    // DualSense (PS5) USB 手柄存在性检测，走 Windows HID 接口。
    // 原 GamepadConnected 只查 XInput，PS 手柄不走 XInput 导致检测不到。
    public static class DualSensePresence
    {
        private const uint PresentInterfaces = 0;
        private const uint ShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const int HidpSuccess = 0x00110000;

        public static bool IsConnected()
        {
            HidD_GetHidGuid(out Guid hidClass);
            if (CM_Get_Device_Interface_List_SizeW(out uint count, ref hidClass, IntPtr.Zero, PresentInterfaces) != 0 || count <= 1)
                return false;

            var interfaces = new char[count];
            if (CM_Get_Device_Interface_ListW(ref hidClass, IntPtr.Zero, interfaces, count, PresentInterfaces) != 0)
                return false;

            foreach (string path in new string(interfaces).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                // DualSense：USB PID 0CE6，蓝牙 PID 0DF2，都识别
                if ((path.IndexOf("vid_054c&pid_0ce6", StringComparison.OrdinalIgnoreCase) >= 0
                     || path.IndexOf("vid_054c&pid_0df2", StringComparison.OrdinalIgnoreCase) >= 0)
                    && IsGamepad(path))
                    return true;
            }

            return false;
        }

        private static bool IsGamepad(string path)
        {
            using SafeFileHandle handle = CreateFileW(path, 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out IntPtr preparsedData))
                return false;

            try
            {
                return HidP_GetCaps(preparsedData, out HidCaps caps) == HidpSuccess
                    && caps.UsagePage == 1 && caps.Usage == 5;
            }
            finally
            {
                HidD_FreePreparsedData(preparsedData);
            }
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct HidCaps
        {
            public ushort Usage;
            public ushort UsagePage;
        }

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid interfaceClass, IntPtr deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_Interface_ListW(ref Guid interfaceClass, IntPtr deviceId, [Out] char[] paths, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, IntPtr securityAttributes, uint openMode, uint flags, IntPtr templateFile);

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
