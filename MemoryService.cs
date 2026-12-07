using System;
using System.Runtime.InteropServices;

namespace PetitPlanetTool
{
    /// <summary>
    /// FPS 解锁核心：AOB 特征码扫描 UnityPlayer.dll 里的 targetFrameRate 全局变量并写入。
    /// 特征码（1.0.0 实测）：8B 05 ?? ?? ?? ?? 0F 5B C9 F3 0F 59 0D ?? ?? ?? ??
    /// </summary>
    internal class MemoryService : IDisposable
    {
        private static readonly byte?[] LimiterSignature =
        {
            0x8B, 0x05, null, null, null, null,
            0x0F, 0x5B, 0xC9,
            0xF3, 0x0F, 0x59, 0x0D, null, null, null, null
        };

        private const uint Access = 0x0400 | 0x0010 | 0x0020 | 0x0008; // QUERY_INFO | VM_READ | VM_WRITE | VM_OPERATION
        private const uint MEM_COMMIT = 0x1000;
        private const uint PAGE_GUARD = 0x100;
        private const uint PAGE_NOACCESS = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MEMORY_BASIC_INFORMATION info, IntPtr length);

        private IntPtr _handle = IntPtr.Zero;
        private IntPtr _address = IntPtr.Zero;
        private int _lastWritten = -999;

        public bool Attached => _handle != IntPtr.Zero && _address != IntPtr.Zero;
        public string LastError { get; private set; } = string.Empty;

        public bool Start(int pid)
        {
            Detach();
            LastError = string.Empty;

            _handle = Native.OpenProcess(Access, false, (uint)pid);
            if (_handle == IntPtr.Zero)
            {
                LastError = $"无法打开游戏进程 (pid {pid})，错误码 {Marshal.GetLastWin32Error()}。请以管理员身份运行。";
                return false;
            }

            var moduleBase = GetModuleBase(_handle, "UnityPlayer.dll");
            if (moduleBase == IntPtr.Zero)
            {
                LastError = "在游戏进程里找不到 UnityPlayer.dll，请先进入游戏主界面。";
                Detach();
                return false;
            }

            var moduleSize = GetModuleImageSize(moduleBase);
            if (moduleSize <= 0)
            {
                LastError = "读取不到 UnityPlayer.dll 的映像大小。";
                Detach();
                return false;
            }

            _address = LocateBySignature(moduleBase, moduleSize);
            if (_address == IntPtr.Zero)
            {
                LastError = "特征码没命中，可能这版游戏改了限帧代码。";
                Detach();
                return false;
            }

            return true;
        }

        /// <summary>每次调用保证值等于目标（游戏会在某些时机自己写回 60）</summary>
        public void Update(int targetFps)
        {
            if (!Attached) return;
            targetFps = Math.Clamp(targetFps, 1, 1000);
            if (targetFps == _lastWritten && ReadInt(_address) == targetFps) return;
            WriteInt(_address, targetFps);
            _lastWritten = targetFps;
        }

        public int ReadCurrent()
        {
            return ReadInt(_address) ?? -1;
        }

        public void Detach()
        {
            if (_handle != IntPtr.Zero) { Native.CloseHandle(_handle); _handle = IntPtr.Zero; }
            _address = IntPtr.Zero;
            _lastWritten = -999;
            LastError = string.Empty;
        }

        public void Dispose() => Detach();

        // ---------- AOB 扫描 ----------

        private int GetModuleImageSize(IntPtr moduleBase)
        {
            var header = new byte[0x400];
            if (!Native.ReadProcessMemory(_handle, moduleBase, header, header.Length, out var read) || read < 0x200) return 0;
            if (header[0] != (byte)'M' || header[1] != (byte)'Z') return 0;
            var peOffset = BitConverter.ToInt32(header, 0x3C);
            if (peOffset <= 0 || peOffset + 0x18 + 0x40 > header.Length) return 0;
            if (header[peOffset] != (byte)'P' || header[peOffset + 1] != (byte)'E') return 0;
            return BitConverter.ToInt32(header, peOffset + 0x18 + 0x38);
        }

