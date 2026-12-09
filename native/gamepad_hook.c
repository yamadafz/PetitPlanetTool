// ============================================================================
// gamepad_hook.c — 星布谷地 手柄/键盘 双向自动切换（v6 多手柄兼容版）
// ============================================================================
// 背景：游戏自带自动切换（PlayerInput.OnControlsChanged）被米哈游禁用，
//       ChangeControlMode 正常切换无效，只有 ChangeControlModeByGM 能强制切换。
// 本 DLL 自己实现双向自动切换：
//   - 检测到手柄输入（按钮/摇杆/扳机） -> ChangeControlModeByGM(2) 手柄模式
//   - 检测到键盘/鼠标输入              -> ChangeControlModeByGM(1) 键鼠模式
//
// 枚举值（实测）：
//   ChangeControlModeByGM(1) = 键鼠   ChangeControlModeByGM(2) = 手柄
//
// v6 修复：XInput 只轮询 0 号槽导致盖世小鸡 G7 Pro 等手柄（占用 1/2/3 号槽）
//         检测不到。现在遍历全部 4 个槽位，并加 XInput1_3 兜底 + 日志到临时目录。
// ============================================================================
#include <windows.h>
#include <winreg.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <stdarg.h>
#include <cfgmgr32.h>
#include <hidsdi.h>
#include <hidpi.h>
#include <wchar.h>

typedef void (*get_api_table_fn)(void* table);
typedef void* (*fn0)(void);
typedef void* (*fn1)(void* a1);
typedef void* (*fn2i)(void* a1, size_t i);
typedef void** (*fn2s)(void* a1, size_t* sz);
typedef const char* (*fn1c)(void* a1);
typedef void* (*fn2iter)(void* a1, void** iter);
typedef void* (*fn_invoke)(void* method, void* obj, void** params, void** exc);

enum {
    IDX_DOMAIN_GET = 11,
    IDX_CLASS_GET_METHODS = 43,
    IDX_CLASS_GET_NAME = 46,
    IDX_DOMAIN_GET_ASSEMBLIES = 73,
    IDX_ASSEMBLY_GET_IMAGE = 24,
    IDX_METHOD_GET_NAME = 139,
    IDX_OBJECT_UNBOX = 161,
    IDX_RUNTIME_INVOKE = 170,
    IDX_IMAGE_GET_CLASS_COUNT = 213,
    IDX_IMAGE_GET_CLASS = 214,
};

#define MODE_KEYMOUSE 1
#define MODE_GAMEPAD 2

