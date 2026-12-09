# 星布谷地工具箱 · PetitPlanetTool

<p align="center">
  <img src="app.ico" width="96" height="96" alt="icon"/>
</p>

**星布谷地（PetitPlanet，PC 版）的 FPS 解锁 + 手柄/触屏模式工具**

解除 60 FPS 上限 · 手柄/键鼠双向自动切换 · 触屏模式 · DualSense 触控板模拟鼠标 · 隐藏 UI

> 一个单文件 WinForms 工具，通过 DLL 注入 + IL2CPP 反射改写游戏运行状态，不改游戏文件、不写配置到游戏目录。

---

## ⚠️ 警告

这是**非官方第三方工具**，与米哈游 / 游戏开发商无关。使用第三方工具**可能导致账号被封禁**，请自行评估风险。仅在 **国服客户端** 上验证过，国际服未经测试。

完整说明见文末 [免责声明](#免责声明)。

---

<p align="center">
  <img src="main.png" width="330" height="635" alt="主界面"/>
</p>

## 功能

| 功能 | 说明 |
|---|---|
| **FPS 解锁** | 解除 60 FPS 上限，目标帧率 30~360 可调；游戏会定期把帧率写回 60（如登录后），工具持续重写 |
| **后台降帧** | 切到后台自动降到指定帧率（10~240，默认 30），回前台恢复，省电 |
| **手柄模式** | 双向自动切换：按手柄→手柄模式，按键盘鼠标→键鼠模式 |
| **触屏模式** | 平板 / 串流场景，一键切换触屏控制 |
| **手柄模拟鼠标** | 按住触发键 + 摇杆移动光标，R3 = 左键；映射的键位、摇杆、滚轮方向都可在「模拟光标映射」窗口里改，也能一键重置 |
| **DualSense 触控板** | 触摸板滑动=移光标、按压=左键，灵敏度与防抖可调；也可关掉「按键模拟光标」只留触摸板。蓝牙连接需要勾「蓝牙增强模式」才会切到带触控的报告，进游戏后再勾，不用重连 |
| **隐藏界面** | F10 一键隐藏全部 UI，也可单独隐藏 UID / 延迟 / 导航栏 / 任务导览 / 左下按钮 |
| **运行日志** | 独立日志窗口，实时读取注入 DLL 写的日志；默认不打开，可暂停滚动、清空、直达日志文件所在目录 |
| **自动启动 / 自动退出** | 启动工具箱自动启动游戏；游戏退出后自动关闭工具箱 |
| **零依赖** | 单文件 exe，游戏路径等配置存注册表（`HKCU\Software\PetitPlanetTool`），不在游戏目录留任何文件 |

---

## ❗ 已知问题：PS 手柄要「不失焦」或「重新插拔」

游戏在窗口失焦时会主动禁用输入设备。工具检测到 PS 手柄在线后，会把 Unity 的 `InputSettings.backgroundBehavior` 改成 `2`（IgnoreFocus），让失焦不再禁用设备 —— 这个补丁只给 PS 手柄打，PS 不在场时会把它回滚成游戏原值，Xbox 全程用游戏原始行为（实测 Xbox 只有启动时需要重连，切屏不受影响）。

这个现象不是工具的 bug：游戏的官方手柄模式还没开放（计划在后续版本加入）。官方为了绕开「部分玩家接上手柄后键盘输入出问题」的反馈，暂时把手柄输入屏蔽掉了，失焦禁用和「启动后要重连一次」都是这层屏蔽的表现。

但注入只能发生在游戏已经在跑之后，**游戏加载那段时间**窗口如果一直没拿到焦点，设备可能已经被禁用、整局没反应。日志里 `[输入] backgroundBehavior: N -> 2` 这行出现，说明补丁生效了。

手柄没反应时，按下面任一方式处理：

1. **启动时窗口别失焦**：启动游戏后留在游戏窗口，等角色能动了再切走焦点；
2. **进游戏后重新插拔一次手柄**：USB 拔下重插；蓝牙则是断开再连一次，让设备重新上报。
3. **蓝牙增强模式（触控板）先别开，进游戏后再勾**：

   | 场景 | 结果 |
   | --- | --- |
   | 先不勾 → 启动游戏 → 等角色能动 → 再勾 | 触控板立刻可用，**不用重连** |
   | 启动前就勾上 | 加载阶段报告格式对不上，得按第 2 条重连一次 |
   | 有线连接 | USB 报告自带触控，没有「增强模式」可切；失灵只可能是设备被禁用，按第 2 条拔插 |

Xbox 手柄（有线或蓝牙）只有「启动时需要重连一次」这一种表现，之后切屏不受影响，所以工具不给它打这个补丁，它全程走游戏原始行为。日志窗口里 `[焦点]` / `[恢复]` 开头的行可以看出工具有没有正确接管失焦事件。

---

## 技术原理

工具主体是 C# WinForms，注入部分是 C 写的 `gamepad_hook.dll`。

**注入**：`CreateRemoteThread + LoadLibraryW` 把随机文件名的 DLL 注入游戏进程（随机名避免旧 DLL 残留导致 `LoadLibrary` 不重载），需要管理员权限。DLL 释放到 `%TEMP%\PetitPlanetTool_gamepad_<8位随机>.dll`，工具箱启动时、启动游戏前、游戏退出后都会清理旧副本，只留当前这一份。

**FPS 解锁**：通过 IL2CPP 反射调用游戏内部接口改写 Unity 目标帧率，并每 250ms 重写以对抗游戏回写。

**手柄/触屏切换**：反射调用 `CsInputManagerUtil.ChangeControlModeByGM`（`0`=触屏、`1`=键鼠、`2`=手柄），配合 `OldInput.set_multiTouchEnabled` 控制多点触控。

**焦点处理**：检测到 PS 手柄在线时反射把 Unity `InputSettings.backgroundBehavior` 写 2（IgnoreFocus），失焦不再禁用设备；PS 拔掉后回滚成游戏原值，Xbox 全程走游戏原始行为；窗口失焦时释放 DualSense 设备并重报一次控制模式，回焦时按游戏实际模式再报一次，避免模式串台。

**隐藏 UI**：扫 Unity 对象表快照定位 `UICamera`（把 cullingMask 写 0 全隐藏），或把 5 个 UI 部件的 Transform scale 写 0 单独隐藏。

**DualSense 手柄**：游戏读 PS 手柄不走 XInput，工具直接读 HID 报告。USB 接口路径是 `VID_054C&PID_0CE6`；蓝牙走 BTHENUM，接口路径形如 `{00001124-...}_VID&0002054C_PID&0CE6`（VID 带 `0002` 前缀、`_PID&` 写在后面），实测蓝牙 PID 仍是 `0CE6`。USB 下报告本身就带触控，没有可切的东西，两种连接共用一套解析。蓝牙默认只上报普通报告（id `0x01`），触控板数据不在标准位置，需要勾「蓝牙增强模式」：DLL 检测到开关后重开一次句柄拿写权限，发一个 `0x31` 输出报告把设备切到增强报告（id `0x31`，78 字节，带序列号与 CRC），之后触控板滑动=移光标、按压=左键，灵敏度 / 防抖可调。

**日志**：注入 DLL 逐行追加写 `%TEMP%\PetitPlanetTool_gamepad.log`，工具箱只显示自己启动之后的内容，不覆盖历史。

---

## 快速开始

| 项 | 要求 |
|---|---|
| 系统 | Windows 10 / 11 x64 |
| 运行时 | 自带（单文件，无需装 .NET） |
| 权限 | 管理员（工具会自动提权） |
| 游戏 | 国服客户端（1.0.x，2026-12 验证） |

1. 运行 `星布谷地工具箱_vX.Y.Z.exe`（版本号显示在标题栏）
2. 首次使用点「浏览」选择游戏 `PetitPlanet.exe`（或点「启动游戏」自动定位）
3. 打开「帧率解锁」设置目标帧率，打开「手柄模式」/「触屏模式」按需启用
4. 手柄按键不合手就点「模拟光标映射」改键位，改乱了点「重置」
5. 出问题点「运行日志」看注入 DLL 的实时输出，配合「打开日志位置」取文件
6. 勾选底部「启动工具箱时自动启动游戏」「游戏退出后关闭工具箱」可自动化
7. 蓝牙连 PS5 手柄要用触控板：先按上面流程把游戏跑起来，再勾「蓝牙增强模式」——此时切报告不用重连；反过来先勾再启动游戏的话，多半还得断连重连一次

---

## 配置

全部存在 `HKCU\Software\PetitPlanetTool`，删除这个键即可恢复默认：

| 键 | 含义 |
|---|---|
| `GamePath` | 游戏 exe 路径 |
| `FpsEnabled` / `TargetFps` | 帧率解锁开关 / 目标帧率（30~360） |
| `BackgroundFpsEnabled` / `BackgroundFps` | 后台降帧开关 / 后台帧率（10~240） |
| `GamepadMode` / `TouchMode` | 手柄模式 / 触屏模式开关 |
| `AutoStartGame` / `AutoExitWithGame` | 自动启动游戏 / 游戏退出后自动关闭工具箱 |
| `InputDebug` | 打印 `[输入] 手柄活动=x 键盘活动=y` 诊断日志，默认 0（关闭） |
| `CursorButton` / `MouseClickButton` | 模拟光标的触发键 / 左键键位 |
| `CursorStick` / `WheelMode` | 光标摇杆 / 滚轮映射方式 |
| `DsNoCursor` | PS 手柄上屏蔽按键模拟光标（改用触摸板） |
| `DsEnhanced` | 蓝牙增强模式开关，默认 0；工具箱启动时强制重置为 0，只有本次运行里勾上才生效 |
| `CursorBlockView` | 光标模式下屏蔽视角摇杆 |
| `TouchSensitivity` / `TouchDeadzone` | 触摸板灵敏度 / 死区 |

---

## 限制

- **PS 手柄需注意失焦时机**：见上文 [已知问题](#-已知问题ps-手柄要不失焦或重新插拔)
- **DS4 / DualSense Edge 未适配**：不保证可用
- **游戏振动是假的**：`isRumbling` 标志恒 1 但电机速度恒 0，振动核心类被 IL2CPP 剥离，未接管手动振动
- **IL2CPP API 索引 / 偏移随版本变**：游戏大版本更新后可能需要重新核对
- **仅国服验证**：国际服未测试
- 非官方工具，不保证未来版本仍安全或可用

---

## 免责声明

**使用前请阅读本节。**

- 这是**非官方第三方工具**，与米哈游 / HoYoverse 及游戏开发商**无任何关联、未被认可或授权**。
- 使用本工具或任何第三方插件**可能导致账号被封禁或其他处罚**，请自行承担风险，并自行遵守游戏服务条款。
- 仅在**国服客户端**上验证，国际服未测试，可能不工作或被判定不同。
- 本工具向运行中的游戏进程注入 DLL 并改写内存状态，不修改游戏文件、存档或网络流量；但这不保证未来版本仍有效或不被检测。
- 作者不对使用本工具产生的任何直接或间接后果负责。

---

## 编译

`build_exe.bat` 会先编译注入 DLL 并部署到仓库根目录，再打包 exe。

```
build_exe.bat          :: 不带参数就是测试版，等同 --test
build_exe.bat --menu   :: 交互菜单，可选「测试版」「发布版」「两个都出」等
```

也可以直接用参数指定：

```
build_exe.bat --test   :: 测试用，只出框架依赖版（体积小、编得快）
build_exe.bat --pack   :: 发布用，只出自包含版（免装 .NET）
build_exe.bat --all    :: 两个版本都出
build_exe.bat --self   :: 只出自包含版
build_exe.bat --fw     :: 只出框架依赖版
```

平时调试用 `--test`，自己机器装了 .NET 10 Desktop Runtime 就能直接跑，省掉几十 MB 的自包含打包时间；要发给别人时用 `--pack`。

版本号默认取 `PetitPlanetTool.csproj` 里的 `<Version>`，显示在标题栏和「关于」窗口；打包时临时指定：

```
build_exe.bat --all -v 2.6.0
```

产物：

| 文件 | 体积 | 运行要求 |
| --- | --- | --- |
| `publish\self-contained\PetitPlanetTool_without-net.exe` | 约 49 MB | 免安装 .NET，直接双击 |
| `publish\framework\PetitPlanetTool_with-net.exe` | 约 500 KB | 需装 .NET 10 Desktop Runtime |

**手动编译**

C# 主程序（自包含单文件）：

```
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:AssemblyName=PetitPlanetTool_without-net -o publish\self-contained
```

C# 主程序（框架依赖单文件，注意不能加 `EnableCompressionInSingleFile`，否则报 NETSDK1176）：

```
dotnet publish -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true -p:AssemblyName=PetitPlanetTool_with-net \
  -o publish\framework
```

**注入 DLL**（需 VS BuildTools，脚本会自动查找 vcvars64.bat，不绑定 VS 版本）：

```
native\build.bat --deploy
```

不带参数时只编译到 `native\gamepad_hook_v6.dll`；加 `--deploy` 会先备份旧的根目录 `gamepad_hook.dll` 到 `backups\`，再覆盖它。根目录那份会被主程序作为嵌入资源打包（`PetitPlanetTool.csproj` 里 `EmbeddedResource`），所以要发布 exe 必须先 `--deploy`。

---

## Credits & License

- 思路参考 [genshin-fps-unlock](https://github.com/34736384/genshin-fps-unlock)（MIT）及社区同类工具
- 图标取自游戏可执行文件，属米哈游美术资产，不在 MIT 许可范围内；重新分发请自行替换 `app.ico`
- 本项目以 [MIT License](LICENSE) 开源