        private IntPtr LocateBySignature(IntPtr moduleBase, int moduleSize)
        {
            const int ChunkSize = 1 << 20;
            var pattern = LimiterSignature;
            var buffer = new byte[ChunkSize + pattern.Length];
            var baseAddress = (ulong)moduleBase.ToInt64();
            var endAddress = baseAddress + (ulong)moduleSize;
            var cursor = baseAddress;

            while (cursor < endAddress)
            {
                MEMORY_BASIC_INFORMATION info;
                if (VirtualQueryEx(_handle, new IntPtr((long)cursor), out info, new IntPtr(Marshal.SizeOf<MEMORY_BASIC_INFORMATION>())) == IntPtr.Zero) break;

                var regionBase = (ulong)info.BaseAddress.ToInt64();
                var regionSize = (ulong)info.RegionSize.ToInt64();
                if (regionSize == 0 || regionBase + regionSize <= cursor) break;

                var readable = info.State == MEM_COMMIT && (info.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0;
                if (readable)
                {
                    var position = regionBase;
                    var regionEnd = regionBase + regionSize;
                    while (position < regionEnd)
                    {
                        var blockSize = (int)Math.Min((ulong)ChunkSize, regionEnd - position);
                        var want = (int)Math.Min((ulong)(blockSize + pattern.Length - 1), regionEnd - position);

                        if (Native.ReadProcessMemory(_handle, new IntPtr((long)position), buffer, want, out var read) && read >= blockSize)
                        {
                            for (var i = 0; i + pattern.Length <= read; i++)
                            {
                                if (i >= blockSize) break;
                                if (!MatchesAt(buffer, i, pattern)) continue;
                                var matchAddress = position + (ulong)i;
                                var displacement = BitConverter.ToInt32(buffer, i + 2);
                                var target = (ulong)((long)matchAddress + 6 + displacement);
                                if (target < baseAddress || target >= endAddress) continue;
                                var current = ReadInt(new IntPtr((long)target));
                                if (current is >= -1 and <= 100000) return new IntPtr((long)target);
                            }
                        }
                        position += (ulong)blockSize;
                    }
                }
                cursor = regionBase + regionSize;
            }
            return IntPtr.Zero;
        }

        private static bool MatchesAt(byte[] buffer, int offset, byte?[] pattern)
        {
            for (var i = 0; i < pattern.Length; i++)
            {
                var expected = pattern[i];
                if (expected.HasValue && buffer[offset + i] != expected.Value) return false;
            }
            return true;
        }

        private int? ReadInt(IntPtr address)
        {
            var buffer = new byte[4];
            if (Native.ReadProcessMemory(_handle, address, buffer, buffer.Length, out var read) && read == buffer.Length)
                return BitConverter.ToInt32(buffer, 0);
            return null;
        }

        private void WriteInt(IntPtr address, int value)
        {
            var buffer = BitConverter.GetBytes(value);
            Native.WriteProcessMemory(_handle, address, buffer, buffer.Length, out _);
        }

        // ---------- 模块基址 ----------

        public static IntPtr GetModuleBase(IntPtr hProcess, string moduleName)
        {
            var moduleNameLower = moduleName.ToLowerInvariant();
            var modules = new IntPtr[1024];
            if (!Native.EnumProcessModulesEx(hProcess, modules, (uint)(modules.Length * IntPtr.Size), out var bytesNeeded, 2))
                return IntPtr.Zero;

            foreach (var module in modules)
            {
                if (module == IntPtr.Zero) continue;
                var sb = new System.Text.StringBuilder(1024);
                if (Native.GetModuleBaseName(hProcess, module, sb, (uint)sb.Capacity) == 0) continue;
                if (sb.ToString().ToLowerInvariant() != moduleNameLower) continue;
                if (!Native.GetModuleInformation(hProcess, module, out var moduleInfo, (uint)Marshal.SizeOf<MODULEINFO>())) continue;
                return moduleInfo.lpBaseOfDll;
            }
            return IntPtr.Zero;
        }
    }
}