// ---- 日志：写到临时目录，朋友电脑也能生成 ----
static char g_logpath[MAX_PATH];
static void init_logpath(void) {
    char tmp[MAX_PATH];
    if (GetTempPathA(sizeof(tmp), tmp) == 0)
        strcpy_s(tmp, sizeof(tmp), "C:\\Windows\\Temp\\");
    _snprintf_s(g_logpath, sizeof(g_logpath), _TRUNCATE, "%sPetitPlanetTool_gamepad.log", tmp);
}
static void log_line(const char* fmt, ...) {
    FILE* f = fopen(g_logpath, "a");
    if (f) {
        SYSTEMTIME st;
        GetLocalTime(&st);
        fprintf(f, "[%02u:%02u:%02u.%03u] ", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
        va_list ap;
        va_start(ap, fmt);
        vfprintf(f, fmt, ap);
        va_end(ap);
        fprintf(f, "\n");
        fclose(f);
    }
}

#define WM_REFLECT (WM_USER + 777)
#define TIMER_ID 777
#define POLL_INTERVAL_MS 16   // 约 60Hz，保证模拟光标流畅

static void* g_table[256];
static WNDPROC g_orig = NULL;
static volatile LONG g_done = 0;

static void* g_cls = NULL;
static void* g_m_getctrl = NULL;
static void* g_m_change = NULL;
static volatile int g_current_mode = -1;

static void* g_m_touch_enable = NULL;  // OldInput.set_multiTouchEnabled
static volatile int g_touch_flag = -1; // 触屏模式标志缓存（-1 未初始化）

static volatile int g_focused = 1;         // 窗口是否有焦点（失焦期间释放 DualSense 句柄）
static volatile int g_resync_pending = 0;  // 焦点恢复后需要重新上报一次控制模式

static void* g_m_bb_get = NULL;       // InputSettings.get_backgroundBehavior
static void* g_m_bb_set = NULL;       // InputSettings.set_backgroundBehavior
static void* g_m_settings_get = NULL; // InputSystem.get_settings
static volatile int g_bb_tries = 0;   // 补丁尝试次数（0 表示还没首次尝试）

// 手柄模拟鼠标状态
static int g_click_down = 0;   // 鼠标按下键边沿检测
static int g_wheel_tick = 0;   // 滚轮节流计数
static DWORD g_cursor_hold = 0; // 触发键保持时间戳（去抖，防断续）
static int g_cursor_stable = 0;  // 触发键稳定状态（防抖后）
static int g_cursor_debounce = 0; // 防抖计数
static volatile int g_cursor_stick = 0; // 控制光标的摇杆：0=右摇杆 1=左摇杆

// ---- XInput ----
typedef struct { unsigned short wButtons; unsigned char bLeftTrigger; unsigned char bRightTrigger;
                 short sThumbLX; short sThumbLY; short sThumbRX; short sThumbRY; } XINPUT_GAMEPAD;
typedef struct { unsigned long dwPacketNumber; XINPUT_GAMEPAD Gamepad; } XINPUT_STATE;
typedef unsigned long (WINAPI* XInputGetStateFn)(unsigned long, XINPUT_STATE*);

static XInputGetStateFn g_xinput = NULL;

// 前向声明（DualSense 触控板鼠标用到 mouse_click，其定义在后面）
static void mouse_click(int down);

// ---- DualSense USB HID 活动检测（工具箱识别 PS 手柄活动，游戏继续读原生 PS 手柄）----
// 支持 USB DualSense (VID 054C / PID 0CE6)，报告 ID 0x01。不创建虚拟设备，只提供活动标志。
#define XINPUT_GAMEPAD_DPAD_UP 0x0001
#define XINPUT_GAMEPAD_DPAD_DOWN 0x0002
#define XINPUT_GAMEPAD_DPAD_LEFT 0x0004
#define XINPUT_GAMEPAD_DPAD_RIGHT 0x0008
#define XINPUT_GAMEPAD_START 0x0010
#define XINPUT_GAMEPAD_BACK 0x0020
#define XINPUT_GAMEPAD_LEFT_THUMB 0x0040
#define XINPUT_GAMEPAD_RIGHT_THUMB 0x0080
#define XINPUT_GAMEPAD_LEFT_SHOULDER 0x0100
#define XINPUT_GAMEPAD_RIGHT_SHOULDER 0x0200
#define XINPUT_GAMEPAD_A 0x1000
#define XINPUT_GAMEPAD_B 0x2000
#define XINPUT_GAMEPAD_X 0x4000
#define XINPUT_GAMEPAD_Y 0x8000

static SRWLOCK dsLock = SRWLOCK_INIT;
static HANDLE dsController = INVALID_HANDLE_VALUE;
static HANDLE dsReadEvent = NULL;
static OVERLAPPED dsPendingRead;
static BOOL dsReadPending = FALSE;
static BYTE dsReport[128];
static DWORD dsReportLength = 0;
static DWORD dsLastScan = 0;
static DWORD dsLastReport = 0;
static XINPUT_GAMEPAD dsGamepad;

// 触控板状态（DualSense 触控板 = 鼠标）
static int ds_touch_present = 0;   // 触点活动标志
static int ds_touch_x = 0;          // 触控板 X（0-1919）
static int ds_touch_y = 0;          // 触控板 Y（0-1079）
static int ds_tpad_pressed = 0;     // 触控板物理按下（report[10] bit 1）
static int ds_touch_active = 0;     // 上一帧触点状态（用于重置）
static int ds_touch_last_x = 0;     // 上次触控板 X（相对移动）
static int ds_touch_last_y = 0;     // 上次触控板 Y
static int ds_tpad_down = 0;        // 左键按下状态（边沿检测）

static int ds_bluetooth = 0;   // 0=USB, 1=蓝牙（报告格式不同）

static int ds_path_match(const WCHAR* path) {
    for (; *path; ++path) {
        if (_wcsnicmp(path, L"vid_054c&pid_0ce6", 17) == 0) return 1;  // USB
        if (_wcsnicmp(path, L"vid_054c&pid_0df2", 17) == 0) return 1;  // 蓝牙
    }
    return 0;
}

static void ds_close(void) {
    if (dsController != INVALID_HANDLE_VALUE) {
        CancelIoEx(dsController, NULL);
        if (dsReadPending) {
            DWORD received = 0;
            GetOverlappedResult(dsController, &dsPendingRead, &received, TRUE);
        }
        CloseHandle(dsController);
    }
    if (dsReadEvent) CloseHandle(dsReadEvent);
    dsController = INVALID_HANDLE_VALUE;
    dsReadEvent = NULL;
    dsReadPending = FALSE;
    ds_bluetooth = 0;
    ZeroMemory(&dsGamepad, sizeof(dsGamepad));
    dsLastReport = 0;
    dsLastScan = 0;   // 允许立刻重新扫描，焦点回来时不用等节流
}

static void ds_find(void) {
    DWORD now = GetTickCount();
    if (dsLastScan && now - dsLastScan < 1000) return;
    dsLastScan = now;

    GUID hidGuid;
    ULONG length;
    HidD_GetHidGuid(&hidGuid);
    if (CM_Get_Device_Interface_List_SizeW(&length, &hidGuid, NULL,
            CM_GET_DEVICE_INTERFACE_LIST_PRESENT) != CR_SUCCESS || length < 2)
        return;
    WCHAR* paths = (WCHAR*)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, length * sizeof(WCHAR));
    if (!paths) return;
    if (CM_Get_Device_Interface_ListW(&hidGuid, NULL, paths, length,
            CM_GET_DEVICE_INTERFACE_LIST_PRESENT) == CR_SUCCESS) {
        for (WCHAR* path = paths; *path; path += wcslen(path) + 1) {
            if (!ds_path_match(path)) continue;
            HANDLE candidate = CreateFileW(path, GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING,
                FILE_FLAG_OVERLAPPED, NULL);
            if (candidate == INVALID_HANDLE_VALUE) continue;
            HIDD_ATTRIBUTES attributes;
            attributes.Size = sizeof(attributes);
            PHIDP_PREPARSED_DATA preparsed = NULL;
            HIDP_CAPS caps;
            BOOL suitable = HidD_GetAttributes(candidate, &attributes)
                && attributes.VendorID == 0x054c
                && (attributes.ProductID == 0x0ce6 || attributes.ProductID == 0x0df2)
                && HidD_GetPreparsedData(candidate, &preparsed);
            if (suitable) {
                suitable = HidP_GetCaps(preparsed, &caps) == HIDP_STATUS_SUCCESS
                    && caps.UsagePage == 1 && caps.Usage == 5
                    && caps.InputReportByteLength <= sizeof(dsReport);
                HidD_FreePreparsedData(preparsed);
            }
            if (!suitable) {
                CloseHandle(candidate);
                continue;
            }
            dsReadEvent = CreateEventW(NULL, TRUE, FALSE, NULL);
            if (!dsReadEvent) {
                CloseHandle(candidate);
                continue;
            }
            dsController = candidate;
            dsReportLength = caps.InputReportByteLength;
            ds_bluetooth = (attributes.ProductID == 0x0df2);
            HidD_SetNumInputBuffers(dsController, 2);
            log_line(ds_bluetooth ? "[DualSense] 已找到蓝牙 DualSense 手柄"
                                  : "[DualSense] 已找到 USB DualSense 手柄");
            break;
        }
    }
    HeapFree(GetProcessHeap(), 0, paths);
}

