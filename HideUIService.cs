using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PetitPlanetTool
{
    /// <summary>
    /// 隐藏游戏界面（移植自 Fisnetia/petitplanet-toolbox 的 uicam.rs / uiparts.rs / scene.rs）。
    /// 原理：游戏 UI 全由一台叫 UICamera 的摄像机绘制（只画 UI 图层=5）。
    ///   - 全部隐藏：把 UICamera 的 cullingMask 改成 0，界面就不画了，改回原值恢复。
    ///   - 单独隐藏：把某个 UI GameObject 的 Transform 缩放改成 0，三角形面积为 0 不渲染，
    ///     对象仍激活（按钮快捷键照常），改回原值恢复。改完推一下主画布 plane distance 触发重绘。
    /// 找对象走 Unity 对象表（Object::ms_IDToPointer 快照），只读内存、零注入。
    /// 地址只对国服 1.0.0 有效。
    /// </summary>
    internal class HideUIService : IDisposable
    {
        // ---- 常量（国服 1.0.0，UnityPlayer.dll 的 RVA）----
        private const ulong GO_VT_RVA = 0x1B04E50;     // GameObject 虚表
        private const ulong CAMERA_VT_RVA = 0x1B07430; // Camera 虚表

        // GameObject 字段
        private const ulong OFF_COMPS = 0x30;   // 组件数组指针
        private const ulong OFF_NCOMP = 0x3C;   // 组件数 u16
        private const ulong OFF_LAYER = 0x40;   // 图层 i32
        private const ulong OFF_CACHED = 0x47;  // 是否显示 u8
        private const ulong OFF_NAME = 0x50;    // 名称（指向字符串）

        // Component 字段
        private const ulong OFF_COMP_GO = 0x28; // Component -> GameObject

        // Transform 字段
        private const ulong OFF_TR_HIER = 0x30; // TransformHierarchy*
        private const ulong OFF_TR_INDEX = 0x38; // hierarchy 序号 i32
        private const ulong OFF_PARENT = 0x88;  // 父 Transform

        // TransformHierarchy
        private const ulong OFF_HIER_TRS = 0x18; // TRS 表指针
        private const ulong TRS_STRIDE = 48;     // 每项 48 字节
        private const ulong TRS_SCALE = 32;      // 缩放偏移（3 x f32）

        // Camera 字段
        private const ulong OFF_MASK = 0x444;    // cullingMask
        private const ulong OFF_RECT = 0x434;
        private const ulong OFF_NEAR = 0x46C;
        private const ulong OFF_FAR = 0x470;
        private const ulong CAM_SPAN = 0x480;

        // Canvas 字段
        private const ulong OFF_CANVAS_MODE = 0x38;
        private const ulong OFF_CANVAS_PLANE = 0x1E8;

        private const int UI_LAYER = 5;
        private const float NUDGE = 0.05f;
        private const string CAM_NAME = "UICamera";

        // 5 个 UI 部件路径（后缀匹配）
        public static readonly (string label, string[] suffixes)[] Parts = {
            ("UID",     new[] { "TopLayer/UIDpage(Clone)" }),
            ("延迟",     new[] { "EntrancePanel(Clone)/Top/TopLine1LeftBtn/MobileBtn/ping" }),
            ("导航栏",   new[] { "EntrancePanel(Clone)/Top/TopLine1Btn" }),
            ("任务导览", new[] { "TrackingMainPanel(Clone)/Content/trans_content/TrackingPermanentPanel" }),
            ("左下按钮", new[] { "EntrancePanel(Clone)/bottom_ui/Left", "KeyMouseInput(Clone)/ShowMouse" }),
        };

        public enum State { NoGame, Unsupported, Idle, Searching, Ready, NotFound }
        public State St { get; private set; } = State.NoGame;
        public string LastError { get; private set; } = string.Empty;

        public bool AllHidden { get; private set; }
        public bool WantAllHidden { get; private set; }  // 想全部隐藏
        public int WantParts { get; private set; }       // 想隐藏的部件位掩码
        public int AppliedParts { get; private set; }    // 已实际隐藏的位掩码
        public int FoundParts { get; private set; }      // 已定位到的部件位掩码

        private IntPtr _handle = IntPtr.Zero;
        private int _pid;

        private ulong _cam;         // UICamera（Camera 组件）地址
        private uint _origMask;
        private ulong _camVt;

        private ulong[] _partGo = new ulong[Parts.Length];          // 部件 GameObject 地址
        private byte[][] _partOrigScale = new byte[Parts.Length][]; // 原始 scale（12 字节）

        private ulong _canvas;     // Canvas 组件地址
        private float _nudgeOrig;
        private bool _nudged;

        private long _nextSearch;
        private Task<(bool ok, string err)> _scanTask;
        private Snapshot _snap;

        private class Node
        {
            public ulong go;
            public ulong tr;
            public ulong parentGo;
            public string name;
            public byte cached;
            public ulong comps;
            public ushort ncomp;
        }

        private class Snapshot
        {
            public ulong cam;
            public ulong camVt;
            public uint camMask;
            public ulong[] parts = new ulong[Parts.Length];
            public ulong canvas;
        }

        // ---------- 内存读写 ----------
        private bool ReadBytes(ulong addr, byte[] buf)
        {
            if (_handle == IntPtr.Zero) return false;
            return Native.ReadProcessMemory(_handle, (IntPtr)(long)addr, buf, buf.Length, out var read) && read == buf.Length;
        }

        private ulong ReadU64(ulong addr)
        {
            var b = new byte[8];
            return ReadBytes(addr, b) ? BitConverter.ToUInt64(b, 0) : 0;
        }

        private int? ReadI32(ulong addr)
        {
            var b = new byte[4];
            return ReadBytes(addr, b) ? BitConverter.ToInt32(b, 0) : (int?)null;
        }

        private uint? ReadU32(ulong addr)
        {
            var b = new byte[4];
            return ReadBytes(addr, b) ? BitConverter.ToUInt32(b, 0) : (uint?)null;
        }

        private float? ReadF32(ulong addr)
        {
            var b = new byte[4];
            return ReadBytes(addr, b) ? BitConverter.ToSingle(b, 0) : (float?)null;
        }

        private bool WriteBytes(ulong addr, byte[] buf)
        {
            if (_handle == IntPtr.Zero) return false;
            return Native.WriteProcessMemory(_handle, (IntPtr)(long)addr, buf, buf.Length, out var written) && written == buf.Length;
        }

        private bool WriteU32(ulong addr, uint val) => WriteBytes(addr, BitConverter.GetBytes(val));
        private bool WriteF32(ulong addr, float val) => WriteBytes(addr, BitConverter.GetBytes(val));

        private bool IsHeap(ulong p) => p > 0x10000;

        private static bool InRange(ulong p, ulong lo, ulong hi) => p >= lo && p < hi;

        private static float F32At(byte[] b, int o) => BitConverter.ToSingle(b, o);

        private string ReadStr(ulong p)
        {
            if (!IsHeap(p)) return "";
            var b = new byte[96];
            if (!ReadBytes(p, b)) return "";
            var n = Array.IndexOf(b, (byte)0);
            if (n < 0) n = b.Length;
            if (n == 0) return "";
            try { return System.Text.Encoding.UTF8.GetString(b, 0, n); }
            catch { return ""; }
        }

        // ---------- 模块信息 ----------
        private (ulong baseAddr, ulong size)? GetModule(string name)
        {
            var h = Native.OpenProcess(ProcessAccess.QUERY_INFORMATION | ProcessAccess.VM_READ, false, (uint)_pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var baseAddr = MemoryService.GetModuleBase(h, name);
                if (baseAddr == IntPtr.Zero) return null;
                // 读游戏进程的 PE 头算 SizeOfImage（不能用 Marshal，那是本进程内存）
                var header = new byte[0x400];
                if (!Native.ReadProcessMemory(h, baseAddr, header, header.Length, out var read) || read < 0x200) return null;
                if (header[0] != (byte)'M' || header[1] != (byte)'Z') return null;
                var peOffset = BitConverter.ToInt32(header, 0x3C);
                if (peOffset <= 0 || peOffset + 0x18 + 0x40 > header.Length) return null;
                if (header[peOffset] != (byte)'P' || header[peOffset + 1] != (byte)'E') return null;
                var size = BitConverter.ToUInt32(header, peOffset + 0x18 + 0x38);
                return ((ulong)baseAddr.ToInt64(), size);
            }
            finally { Native.CloseHandle(h); }
        }

        // ---------- PE 段解析 ----------
        private (ulong dataLo, ulong dataHi, ulong rdataLo, ulong rdataHi)? ReadSections(ulong moduleBase)
        {
            var hdr = new byte[0x1000];
            if (!ReadBytes(moduleBase, hdr) || hdr[0] != (byte)'M' || hdr[1] != (byte)'Z') return null;
            var pe = BitConverter.ToInt32(hdr, 0x3C);
            if (pe <= 0 || pe + 24 >= hdr.Length) return null;
            if (hdr[pe] != (byte)'P' || hdr[pe + 1] != (byte)'E') return null;
            var n = BitConverter.ToUInt16(hdr, pe + 6);
            var opt = BitConverter.ToUInt16(hdr, pe + 20);
            ulong dataLo = 0, dataHi = 0, rdataLo = 0, rdataHi = 0;
            for (var k = 0; k < n; k++)
            {
                var o = pe + 24 + opt + k * 40;
                if (o + 40 > hdr.Length) break;
                var name = System.Text.Encoding.ASCII.GetString(hdr, o, 8).TrimEnd('\0');
                var vs = BitConverter.ToUInt32(hdr, o + 8);
                var va = BitConverter.ToUInt32(hdr, o + 12);
                if (name == ".data") { dataLo = moduleBase + va; dataHi = dataLo + vs; }
                else if (name == ".rdata") { rdataLo = moduleBase + va; rdataHi = rdataLo + vs; }
            }
            if (dataLo == 0 || rdataLo == 0) return null;
            return (dataLo, dataHi, rdataLo, rdataHi);
        }

        // ---------- 对象表快照 ----------
        private List<ulong> RuntimeObjects(ulong moduleBase, ulong moduleSize, (ulong, ulong) rdata, (ulong, ulong) data)
        {
            var (dataLo, dataHi) = data;
            var dataSize = dataHi - dataLo;
            var maxRead = (int)Math.Min(dataSize, 16u * 1024 * 1024);
            var d = new byte[maxRead];
            if (!ReadBytes(dataLo, d)) return null;

            for (long o = 0; o + 16 <= d.Length; o += 8)
            {
                var q = BitConverter.ToUInt64(d, (int)o);
                if (!IsHeap(q) || InRange(q, moduleBase, moduleBase + moduleSize)) continue;
                // 读表头 {buckets, mask, cnt}
                var head = new byte[16];
                if (!ReadBytes(q, head)) continue;
                var buckets = BitConverter.ToUInt64(head, 0);
                var mask = BitConverter.ToUInt32(head, 8);
                var cnt = BitConverter.ToUInt32(head, 12);
                if (!IsHeap(buckets)) continue;
                if (mask % 8 != 0) continue;
                var nodes = mask / 8 + 1;
                // 2 的幂
                if ((nodes & (nodes - 1)) != 0) continue;
                if (nodes < 4096 || nodes > (1u << 25)) continue;
                if (cnt < 1000 || cnt > nodes) continue;
                if (!VerifyTable(buckets, nodes, rdata)) continue;

                // 遍历所有槽
                var objs = new List<ulong>();
                const int NODE = 24;
                const ulong PER = 43690; // 每次读约 1MB
                for (ulong k = 0; k < nodes; k += PER)
                {
                    var chunk = Math.Min(PER, nodes - k);
                    var buf = new byte[(int)(chunk * NODE)];
                    if (!ReadBytes(buckets + k * NODE, buf)) continue;
                    for (ulong i = 0; i < chunk; i++)
                    {
                        var e = (int)(i * NODE);
                        var hash = BitConverter.ToUInt32(buf, e);
                        if (hash >= 0xFFFF_FFFE) continue; // 空槽
                        var id = BitConverter.ToInt32(buf, e + 8);
                        var p = BitConverter.ToUInt64(buf, e + 16);
                        if (id < 0 && IsHeap(p)) objs.Add(p);
                    }
                }
                return objs;
            }
            return null;
        }

        private bool VerifyTable(ulong buckets, ulong nodes, (ulong, ulong) rdata)
        {
            const int NODE = 24;
            var sample = (int)Math.Min(nodes, 256u);
            var buf = new byte[sample * NODE];
            if (!ReadBytes(buckets, buf)) return false;
            int good = 0, bad = 0;
            for (var i = 0; i < sample; i++)
            {
                var e = i * NODE;
                var hash = BitConverter.ToUInt32(buf, e);
                if (hash >= 0xFFFF_FFFE) continue;
                var p = BitConverter.ToUInt64(buf, e + 16);
                if (!IsHeap(p)) { bad++; continue; }
                var vt = ReadU64(p);
                if (InRange(vt, rdata.Item1, rdata.Item2)) good++;
                else bad++;
            }
            return good >= 20 && bad * 10 <= good;
        }

        private bool IsGo(ulong o)
        {
            var b = new byte[0x40];
            if (!ReadBytes(o, b)) return false;
            var arr = BitConverter.ToUInt64(b, (int)OFF_COMPS);
            var n = BitConverter.ToUInt16(b, (int)OFF_NCOMP);
            if (!IsHeap(arr) || n == 0 || n > 64) return false;
            var c = ReadU64(arr + 8); // 第一个组件 Transform
            if (!IsHeap(c)) return false;
            return ReadU64(c + OFF_COMP_GO) == o;
        }

        // ---------- 快照 ----------
        private Snapshot BuildSnapshot(ulong moduleBase, ulong moduleSize)
        {
            var sections = ReadSections(moduleBase);
            if (!sections.HasValue) return null;
            var (dataLo, dataHi, rdataLo, rdataHi) = sections.Value;
            var objs = RuntimeObjects(moduleBase, moduleSize, (rdataLo, rdataHi), (dataLo, dataHi));
            if (objs == null || objs.Count == 0) return null;

            var goVt = moduleBase + GO_VT_RVA;
            var camVt = moduleBase + CAMERA_VT_RVA;

            // 遍历对象，筛选 UI 图层的 GameObject
            var nodes = new List<Node>();
            var trToGo = new Dictionary<ulong, ulong>();
            foreach (var o in objs)
            {
                var vt = ReadU64(o);
                if (vt != goVt) continue;
                var b = new byte[0x60];
                if (!ReadBytes(o, b)) continue;
                if (BitConverter.ToInt32(b, (int)OFF_LAYER) != UI_LAYER) continue;
                var arr = BitConverter.ToUInt64(b, (int)OFF_COMPS);
                var n = BitConverter.ToUInt16(b, (int)OFF_NCOMP);
                if (!IsHeap(arr) || n == 0 || n > 64) continue;
                var tr = ReadU64(arr + 8);
                if (!IsHeap(tr)) continue;
                var namePtr = BitConverter.ToUInt64(b, (int)OFF_NAME);
                var name = ReadStr(namePtr);
                if (name.Length == 0) continue;
                nodes.Add(new Node
                {
                    go = o,
                    tr = tr,
                    name = name,
                    cached = b[OFF_CACHED],
                    comps = arr,
                    ncomp = n,
                });
                trToGo[tr] = o;
            }
            if (nodes.Count == 0) return null;

            // 建父子关系
            foreach (var nd in nodes)
            {
                var parent = ReadU64(nd.tr + OFF_PARENT);
                if (parent != 0 && trToGo.TryGetValue(parent, out var pg))
                    nd.parentGo = pg;
            }

            var snap = new Snapshot();

            // 找 UICamera
            foreach (var nd in nodes)
            {
                if (nd.name != CAM_NAME) continue;
                for (var k = 1; k < Math.Min((int)nd.ncomp, 16); k++)
                {
                    var c = ReadU64(nd.comps + (ulong)k * 16 + 8);
                    if (!IsHeap(c)) continue;
                    if (ReadU64(c) != camVt) continue;
                    var mask = ReadU32(c + OFF_MASK);
                    if (mask.HasValue && mask.Value != 0)
                    {
                        snap.cam = c;
                        snap.camVt = camVt;
                        snap.camMask = mask.Value;
                        break;
                    }
                }
                if (snap.cam != 0) break;
            }

            // 找 5 个部件（路径后缀匹配，优先第一个 suffix）
            for (var pi = 0; pi < Parts.Length; pi++)
            {
                ulong best = 0;
                foreach (var suffix in Parts[pi].suffixes)
                {
                    if (best != 0) break;
                    var last = suffix.Split('/').Last();
                    foreach (var nd in nodes)
                    {
                        if (nd.name != last) continue;
                        if (!EndsWith(nodes, nd, suffix)) continue;
                        best = nd.go;
                        break;
                    }
                }
                snap.parts[pi] = best;
            }

            // 找主画布 Canvas（UIRoot/Canvas）
            foreach (var nd in nodes)
            {
                if (nd.name != "Canvas") continue;
                var parent = nodes.FirstOrDefault(x => x.go == nd.parentGo);
                if (parent == null || parent.name != "UIRoot") continue;
                for (var k = 1; k < Math.Min((int)nd.ncomp, 16); k++)
                {
                    var c = ReadU64(nd.comps + (ulong)k * 16 + 8);
                    if (!IsHeap(c)) continue;
                    var mode = ReadI32(c + OFF_CANVAS_MODE);
                    var plane = ReadF32(c + OFF_CANVAS_PLANE);
                    if (mode == 1 && plane.HasValue && plane.Value > 0.01f && plane.Value < 10000f)
                    {
                        snap.canvas = c;
                        break;
                    }
                }
                if (snap.canvas != 0) break;
            }

            return snap;
        }

        private bool EndsWith(List<Node> nodes, Node start, string suffix)
        {
            var segs = suffix.Split('/');
            var cur = start;
            for (var i = segs.Length - 1; i >= 0; i--)
            {
                if (cur == null || cur.name != segs[i]) return false;
                if (cur.parentGo == 0) return i == 0;
                cur = nodes.FirstOrDefault(x => x.go == cur.parentGo);
            }
            return true;
        }

        // ---------- 整块扫描兜底（找 UICamera）----------
        private Snapshot ScanFallback(ulong moduleBase, ulong moduleSize)
        {
            var camVt = moduleBase + CAMERA_VT_RVA;
            var snap = new Snapshot();

            ulong addr = 0x10000;
            var buf = new byte[8 << 20];
            while (addr < 0x7FFF_FFFF_FFFF)
            {
                MBI mbi;
                if (VirtualQueryEx2(addr, out mbi) == IntPtr.Zero) break;
                var rb = (ulong)mbi.BaseAddress.ToInt64();
                var next = rb + (ulong)mbi.RegionSize.ToInt64();
                if (next <= addr) break;
                // 只看已提交的私有可读写内存
                if (mbi.State == 0x1000 && mbi.Type == 0x20000 && (mbi.Protect & 0xFF) == 0x04)
                {
                    ulong start = rb;
                    while (start < next)
                    {
                        var len = Math.Min((ulong)buf.Length, next - start);
                        if (!ReadBytes(start, buf)) { start += len; continue; }
                        var lim = (start + len >= next) ? (long)(len - 8) : (long)(len - CAM_SPAN);
                        for (long i = 0; i <= lim; i += 8)
                        {
                            var q = BitConverter.ToUInt64(buf, (int)i);
                            if (q != camVt) continue;
                            var cam = start + (ulong)i;
                            if (!IsUiCamera(cam)) continue;
                            var mask = ReadU32(cam + OFF_MASK);
                            if (mask.HasValue && mask.Value != 0)
                            {
                                snap.cam = cam;
                                snap.camVt = camVt;
                                snap.camMask = mask.Value;
                                return snap;
                            }
                        }
                        if (start + len >= next) break;
                        start += (len > CAM_SPAN) ? len - CAM_SPAN : len;
                    }
                }
                addr = next;
            }
            return snap;
        }

        private bool IsUiCamera(ulong cam)
        {
            var go = ReadU64(cam + OFF_COMP_GO);
            if (!IsHeap(go)) return false;
            var np = ReadU64(go + OFF_NAME);
            if (!IsHeap(np)) return false;
            var name = ReadStr(np);
            return name == CAM_NAME;
        }

        // ---------- 内部 VirtualQueryEx ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct MBI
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
        private static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MBI info, IntPtr length);

        private IntPtr VirtualQueryEx2(ulong address, out MBI info)
        {
            return VirtualQueryEx(_handle, (IntPtr)(long)address, out info, (IntPtr)Marshal.SizeOf<MBI>());
        }

        // ---------- 对外接口 ----------
        public bool Attach(int pid)
        {
            Detach();
            _pid = pid;
            _handle = Native.OpenProcess(ProcessAccess.QUERY_INFORMATION | ProcessAccess.VM_READ | ProcessAccess.VM_WRITE, false, (uint)pid);
            if (_handle == IntPtr.Zero)
            {
                LastError = "打不开游戏进程（请以管理员运行）";
                St = State.NoGame;
                return false;
            }
            St = State.Idle;
            return true;
        }

        private void Search()
        {
            St = State.Searching;
            var pid = _pid;
            _scanTask = Task.Run(() =>
            {
                try
                {
                    var mod = GetModule("UnityPlayer.dll");
                    if (!mod.HasValue) return (false, "找不到 UnityPlayer.dll");
                    var (baseAddr, size) = mod.Value;
                    var snap = BuildSnapshot(baseAddr, size);
                    if (snap == null || snap.cam == 0)
                    {
                        // 兜底整块扫描
                        snap = ScanFallback(baseAddr, size);
                    }
                    if (snap == null || snap.cam == 0)
                        return (false, "没找到界面摄像机 UICamera，请进入游戏主界面后重试");
                    _snap = snap;
                    return (true, "");
                }
                catch (Exception ex)
                {
                    return (false, "扫描出错：" + ex.Message);
                }
            });
        }

        /// <summary>每 500ms 调一次</summary>
        public void Tick(bool gameRunning, int pid)
        {
            if (!gameRunning)
            {
                if (St != State.NoGame) { Detach(); St = State.NoGame; }
                return;
            }
            if (_handle == IntPtr.Zero)
            {
                if (!Attach(pid)) return;
            }

            // 扫描结果回收
            if (_scanTask != null && _scanTask.IsCompleted)
            {
                var (ok, err) = _scanTask.Result;
                _scanTask = null;
                if (ok)
                {
                    _cam = _snap.cam;
                    _camVt = _snap.camVt;
                    _origMask = _snap.camMask;
                    for (var i = 0; i < Parts.Length; i++)
                    {
                        _partGo[i] = _snap.parts[i];
                        if (_partGo[i] != 0) FoundParts |= 1 << i;
                    }
                    _canvas = _snap.canvas;
                    St = State.Ready;
                    LastError = "";
                    // 应用待隐藏状态
                    ApplyPending();
                }
                else
                {
                    LastError = err;
                    St = State.NotFound;
                    _nextSearch = Environment.TickCount64 + 5000; // 5 秒后重试
                }
            }

            // 需要隐藏且还没找到时，触发/重试扫描
            if ((St == State.Idle || St == State.NotFound) && WantAnything && Environment.TickCount64 >= _nextSearch)
            {
                _nextSearch = Environment.TickCount64 + 5000;
                Search();
            }

            // 隐藏期间：界面被游戏改回来就再改回去
            if (AllHidden && St == State.Ready)
            {
                if (!IsUiCamera(_cam)) { AllHidden = false; }
                else
                {
                    var m = ReadU32(_cam + OFF_MASK);
                    if (m.HasValue && m.Value != 0)
                    {
                        _origMask = m.Value;
                        WriteU32(_cam + OFF_MASK, 0);
                    }
                }
            }

            // nudge 恢复
            Unnudge();
        }

        private void ApplyPending()
        {
            // 全部隐藏
            if (WantAllHidden && !AllHidden)
            {
                if (_cam != 0)
                {
                    var m = ReadU32(_cam + OFF_MASK);
                    if (m.HasValue && m.Value != 0) _origMask = m.Value;
                    if (WriteU32(_cam + OFF_MASK, 0)) AllHidden = true;
                }
            }
            // 部件隐藏
            for (var i = 0; i < Parts.Length; i++)
            {
                var want = (WantParts & (1 << i)) != 0;
                var applied = (AppliedParts & (1 << i)) != 0;
                if (want != applied) ApplyPart(i, want);
            }
        }

        private bool WantAnything => WantAllHidden || WantParts != 0;

        /// <summary>全部隐藏开关</summary>
        public void SetAllHidden(bool on)
        {
            WantAllHidden = on;
            if (on)
            {
                if (St == State.Ready && _cam != 0)
                {
                    var m = ReadU32(_cam + OFF_MASK);
                    if (m.HasValue && m.Value != 0) _origMask = m.Value;
                    if (WriteU32(_cam + OFF_MASK, 0)) AllHidden = true;
                }
            }
            else
            {
                if (_cam != 0 && _origMask != 0) WriteU32(_cam + OFF_MASK, _origMask);
                AllHidden = false;
            }
        }

        /// <summary>单独部件开关</summary>
        public void SetPart(int i, bool on)
        {
            if (on) WantParts |= 1 << i; else WantParts &= ~(1 << i);
            ApplyPart(i, on);
        }

        private ulong ScaleAddr(ulong go)
        {
            var comps = ReadU64(go + OFF_COMPS);
            if (!IsHeap(comps)) return 0;
            var tr = ReadU64(comps + 8);
            if (!IsHeap(tr)) return 0;
            var hier = ReadU64(tr + OFF_TR_HIER);
            var idx = ReadI32(tr + OFF_TR_INDEX);
            if (!IsHeap(hier) || idx == null || idx < 0 || idx > 1_000_000) return 0;
            var trs = ReadU64(hier + OFF_HIER_TRS);
            if (!IsHeap(trs)) return 0;
            return trs + (ulong)idx.Value * TRS_STRIDE + TRS_SCALE;
        }

        private void ApplyPart(int i, bool on)
        {
            if (_partGo[i] == 0) return;
            var sa = ScaleAddr(_partGo[i]);
            if (sa == 0) return;

            if (on)
            {
                var cur = new byte[12];
                if (!ReadBytes(sa, cur)) return;
                // 已经是 0 就算了
                if (F32At(cur, 0) == 0 && F32At(cur, 4) == 0 && F32At(cur, 8) == 0) return;
                _partOrigScale[i] = cur;
                var tiny = new byte[12];
                if (WriteBytes(sa, tiny))
                {
                    AppliedParts |= 1 << i;
                    Nudge();
                }
            }
            else
            {
                if (_partOrigScale[i] != null)
                {
                    if (WriteBytes(sa, _partOrigScale[i])) Nudge();
                    _partOrigScale[i] = null;
                }
                AppliedParts &= ~(1 << i);
            }
        }

        private void Nudge()
        {
            if (_nudged || _canvas == 0) return;
            var v = ReadF32(_canvas + OFF_CANVAS_PLANE);
            if (!v.HasValue || v.Value <= 0.01f || v.Value >= 10000f) return;
            if (WriteF32(_canvas + OFF_CANVAS_PLANE, v.Value + NUDGE))
            {
                _nudgeOrig = v.Value;
                _nudged = true;
            }
        }

        private void Unnudge()
        {
            if (!_nudged || _canvas == 0) return;
            WriteF32(_canvas + OFF_CANVAS_PLANE, _nudgeOrig);
            _nudged = false;
        }

        public void Restore()
        {
            if (_handle == IntPtr.Zero) return;
            if (AllHidden)
            {
                if (_cam != 0 && _origMask != 0) WriteU32(_cam + OFF_MASK, _origMask);
                AllHidden = false;
            }
            for (var i = 0; i < Parts.Length; i++)
            {
                if ((AppliedParts & (1 << i)) == 0) continue;
                if (_partGo[i] != 0)
                {
                    var sa = ScaleAddr(_partGo[i]);
                    if (sa != 0 && _partOrigScale[i] != null)
                        WriteBytes(sa, _partOrigScale[i]);
                }
                _partOrigScale[i] = null;
                AppliedParts &= ~(1 << i);
            }
            Unnudge();
            WantParts = 0;
            WantAllHidden = false;
        }

        public void Detach()
        {
            if (_handle != IntPtr.Zero) { Native.CloseHandle(_handle); _handle = IntPtr.Zero; }
            St = State.NoGame;
            _pid = 0;
            _cam = 0;
            _origMask = 0;
            _canvas = 0;
            _nudged = false;
            Array.Clear(_partGo, 0, _partGo.Length);
            for (var i = 0; i < _partOrigScale.Length; i++) _partOrigScale[i] = null;
            AllHidden = false;
            AppliedParts = 0;
            FoundParts = 0;
            WantParts = 0;
            WantAllHidden = false;
            _scanTask = null;
            _snap = null;
            LastError = string.Empty;
        }

        public void Dispose() => Detach();
    }
}
