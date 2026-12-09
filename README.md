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
  <img src="main.png" width="330" height="635" alt="png"/>
</p>
## 功能

| 功能 | 说明 |
|---|---|
| **FPS 解锁** | 解除 60 FPS 上限，目标帧率 30~360 可调；游戏会定期把帧率写回 60（如登录后），工具持续重写 |
| **后台降帧** | 切到后台自动降到指定帧率（10~240，默认 30），回前台恢复，省电 |
| **手柄模式** | 双向自动切换：按手柄→手柄模式，按键盘鼠标→键鼠模式 |
| **触屏模式** | 平板 / 串流场景，一键切换触屏控制 |
| **手柄模拟鼠标** | 按住 LB + 右摇杆移动光标，R3 = 左键；DualSense 触摸板滑动=移光标、按压=左键 |
| **隐藏界面** | F10 一键隐藏全部 UI，也可单独隐藏 UID / 延迟 / 导航栏 / 任务导览 / 左下按钮 |
| **自动启动 / 自动退出** | 启动工具箱自动启动游戏；游戏退出后自动关闭工具箱 |
| **零依赖** | 单文件 exe，游戏路径等配置存注册表（`HKCU\Software\PetitPlanetTool`），不在游戏目录留任何文件 |

---

## 技术原理

工具主体是 C# WinForms，注入部分是 C 写的 `gamepad_hook.dll`。

**注入**：`CreateRemoteThread + LoadLibraryW` 把随机文件名的 DLL 注入游戏进程（随机名避免旧 DLL 残留导致 `LoadLibrary` 不重载），需要管理员权限。

**FPS 解锁**：通过 IL2CPP 反射调用游戏内部接口改写 Unity 目标帧率，并每 250ms 重写以对抗游戏回写。

**手柄/触屏切换**：反射调用 `CsInputManagerUtil.ChangeControlModeByGM`（`0`=触屏、`1`=键鼠、`2`=手柄），配合 `OldInput.set_multiTouchEnabled` 控制多点触控。

**隐藏 UI**：扫 Unity 对象表快照定位 `UICamera`（把 cullingMask 写 0 全隐藏），或把 5 个 UI 部件的 Transform scale 写 0 单独隐藏。

**DualSense 手柄**：游戏读 PS 手柄不走 XInput，工具直接读 USB HID 报告（`VID 054C / PID 0CE6`），识别按键并模拟光标。触控板滑动=移光标、按压=左键，灵敏度 / 防抖可调。

---

## 快速开始

| 项 | 要求 |
|---|---|
| 系统 | Windows 10 / 11 x64 |
| 运行时 | 自带（`--self-contained` 单文件，无需装 .NET） |
| 权限 | 管理员（工具会自动提权） |
| 游戏 | 国服客户端（1.0.x，2026-12 验证） |

1. 运行 `星布谷地工具箱_vX.Y.Z.exe`
2. 首次使用点「浏览」选择游戏 `PetitPlanet.exe`（或点「启动游戏」自动定位）
3. 打开「帧率解锁」设置目标帧率，打开「手柄模式」/「触屏模式」按需启用
4. 勾选底部「启动工具箱时自动启动游戏」「游戏退出后关闭工具箱」可自动化

---

## 限制

- **DS4手柄**：DS4（PS4 手柄）、DualSense Edge 未适配不一定可用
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

一键出两个版本（先编译注入 DLL 并部署，再打包 exe）：

```
build_exe.bat
```

双击运行时是菜单，可选「两个都出」「仅自包含」「仅框架依赖」；命令行可直接指定：

```
build_exe.bat --all    :: 两个版本都出
build_exe.bat --self   :: 只出自包含版
build_exe.bat --fw     :: 只出框架依赖版
```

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