static void ds_decode(DWORD length) {
    XINPUT_GAMEPAD next;
    ZeroMemory(&next, sizeof(next));

    if (ds_bluetooth) {
        // ---- 蓝牙报告 ID 0x31 ----
        if (dsReport[0] != 0x31 || length < 11) return;
        next.sThumbLX = ((int)dsReport[3] - 128) * 256;
        next.sThumbLY = (128 - (int)dsReport[4]) * 255;
        next.sThumbRX = ((int)dsReport[5] - 128) * 256;
        next.sThumbRY = (128 - (int)dsReport[6]) * 255;
        next.bLeftTrigger = dsReport[8];
        next.bRightTrigger = dsReport[9];
        // 蓝牙按键：byte 1 = buttons1, byte 2 = buttons2
        BYTE b1 = dsReport[1];
        BYTE b2 = dsReport[2];
        WORD btns = 0;
        if (b1 & 0x01) btns |= XINPUT_GAMEPAD_X;              // Square → X
        if (b1 & 0x02) btns |= XINPUT_GAMEPAD_A;              // Cross → A
        if (b1 & 0x04) btns |= XINPUT_GAMEPAD_B;              // Circle → B
        if (b1 & 0x08) btns |= XINPUT_GAMEPAD_Y;              // Triangle → Y
        if (b1 & 0x10) btns |= XINPUT_GAMEPAD_LEFT_SHOULDER;  // L1 → LB
        if (b1 & 0x20) btns |= XINPUT_GAMEPAD_RIGHT_SHOULDER; // R1 → RB
        if (b2 & 0x01) btns |= XINPUT_GAMEPAD_BACK;           // Create → Back
        if (b2 & 0x02) btns |= XINPUT_GAMEPAD_START;          // Options → Start
        if (b2 & 0x04) btns |= XINPUT_GAMEPAD_LEFT_THUMB;     // L3
        if (b2 & 0x08) btns |= XINPUT_GAMEPAD_RIGHT_THUMB;    // R3
        // D-Pad（byte 7 低 4 位，编码同 USB）
        BYTE dpad = dsReport[7] & 0x0F;
        if (dpad == 0 || dpad == 1 || dpad == 7) btns |= XINPUT_GAMEPAD_DPAD_UP;
        if (dpad == 1 || dpad == 2 || dpad == 3) btns |= XINPUT_GAMEPAD_DPAD_RIGHT;
        if (dpad == 3 || dpad == 4 || dpad == 5) btns |= XINPUT_GAMEPAD_DPAD_DOWN;
        if (dpad == 5 || dpad == 6 || dpad == 7) btns |= XINPUT_GAMEPAD_DPAD_LEFT;
        next.wButtons = btns;

        // 触控板（蓝牙报告 >= 36 字节才有 Touch1 数据）
        if (length >= 36) {
            ds_touch_x = dsReport[33] | ((dsReport[34] & 0x0F) << 8);  // X 0-1919
            ds_touch_y = (dsReport[34] >> 4) | (dsReport[35] << 4);     // Y 0-1079
            // 蓝牙无接触时 Touch1 坐标为 0；有接触则坐标有效
            ds_touch_present = (ds_touch_x != 0 || ds_touch_y != 0);
            ds_tpad_pressed = (dsReport[2] & 0x20) != 0;                // byte 2 bit5 = 触摸板按压
        } else {
            ds_touch_present = 0;
        }
    } else {
        // ---- USB 报告 ID 0x01 ----
        if (dsReport[0] != 1 || length < 11) return;
        next.sThumbLX = ((int)dsReport[1] - 128) * 256;
        next.sThumbLY = (128 - (int)dsReport[2]) * 255;
        next.sThumbRX = ((int)dsReport[3] - 128) * 256;
        next.sThumbRY = (128 - (int)dsReport[4]) * 255;
        next.bLeftTrigger = dsReport[5];
        next.bRightTrigger = dsReport[6];
        // 完整按键映射（DualSense → XInput），这样模拟光标的触发键/鼠标键能在 PS 手柄上识别
        // byte 8: bit 0-3 = D-Pad(0-7方向,8=中间), bit 4 = Square, bit 5 = Cross, bit 6 = Circle, bit 7 = Triangle
        // byte 9: bit 0 = L1, bit 1 = R1, bit 2 = L2Btn, bit 3 = R2Btn, bit 4 = Create, bit 5 = Options, bit 6 = L3, bit 7 = R3
        BYTE b8 = dsReport[8];
        BYTE b9 = dsReport[9];
        WORD btns = 0;
        if (b8 & 0x10) btns |= XINPUT_GAMEPAD_X;              // Square → X
        if (b8 & 0x20) btns |= XINPUT_GAMEPAD_A;              // Cross → A
        if (b8 & 0x40) btns |= XINPUT_GAMEPAD_B;              // Circle → B
        if (b8 & 0x80) btns |= XINPUT_GAMEPAD_Y;              // Triangle → Y
        if (b9 & 0x01) btns |= XINPUT_GAMEPAD_LEFT_SHOULDER;  // L1 → LB
        if (b9 & 0x02) btns |= XINPUT_GAMEPAD_RIGHT_SHOULDER; // R1 → RB
        if (b9 & 0x10) btns |= XINPUT_GAMEPAD_BACK;           // Create → Back
        if (b9 & 0x20) btns |= XINPUT_GAMEPAD_START;          // Options → Start
        if (b9 & 0x40) btns |= XINPUT_GAMEPAD_LEFT_THUMB;     // L3
        if (b9 & 0x80) btns |= XINPUT_GAMEPAD_RIGHT_THUMB;    // R3
        // D-Pad（byte 8 低 4 位：0=N 1=NE 2=E 3=SE 4=S 5=SW 6=W 7=NW 8=中间）
        BYTE dpad = b8 & 0x0F;
        if (dpad == 0 || dpad == 1 || dpad == 7) btns |= XINPUT_GAMEPAD_DPAD_UP;
        if (dpad == 1 || dpad == 2 || dpad == 3) btns |= XINPUT_GAMEPAD_DPAD_RIGHT;
        if (dpad == 3 || dpad == 4 || dpad == 5) btns |= XINPUT_GAMEPAD_DPAD_DOWN;
        if (dpad == 5 || dpad == 6 || dpad == 7) btns |= XINPUT_GAMEPAD_DPAD_LEFT;
        next.wButtons = btns;

        // 触控板（完整 USB 报告 length >= 37 才有触控板数据，否则视为无触点）
        if (length >= 37) {
            // Touch 1 ID 字节：bit 7 = 0 表示有触点（ID 0-127），bit 7 = 1 表示无触点（ID 128-255）
            ds_touch_present = (dsReport[33] & 0x80) == 0;
            ds_touch_x = dsReport[34] | ((dsReport[35] & 0x0F) << 8);   // X 0-1919
            ds_touch_y = (dsReport[35] >> 4) | (dsReport[36] << 4);      // Y 0-1079
            ds_tpad_pressed = (dsReport[10] & 0x02) != 0;                // 触控板物理按下（byte 10 bit 1）
        } else {
            ds_touch_present = 0;
        }
    }

    dsGamepad = next;
    dsLastReport = GetTickCount();
}

static int ds_read(void) {
    // 失焦期间不碰 HID：游戏回前台要重建设备，此时抢着读会让它开不到句柄
    if (!g_focused) return 0;
    if (dsController == INVALID_HANDLE_VALUE) ds_find();
    if (dsController == INVALID_HANDLE_VALUE) return 0;

    for (int attempt = 0; attempt < 16; ++attempt) {
        DWORD received = 0;
        if (!dsReadPending) {
            ZeroMemory(&dsPendingRead, sizeof(dsPendingRead));
            dsPendingRead.hEvent = dsReadEvent;
            ResetEvent(dsReadEvent);
            if (ReadFile(dsController, dsReport, dsReportLength, &received, &dsPendingRead)) {
                ds_decode(received);
                continue;
            }
            if (GetLastError() != ERROR_IO_PENDING) {
                ds_close();
                return 0;
            }
            dsReadPending = TRUE;
        }
        if (GetOverlappedResult(dsController, &dsPendingRead, &received, FALSE)) {
            dsReadPending = FALSE;
            ds_decode(received);
            continue;
        }
        if (GetLastError() != ERROR_IO_INCOMPLETE) {
            ds_close();
            return 0;
        }
        break;
    }
    if (!dsLastReport || GetTickCount() - dsLastReport > 500)
        ZeroMemory(&dsGamepad, sizeof(dsGamepad));
    return 1;
}

// 返回 1 表示 DualSense 手柄有活动（按钮/扳机/摇杆超死区）
static int dual_sense_active(void) {
    if (!ds_read()) return 0;
    XINPUT_GAMEPAD* g = &dsGamepad;
    if (g->wButtons != 0) return 1;
    if (g->bLeftTrigger > 100 || g->bRightTrigger > 100) return 1;
    if (abs(g->sThumbLX) > 9800 || abs(g->sThumbLY) > 9800) return 1;
    if (abs(g->sThumbRX) > 9800 || abs(g->sThumbRY) > 9800) return 1;
    return 0;
}

// DualSense 触控板鼠标：触控板滑动 = 移动光标，触控板按压 = 左键
static void dual_sense_touchpad_mouse(void) {
    // 没接 PS 手柄：清空状态，释放可能残留的左键
    if (dsController == INVALID_HANDLE_VALUE) {
        ds_touch_present = 0;
        ds_tpad_pressed = 0;
        ds_touch_active = 0;
        if (ds_tpad_down) { mouse_click(0); ds_tpad_down = 0; }
        return;
    }

    // 触控板物理按下 → 左键（边沿检测）
    if (ds_tpad_pressed && !ds_tpad_down) {
        mouse_click(1);
        ds_tpad_down = 1;
    } else if (!ds_tpad_pressed && ds_tpad_down) {
        mouse_click(0);
        ds_tpad_down = 0;
    }

    // 触控板滑动 → 相对移动光标（按屏幕分辨率比例缩放）
    if (ds_touch_present) {
        if (ds_touch_active) {
            static int sw = 0, sh = 0;
            if (!sw) { sw = GetSystemMetrics(SM_CXSCREEN); sh = GetSystemMetrics(SM_CYSCREEN); }
            int dx = (ds_touch_x - ds_touch_last_x) * sw / 1920;
            int dy = (ds_touch_y - ds_touch_last_y) * sh / 1080;

            // 触控板灵敏度（30~300，默认 100，注册表 TouchSensitivity）
            int sens = read_reg("TouchSensitivity");
            if (sens >= 30 && sens <= 300) {
                dx = dx * sens / 100;
                dy = dy * sens / 100;
            }

            // 触控板防抖（0~12 像素，默认 0，注册表 TouchDeadzone）：
            // 两轴位移绝对值都 <= 阈值时这一帧不发移动，但照常更新参考坐标，不会越积越偏
            int deadzone = read_reg("TouchDeadzone");
            if (deadzone < 0) deadzone = 0;
            if (deadzone > 12) deadzone = 12;
            int adx = dx < 0 ? -dx : dx;
            int ady = dy < 0 ? -dy : dy;
            if (adx > deadzone || ady > deadzone) {
                INPUT input;
                memset(&input, 0, sizeof(input));
                input.type = INPUT_MOUSE;
                input.mi.dx = dx;
                input.mi.dy = dy;
                input.mi.dwFlags = MOUSEEVENTF_MOVE;
                SendInput(1, &input, sizeof(input));
            }
        }
        ds_touch_last_x = ds_touch_x;
        ds_touch_last_y = ds_touch_y;
        ds_touch_active = 1;
    } else {
        ds_touch_active = 0;  // 触点抬起，重置（下次放下重新开始）
    }
}

// ---- XInputGetState inline hook：触发键按住期间屏蔽右摇杆（游戏读不到→不转视角）----
static void* g_tramp = NULL;            // trampoline（原始 XInputGetState）
static volatile int g_view_block = 0;   // 屏蔽右摇杆标志（触发键按住期间=1）

static int g_hook_log_tick = 0;  // hook 日志节流

// hook 卸载所需信息
static unsigned char g_orig_bytes[32];  // 原始字节
static int g_hook_boundary = 0;         // hook 覆盖的字节数
static unsigned char* g_hook_target = NULL; // hook 目标地址
static HWND g_hwnd = NULL;              // 子类化的窗口
static HMODULE g_module = NULL;         // DLL 模块句柄

static unsigned long WINAPI xinput_hook(unsigned long index, XINPUT_STATE* state) {
    unsigned long ret = ((XInputGetStateFn)g_tramp)(index, state);
    if (ret == 0 && g_view_block && state) {
        if (g_cursor_stick == 1) {
            state->Gamepad.sThumbLX = 0;   // 左摇杆控制光标时屏蔽左摇杆
            state->Gamepad.sThumbLY = 0;
        } else {
            state->Gamepad.sThumbRX = 0;   // 右摇杆控制光标时屏蔽右摇杆
            state->Gamepad.sThumbRY = 0;
        }
    }
    // 低频诊断日志
    if (g_hook_log_tick++ >= 1000) {
        g_hook_log_tick = 0;
        if (g_view_block) {
            log_line("[hook] stick=%d block=%d LX=%d LY=%d RX=%d RY=%d",
                g_cursor_stick, g_view_block,
                state ? state->Gamepad.sThumbLX : -1, state ? state->Gamepad.sThumbLY : -1,
                state ? state->Gamepad.sThumbRX : -1, state ? state->Gamepad.sThumbRY : -1);
        }
    }
    return ret;
}

// 简单 x64 长度反汇编（覆盖函数序言常见指令），返回单条指令长度
static int insn_len(unsigned char* p) {
    unsigned char b = p[0];
    if (b >= 0x50 && b <= 0x57) return 1;                      // push r64
    if (b == 0x41 && p[1] >= 0x50 && p[1] <= 0x57) return 2;   // push r8-r15
    if (b == 0x48 && p[1] == 0x89) {                            // mov [rsp+disp8], r64
        if ((p[2] & 0xC7) == 0x44) return 5;
    }
    if (b == 0x48 && p[1] == 0x83 && p[2] == 0xEC) return 4;    // sub rsp, imm8
    if (b == 0x48 && (p[1] == 0x8B || p[1] == 0x89)) return 3;  // mov r64, r64
    if (b == 0x8B || b == 0x89) return 2;                       // mov r32, r32
    if (b == 0x48 && p[1] == 0x8B && (p[2] & 0xC7) == 0x05) return 7; // mov r64, [rip+disp32]
    if (b == 0xC3) return 1;                                    // ret
    return 1;                                                   // 兜底
}

// 找到从 p 开始、至少覆盖 min_len 字节的完整指令边界
static int find_boundary(unsigned char* p, int min_len) {
    int len = 0;
    while (len < min_len) len += insn_len(p + len);
    return len;
}

static int install_xinput_hook(XInputGetStateFn target) {
    if (!target) return 0;
    unsigned char* tgt = (unsigned char*)target;

    // 计算安全指令边界（至少 12 字节跳转，向上取整到完整指令）
    int boundary = find_boundary(tgt, 12);
    if (boundary < 12 || boundary > 32) return 0;

    unsigned char orig[32];
    memcpy(orig, tgt, boundary);

    // 保存 hook 信息（供卸载时恢复）
    memcpy(g_orig_bytes, orig, boundary);
    g_hook_boundary = boundary;
    g_hook_target = tgt;

    // 分配 trampoline：原始 boundary 字节 + jmp 回 tgt+boundary
    g_tramp = VirtualAlloc(NULL, 64, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
    if (!g_tramp) return 0;
    unsigned char* t = (unsigned char*)g_tramp;
    memcpy(t, orig, boundary);
    t += boundary;
    *t++ = 0x48; *t++ = 0xB8;             // mov rax, imm64
    unsigned long long back = (unsigned long long)(tgt + boundary);
    memcpy(t, &back, 8); t += 8;
    *t++ = 0xFF; *t++ = 0xE0;             // jmp rax

    // 把 g_xinput 指向 trampoline（我的调用读原始摇杆）
    g_xinput = (XInputGetStateFn)g_tramp;

    // 写 hook：mov rax, xinput_hook; jmp rax，剩余字节 nop 填充
    DWORD old;
    VirtualProtect(tgt, boundary, PAGE_EXECUTE_READWRITE, &old);
    unsigned char* p = tgt;
    *p++ = 0x48; *p++ = 0xB8;             // mov rax, imm64
    unsigned long long hook = (unsigned long long)xinput_hook;
    memcpy(p, &hook, 8); p += 8;
    *p++ = 0xFF; *p++ = 0xE0;             // jmp rax
    while (p < tgt + boundary) *p++ = 0x90;  // nop 填充
    VirtualProtect(tgt, boundary, old, &old);

    return 1;
}

// 恢复 hook（把原始字节写回）
static void unhook_xinput(void) {
    if (!g_hook_target || !g_hook_boundary) return;
    DWORD old;
    VirtualProtect(g_hook_target, g_hook_boundary, PAGE_EXECUTE_READWRITE, &old);
    memcpy(g_hook_target, g_orig_bytes, g_hook_boundary);
    VirtualProtect(g_hook_target, g_hook_boundary, old, &old);
}

// 关闭：恢复子类化，停止 poll（不卸载 DLL，避免在窗口过程调用栈里 FreeLibrary 导致崩溃）
static void shutdown_self(void) {
    log_line("[关闭] 工具箱已关闭，恢复子类化，停止 poll");
    if (g_hwnd && g_orig) {
        SetWindowLongPtrW(g_hwnd, GWLP_WNDPROC, (LONG_PTR)g_orig);
        g_orig = NULL;
        g_hwnd = NULL;
    }
    InterlockedExchange(&g_done, 1);  // 停止 poll
}

static void* find_class(const char* target, void* domain) {
    fn2s dga = (fn2s)g_table[IDX_DOMAIN_GET_ASSEMBLIES];
    fn1 agi = (fn1)g_table[IDX_ASSEMBLY_GET_IMAGE];
    fn1 igcc = (fn1)g_table[IDX_IMAGE_GET_CLASS_COUNT];
    fn2i igc = (fn2i)g_table[IDX_IMAGE_GET_CLASS];
    fn1c cgn = (fn1c)g_table[IDX_CLASS_GET_NAME];
    size_t asm_count = 0;
    void** asms = dga(domain, &asm_count);
    for (size_t a = 0; a < asm_count; a++) {
        void* img = agi(asms[a]);
        if (!img) continue;
        size_t cc = (size_t)igcc(img);
        for (size_t c = 0; c < cc; c++) {
            void* cls = igc(img, c);
            if (!cls) continue;
            const char* nm = cgn(cls);
            if (nm && !strcmp(nm, target)) return cls;
        }
    }
    return NULL;
}

static void* find_method(void* cls, const char* target) {
    fn2iter cgm = (fn2iter)g_table[IDX_CLASS_GET_METHODS];
    fn1c mgn = (fn1c)g_table[IDX_METHOD_GET_NAME];
    void* iter = NULL;
    void* m;
    while ((m = cgm(cls, &iter))) {
        const char* mn = mgn(m);
        if (mn && !strcmp(mn, target)) return m;
    }
    return NULL;
}

static int call_static_int(void* method) {
    fn_invoke invoke = (fn_invoke)g_table[IDX_RUNTIME_INVOKE];
    fn1 unbox = (fn1)g_table[IDX_OBJECT_UNBOX];
    void* exc = NULL;
    void* ret = invoke(method, NULL, NULL, &exc);
    if (exc || !ret) return -1;
    void* p = unbox(ret);
    if (!p) return -1;
    return *(int*)p;
}

static void call_static_void(void* method, int arg) {
    fn_invoke invoke = (fn_invoke)g_table[IDX_RUNTIME_INVOKE];
    void* params[1] = { &arg };
    void* exc = NULL;
    invoke(method, NULL, params, &exc);
}

static void* call_static_obj(void* method) {
    fn_invoke invoke = (fn_invoke)g_table[IDX_RUNTIME_INVOKE];
    void* exc = NULL;
    return invoke(method, NULL, NULL, &exc);
}

static int call_obj_int(void* method, void* obj) {
    fn_invoke invoke = (fn_invoke)g_table[IDX_RUNTIME_INVOKE];
    fn1 unbox = (fn1)g_table[IDX_OBJECT_UNBOX];
    void* exc = NULL;
    void* ret = invoke(method, obj, NULL, &exc);
    if (exc || !ret) return -1;
    void* p = unbox(ret);
    if (!p) return -1;
    return *(int*)p;
}

static void call_obj_void(void* method, void* obj, int arg) {
    fn_invoke invoke = (fn_invoke)g_table[IDX_RUNTIME_INVOKE];
    void* params[1] = { &arg };
    void* exc = NULL;
    invoke(method, obj, params, &exc);
}

static void init_cached(void) {
    void* domain = ((fn0)g_table[IDX_DOMAIN_GET])();
    g_cls = find_class("CsInputManagerUtil", domain);
    if (!g_cls) { log_line("[FAIL] 找不到 CsInputManagerUtil"); return; }
    g_m_getctrl = find_method(g_cls, "get_curCtrlModeType");
    g_m_change = find_method(g_cls, "ChangeControlModeByGM");
    if (!g_m_change) { log_line("[FAIL] 找不到 ChangeControlModeByGM"); return; }
    g_current_mode = g_m_getctrl ? call_static_int(g_m_getctrl) : -1;

    // 缓存 OldInput.set_multiTouchEnabled（多点触控开关）
    void* oldinput = find_class("OldInput", domain);
    if (oldinput) {
        g_m_touch_enable = find_method(oldinput, "set_multiTouchEnabled");
        log_line("[OK] OldInput.set_multiTouchEnabled: %s", g_m_touch_enable ? "已缓存" : "未找到");
    } else {
        log_line("[FAIL] 找不到 OldInput");
    }

    log_line("[OK] 反射对象已缓存，双向自动切换已启用");
    char b[128];
    _snprintf_s(b, sizeof(b), _TRUNCATE, "[信息] 当前控制模式: %d (0=触屏 1=键鼠 2=手柄)", g_current_mode);
    log_line(b);
}

// 读注册表 DWORD 值（工具箱写入）
static int read_reg(const char* name) {
    HKEY key = NULL;
    DWORD val = 0, size = sizeof(val), type = 0;
    if (RegOpenKeyExA(HKEY_CURRENT_USER, "Software\\PetitPlanetTool", 0, KEY_READ, &key) == ERROR_SUCCESS) {
        RegQueryValueExA(key, name, NULL, &type, (BYTE*)&val, &size);
        RegCloseKey(key);
    }
    return (int)val;
}

// 切到触屏模式 + 开多点触控
static void touch_mode_on(void) {
    if (g_m_change) { call_static_void(g_m_change, 0); g_current_mode = 0; }
    if (g_m_touch_enable) { call_static_void(g_m_touch_enable, 1); }
    log_line("[触屏] 已切换到触屏模式(0) + 多点触控开启");
}

// 还原键鼠 + 关多点触控
static void touch_mode_off(void) {
    if (g_m_change) { call_static_void(g_m_change, 1); g_current_mode = 1; }
    if (g_m_touch_enable) { call_static_void(g_m_touch_enable, 0); }
    log_line("[触屏] 已还原键鼠模式(1) + 多点触控关闭");
}

// ---- 手柄模拟鼠标 ----
// 按键编码：wButtons 用 XInput 原生值(0x0001-0x8000)；扳机用特殊值
#define BTN_LT 0x10000   // 左扳机（模拟量）
#define BTN_RT 0x20000   // 右扳机（模拟量）
#define BTN_R3 0x0080    // 右摇杆按下

// 判断按键是否按下（支持扳机）
// 键盘键编码：0x30000 + 虚拟键码（飞智等手柄背键映射到键盘键时用）
#define KEY_OFFSET 0x30000

static int is_button_pressed(XINPUT_GAMEPAD* g, int btn) {
    if (btn >= KEY_OFFSET) {
        // 键盘键
        return (GetAsyncKeyState(btn - KEY_OFFSET) & 0x8000) != 0;
    }
    if (btn >= 0x10000) {
        if (btn == BTN_LT) return g->bLeftTrigger > 100;
        if (btn == BTN_RT) return g->bRightTrigger > 100;
        return 0;
    }
    return (g->wButtons & btn) != 0;
}

// 触发光标的按键（按住它 + 右摇杆 = 移动光标），默认 RT
static int get_cursor_button(void) {
    int v = read_reg("CursorButton");
    return v ? v : BTN_RT;
}

// 鼠标左键的按键，默认 R3
static int get_click_button(void) {
    int v = read_reg("MouseClickButton");
    return v ? v : BTN_R3;
}

// PS5 手柄上是否屏蔽触发键模拟光标（注册表 DsNoCursor: 1=屏蔽，改用触摸板），500ms 缓存
static int ds_cursor_disabled(void) {
    static DWORD last = 0;
    static int val = 0;
    DWORD now = GetTickCount();
    if (now - last > 500) {
        last = now;
        val = read_reg("DsNoCursor") != 0;
    }
    return val;
}

static void mouse_move(int rx, int ry) {
    INPUT input;
    memset(&input, 0, sizeof(input));
    input.type = INPUT_MOUSE;
    input.mi.dx = rx / 400;    // 灵敏度：摇杆值缩放成像素
    input.mi.dy = -ry / 400;   // Y 反转（摇杆上推为负）
    input.mi.dwFlags = MOUSEEVENTF_MOVE;
    SendInput(1, &input, sizeof(input));
}

static void mouse_click(int down) {
    INPUT input;
    memset(&input, 0, sizeof(input));
    input.type = INPUT_MOUSE;
    input.mi.dwFlags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
    SendInput(1, &input, sizeof(input));
}

static void handle_wheel(XINPUT_GAMEPAD* g);
static void switch_mode(int target);

// 检测触发键是否按住（跨所有槽位 + DualSense，标准防抖：连续 3 次采样一致才切换 + 松开保持 500ms）
static int cursor_held(int cursor_btn) {
    int raw = 0;
    for (int slot = 0; slot < 4; slot++) {
        XINPUT_STATE st;
        if (g_xinput(slot, &st) != 0) continue;
        if (is_button_pressed(&st.Gamepad, cursor_btn)) { raw = 1; break; }
    }
    // DualSense（PS 手柄）不走 XInput，单独检测（dsGamepad 已由 ds_read 更新）
    if (!raw && dsController != INVALID_HANDLE_VALUE) {
        if (is_button_pressed(&dsGamepad, cursor_btn)) raw = 1;
    }

    // 标准防抖：连续 3 次采样（约 48ms）一致才更新稳定状态，滤掉背键物理抖动
    if (raw == g_cursor_stable) {
        g_cursor_debounce = 0;
    } else {
        g_cursor_debounce++;
        if (g_cursor_debounce >= 3) {
            g_cursor_stable = raw;
            g_cursor_debounce = 0;
        }
    }

    if (g_cursor_stable) {
        g_cursor_hold = GetTickCount() + 500;  // 稳定按下则刷新保持窗口
        return 1;
    }
    // 松开后 500ms 内仍视为按住
    return GetTickCount() < g_cursor_hold ? 1 : 0;
}

// 手柄模拟鼠标：按住触发键+右摇杆移动光标；按鼠标键=左键（含 DualSense PS 手柄）
static void handle_mouse_emulation(void) {
    if (!g_xinput && dsController == INVALID_HANDLE_VALUE) return;
    int cursor_btn = get_cursor_button();
    int click_btn = get_click_button();

    int held = cursor_held(cursor_btn);

    // 触发键按住期间：屏蔽右摇杆（游戏读不到→不转视角），右摇杆变成纯模拟鼠标
    g_view_block = held;

    for (int slot = 0; slot < 4; slot++) {
        XINPUT_STATE st;
        if (g_xinput(slot, &st) != 0) continue;
        XINPUT_GAMEPAD* g = &st.Gamepad;

        // 按住触发键 + 摇杆 → 移动光标（左/右摇杆可配置）
        if (held) {
            short rx, ry;
            if (g_cursor_stick == 1) { rx = g->sThumbLX; ry = g->sThumbLY; }
            else { rx = g->sThumbRX; ry = g->sThumbRY; }
            if (abs(rx) > 4000 || abs(ry) > 4000)
                mouse_move(rx, ry);
        }

        // 鼠标按下键 → 左键（边沿检测）
        int click = is_button_pressed(g, click_btn);
        if (click && !g_click_down) {
            mouse_click(1);
            g_click_down = 1;
        } else if (!click && g_click_down) {
            mouse_click(0);
            g_click_down = 0;
        }

        // 滚轮
        handle_wheel(g);
    }

    // DualSense（PS 手柄）：摇杆移光标 + 鼠标键 + 滚轮
    if (dsController != INVALID_HANDLE_VALUE) {
        XINPUT_GAMEPAD* g = &dsGamepad;
        // PS5 手柄可屏蔽「触发键 + 摇杆」模拟光标，交给触摸板处理
        int ds_cursor_off = ds_cursor_disabled();
        if (held && !ds_cursor_off) {
            short rx, ry;
            if (g_cursor_stick == 1) { rx = g->sThumbLX; ry = g->sThumbLY; }
            else { rx = g->sThumbRX; ry = g->sThumbRY; }
            if (abs(rx) > 4000 || abs(ry) > 4000)
                mouse_move(rx, ry);
        }
        int click = is_button_pressed(g, click_btn);
        if (click && !g_click_down) {
            mouse_click(1);
            g_click_down = 1;
        } else if (!click && g_click_down) {
            mouse_click(0);
            g_click_down = 0;
        }
        handle_wheel(g);
    }
}

static void mouse_wheel(int delta) {
    INPUT input;
    memset(&input, 0, sizeof(input));
    input.type = INPUT_MOUSE;
    input.mi.mouseData = delta;  // +120 向上，-120 向下
    input.mi.dwFlags = MOUSEEVENTF_WHEEL;
    SendInput(1, &input, sizeof(input));
}

// 模拟滚轮：默认左摇杆，可选方向键（注册表 WheelMode: 0=方向键 1=左摇杆）
static void handle_wheel(XINPUT_GAMEPAD* g) {
    g_wheel_tick++;
    if (g_wheel_tick < 6) return;  // 约 96ms 一次，节流
    g_wheel_tick = 0;

    int mode = read_reg("WheelMode");
    if (mode == 1) {
        // 左摇杆模式：上推=滚轮向下，下推=滚轮向上
        short ly = g->sThumbLY;
        if (ly < -12000) mouse_wheel(-120);
        else if (ly > 12000) mouse_wheel(120);
    } else {
        // 方向键模式：上键=滚轮向下，下键=滚轮向上
        if (g->wButtons & 0x0001) mouse_wheel(-120);       // 十字键上
        else if (g->wButtons & 0x0002) mouse_wheel(120);    // 十字键下
    }
}

// 检测手柄是否有输入（DualSense HID + 4 个 XInput 槽位）
static int gamepad_active(void) {
    // PS 手柄（DualSense USB）活动检测：不走 XInput，走 HID
    if (dual_sense_active()) return 1;
    if (!g_xinput) return 0;
    for (int slot = 0; slot < 4; slot++) {
        XINPUT_STATE st;
        if (g_xinput(slot, &st) != 0) continue;  // 该槽位未连接手柄
        XINPUT_GAMEPAD* g = &st.Gamepad;
        if (g->wButtons != 0) return 1;                          // 任何按钮
        if (g->bLeftTrigger > 100 || g->bRightTrigger > 100) return 1;  // 扳机
        // 摇杆超过死区（约 30%）
        if (abs(g->sThumbLX) > 9800 || abs(g->sThumbLY) > 9800) return 1;
        if (abs(g->sThumbRX) > 9800 || abs(g->sThumbRY) > 9800) return 1;
    }
    return 0;
}

// 检测键盘是否有输入（不含鼠标按键，且排除模拟鼠标配置的键盘键）
static int keymouse_active(void) {
    static const int vks[] = {
        0x57, 0x41, 0x53, 0x44,  // WASD
        0x1B, 0x0D, 0x20, 0x09,  // Esc Enter Space Tab
        0x45, 0x51, 0x46, 0x52,  // E Q F R
        0x25, 0x26, 0x27, 0x28,  // 方向键
    };
    // 模拟鼠标配置的键盘键（触发键/鼠标键若是键盘键，按它不切回键鼠）
    int cur = get_cursor_button();
    int clk = get_click_button();
    int ex1 = (cur >= KEY_OFFSET) ? cur - KEY_OFFSET : -1;
    int ex2 = (clk >= KEY_OFFSET) ? clk - KEY_OFFSET : -1;
    for (int i = 0; i < (int)(sizeof(vks) / sizeof(int)); i++) {
        if (vks[i] == ex1 || vks[i] == ex2) continue;
        if (GetAsyncKeyState(vks[i]) & 0x8000) return 1;
    }
    return 0;
}

// 切换模式（带去抖：连续确认才切）
static void switch_mode(int target) {
    if (g_current_mode == target) return;
    if (!g_m_change) return;
    call_static_void(g_m_change, target);
    g_current_mode = target;
    char b[128];
    _snprintf_s(b, sizeof(b), _TRUNCATE, "[切换] -> %s模式(%d)", target == MODE_GAMEPAD ? "手柄" : "键鼠", target);
    log_line(b);
}

// 把 InputSystem 的失焦行为改成 IgnoreFocus(2)：
// 默认行为是窗口失焦时重置并禁用 HID 设备，回到前台后设备状态不会重建，
// 表现为手柄一直不动、必须拔插一次。改成 IgnoreFocus 后设备全程不被禁用。
static void patch_background_behavior(void) {
    if (!g_m_bb_set) {
        if (g_bb_tries++ > 300) return;
        void* domain = ((fn0)g_table[IDX_DOMAIN_GET])();
        void* settings_cls = find_class("InputSettings", domain);
        void* system_cls = find_class("InputSystem", domain);
        if (!settings_cls || !system_cls) return;
        g_m_bb_get = find_method(settings_cls, "get_backgroundBehavior");
        g_m_bb_set = find_method(settings_cls, "set_backgroundBehavior");
        g_m_settings_get = find_method(system_cls, "get_settings");
        if (!g_m_bb_set || !g_m_settings_get) {
            log_line("[FAIL] InputSettings.backgroundBehavior 反射缓存失败");
            g_bb_tries = 999;
            return;
        }
        log_line("[OK] 已缓存 InputSettings.backgroundBehavior（失焦行为）");
    }
    void* settings = call_static_obj(g_m_settings_get);
    if (!settings) return;
    int old = g_m_bb_get ? call_obj_int(g_m_bb_get, settings) : -1;
    if (old == 2) return;
    call_obj_void(g_m_bb_set, settings, 2);
    int now = g_m_bb_get ? call_obj_int(g_m_bb_get, settings) : -1;
    char b[160];
    _snprintf_s(b, sizeof(b), _TRUNCATE,
        "[输入] backgroundBehavior: %d -> %d (2=IgnoreFocus，失焦不再禁用设备)",
        old, now);
    log_line(b);
}

// 切屏回来后强制游戏重新应用一次控制模式，逼它重建设备绑定
static void resync_mode(void) {
    if (!g_m_change) return;
    int actual = g_m_getctrl ? call_static_int(g_m_getctrl) : -1;
    if (actual != MODE_GAMEPAD && actual != MODE_KEYMOUSE) actual = MODE_KEYMOUSE;
    if (actual == MODE_GAMEPAD) {
        // 同值调用可能被游戏去重跳过，先切走再切回来
        call_static_void(g_m_change, MODE_KEYMOUSE);
    }
    call_static_void(g_m_change, actual);
    g_current_mode = actual;
    char b[160];
    _snprintf_s(b, sizeof(b), _TRUNCATE,
        "[恢复] 重新上报控制模式(%d)（失焦后立即重报，此时窗口可能还在后台）", actual);
    log_line(b);
}

static void poll(void) {
    if (!g_cls || !g_m_change) return;

    // 尽早关掉失焦禁用设备的行为，避免第一次切屏就把手柄弄死
    patch_background_behavior();

    // 工具箱关闭标志：恢复 hook + 子类化，卸载 DLL
    if (read_reg("Shutdown")) {
        shutdown_self();
        return;
    }

    // 控制光标的摇杆配置（0=右摇杆 1=左摇杆）
    g_cursor_stick = read_reg("CursorStick");

    // 触屏模式标志检测（从注册表读工具箱指令）
    int touch = read_reg("TouchMode");
    if (touch != g_touch_flag) {
        int prev = g_touch_flag;
        g_touch_flag = touch;
        if (touch) touch_mode_on();
        else if (prev == 1) touch_mode_off();
    }
    if (g_touch_flag == 1) return;  // 触屏模式下，跳过手柄/键盘自动切换

    // 焦点恢复后的第一帧：重新上报控制模式，让游戏重建手柄设备绑定
    if (g_resync_pending) {
        g_resync_pending = 0;
        patch_background_behavior();
        resync_mode();
    }

    // 手柄双向切换开关检测（从注册表读）
    int gamepad_on = read_reg("GamepadMode");

    if (gamepad_on) {
        int gp = gamepad_active();
        int km = keymouse_active();

        if (gp && !km) {
            switch_mode(MODE_GAMEPAD);
        } else if (km && !gp) {
            switch_mode(MODE_KEYMOUSE);
        }

        // 手柄模式下启用「手柄模拟鼠标」
        handle_mouse_emulation();

        // DualSense 触控板鼠标（触控板滑动=移动光标，触控板按压=左键）
        dual_sense_touchpad_mouse();
    }
    // 两者同时有输入时不切（避免抖动），保持当前
}

static LRESULT CALLBACK hook_proc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_ACTIVATE) {
        int active = (LOWORD(wp) != WA_INACTIVE);
        if (!active && g_focused) {
            g_focused = 0;
            ds_close();          // 失焦立刻放开 DualSense，别和游戏抢设备
            g_resync_pending = 1;
            log_line("[焦点] 窗口失焦，已释放 DualSense");
        } else if (active && !g_focused) {
            g_focused = 1;
            log_line("[焦点] 窗口回到前台");
        }
    } else if (msg == WM_SETFOCUS && !g_focused) {
        g_focused = 1;
    } else if (msg == WM_KILLFOCUS && g_focused) {
        g_focused = 0;
        ds_close();
        g_resync_pending = 1;
        log_line("[焦点] 窗口失焦，已释放 DualSense");
    }
    if (msg == WM_REFLECT && !g_done) {
        InterlockedExchange(&g_done, 1);
        log_line("===== 双向自动切换 v6 =====");
        init_cached();
        SetTimer(hwnd, TIMER_ID, POLL_INTERVAL_MS, NULL);
        log_line("===== 已启用：按手柄->手柄，按键盘->键鼠 =====");
        return 0;
    }
    if (msg == WM_TIMER && wp == TIMER_ID) {
        poll();
        return 0;
    }
    return CallWindowProcW(g_orig, hwnd, msg, wp, lp);
}

// ---- 按进程 PID 枚举主窗口（不依赖窗口标题，游戏更新后标题变了也能找到） ----
typedef struct { DWORD pid; HWND hwnd; } find_ctx;
static BOOL CALLBACK find_cb(HWND h, LPARAM lp) {
    find_ctx* ctx = (find_ctx*)lp;
    DWORD pid = 0;
    GetWindowThreadProcessId(h, &pid);
    if (pid == ctx->pid) {
        if (IsWindowVisible(h)) {
            ctx->hwnd = h;
            return FALSE;
        }
    }
    return TRUE;
}
static HWND find_window_by_pid(DWORD pid) {
    find_ctx ctx = { pid, NULL };
    EnumWindows(find_cb, (LPARAM)&ctx);
    return ctx.hwnd;
}

static DWORD WINAPI work(LPVOID param) {
    init_logpath();
    log_line("===== 双向自动切换 v6 注入 =====");

    // 记录游戏进程路径（便于确认渠道/版本是否一致）
    char exepath[MAX_PATH];
    if (GetModuleFileNameA(NULL, exepath, sizeof(exepath))) {
        char b[600];
        _snprintf_s(b, sizeof(b), _TRUNCATE, "[信息] 游戏进程: %s", exepath);
        log_line(b);
    }

    HMODULE ga = NULL;
    for (int i = 0; i < 200; i++) { ga = GetModuleHandleA("GameAssembly.dll"); if (ga) break; Sleep(500); }
    if (!ga) { log_line("[FAIL] GameAssembly.dll 未加载"); return 0; }

    char gapath[MAX_PATH];
    if (GetModuleFileNameA(ga, gapath, sizeof(gapath))) {
        char b[600];
        _snprintf_s(b, sizeof(b), _TRUNCATE, "[信息] GameAssembly: %s", gapath);
        log_line(b);
    }

    get_api_table_fn get_api = (get_api_table_fn)GetProcAddress(ga, "il2cpp_get_api_table");
    if (!get_api) { log_line("[FAIL] 找不到 il2cpp_get_api_table"); return 0; }
    get_api(g_table);

    // 加载 XInput：1_4 -> 1_3 -> 9_1_0 三级兜底
    const char* xlib = "XInput1_4.dll";
    HMODULE xi = LoadLibraryA(xlib);
    if (!xi) { xlib = "XInput1_3.dll"; xi = LoadLibraryA(xlib); }
    if (!xi) { xlib = "XInput9_1_0.dll"; xi = LoadLibraryA(xlib); }
    XInputGetStateFn raw = NULL;
    if (xi) raw = (XInputGetStateFn)GetProcAddress(xi, "XInputGetState");
    if (!raw) { log_line("[FAIL] 加载 XInput 失败"); }
    else {
        // 不装 XInput hook（实测游戏读摇杆不走 XInputGetState，屏蔽无效，还徒增反作弊风险）
        g_xinput = raw;
        char b[128];
        _snprintf_s(b, sizeof(b), _TRUNCATE, "[OK] XInput 已加载（未 hook）：%s", xlib);
        log_line(b);
        // 枚举槽位，记录哪些槽位有手柄（便于排查 G7 Pro 等占用非 0 槽的问题）
        for (int slot = 0; slot < 4; slot++) {
            XINPUT_STATE st;
            if (g_xinput(slot, &st) == 0) {
                char b[128];
                _snprintf_s(b, sizeof(b), _TRUNCATE, "[检测] 槽位 %d 有手柄连接", slot);
                log_line(b);
            }
        }
    }

    // 找游戏窗口：先按标题，失败按 PID 枚举，无限重试（窗口可能延迟创建）
    HWND hwnd = NULL;
    int retry = 0;
    while (!hwnd && !g_done) {
        hwnd = FindWindowW(NULL, L"星布谷地");
        if (!hwnd) hwnd = find_window_by_pid(GetCurrentProcessId());
        if (!hwnd) {
            if (retry % 20 == 0)  // 每 10 秒记一次，避免刷屏
                log_line("[等待] 尚未找到游戏窗口，继续重试...");
            Sleep(500);
            retry++;
        }
    }
    if (!hwnd) { log_line("[FAIL] 退出（DLL 即将卸载）"); return 0; }
    log_line("[OK] 已找到游戏窗口，准备子类化");
    g_hwnd = hwnd;
    g_orig = (WNDPROC)SetWindowLongPtrW(hwnd, GWLP_WNDPROC, (LONG_PTR)hook_proc);
    if (!g_orig) { log_line("[FAIL] 子类化窗口失败"); return 0; }

    SendMessageW(hwnd, WM_REFLECT, 0, 0);
    return 0;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID lpReserved) {
    if (ul_reason_for_call == DLL_PROCESS_ATTACH) {
        g_module = hModule;
        DisableThreadLibraryCalls(hModule);
        CreateThread(NULL, 0, work, NULL, 0, NULL);
    }
    return TRUE;
}
