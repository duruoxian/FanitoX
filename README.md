# Fanito for Windows

> **本项目是 [Fanito](https://github.com/Seaony/Fanito) 的 Windows 版本，基于 Mac 版重构。**
> Fanito 是 [Seaony](https://github.com/Seaony)（Mameya）为 macOS 编写的菜单栏风扇调速与温度监控工具，以 [GPL-3.0](https://github.com/Seaony/Fanito/blob/master/LICENSE) 发布（官网：<https://fanito.mameya.app/>）。
> 本项目沿用它的功能、交互与视觉设计，用 C# / WPF 在 Windows 上重新实现，许可证与原项目一致。
> 这是非官方作品，与原作者无关，也未获其背书。

*English: Fanito for Windows is an unofficial Windows reimplementation of [Fanito](https://github.com/Seaony/Fanito) for macOS by Seaony. It follows the original's features and design, was written from scratch in C# / WPF, and is released under the same GPL-3.0 license.*

| 面板 | 设置 · 风扇曲线 |
| --- | --- |
| <img src="docs/panel.png" alt="面板" width="360"> | <img src="docs/settings-fans.png" alt="风扇曲线设置" width="440"> |

*截图由程序内置的演示数据渲染（`Fanito.exe --demo --render-dir=<目录>`）。*

<details>
<summary>深色主题</summary>

| 面板 | 设置 · 风扇曲线 |
| --- | --- |
| <img src="docs/panel-dark.png" alt="深色面板" width="360"> | <img src="docs/settings-fans-dark.png" alt="深色设置" width="440"> |

</details>

<details>
<summary>屏幕较矮时的两栏布局</summary>

<img src="docs/panel-two-columns.png" alt="两栏面板" width="440">

屏幕放不下单栏时，面板会变宽：左边是温度图、风扇转速条和应用列表，右边是风扇和系统区块。

</details>

## 和原项目的关系

| | Fanito（原项目） | Fanito for Windows（本项目） |
| --- | --- | --- |
| 平台 | macOS 15+，Apple silicon / Intel | Windows 10 / 11 x64 |
| 技术 | Swift、AppKit、SwiftUI | C#、.NET 10、WPF |
| 常驻位置 | 菜单栏读数 | 任务栏通知区域（托盘）读数 |
| 传感器 | SMC | LibreHardwareMonitor、HP BIOS WMI |
| 代码 | — | 没有复制原项目的代码或资源，图标是另画的 |

对齐的是原项目公开说明的功能与行为：菜单栏读数、温度与风扇历史、三种可编辑的温度曲线加手动模式、定时交还系统、六个系统区块、超限提醒、数据只留在本机。

## 功能

- **托盘读数**：图标直接显示芯片温度 / 风扇转速 / 整机功耗 / CPU / 内存 / 网速，颜色跟随任务栏深浅色。
- **面板**（左键点托盘图标）：风扇模式（自动 / 安静 / 均衡 / 强冷 / 手动）、CPU·GPU·SSD·电池温度历史（10 分钟 / 30 分钟 / 1 小时，悬停看当时的读数）、风扇转速历史、每个风扇的转速条与目标标记、手动滑块、CPU / 内存 / GPU / 网络 / 存储 / 电源六个区块、占用 CPU 最多的应用。屏幕不够高时面板会自己调整布局：先收紧，再不够就变两栏，而不是直接出滚动条。
- **风扇曲线**：安静 / 均衡 / 强冷三条曲线可拖拽编辑，按芯片温度（CPU 与 GPU 取较高者）调速；手动模式可设 15 / 30 / 60 分钟后交还系统。
- **提醒**：CPU 温度、CPU 占用、内存占用、系统盘占用连续 30 秒超限才通知，可选声音与每 5 分钟重复。
- **常规**：主题（跟随系统 / 浅 / 深）、刷新间隔 0.3–5 秒、摄氏 / 华氏、登录时自动启动。
- 数据只存在本机 `%LOCALAPPDATA%\Fanito\`（设置、最近一小时历史、日志）。

## 下载与运行

到 [Releases](../../releases) 下载 `Fanito-<版本>-win-x64.zip`，解压后运行 `Fanito.exe`。自带 .NET 运行时，不需要另装。

- 读 CPU 温度 / 功耗需要传感器内核驱动，控制风扇需要 HP 的 BIOS 接口，两者都要**管理员权限**，程序启动时会自己申请（一次 UAC）。普通权限也能运行，只是没有这些读数。
- 驱动不用另装：CPU 传感器走 LibreHardwareMonitor 自带的便携驱动（HAWK），在开着内核隔离「内存完整性」的机器上也能加载。
- 程序已经在运行时再点一次快捷方式，只会唤出面板，不会再弹 UAC。
- 程序没有数字签名，第一次运行 SmartScreen 会拦一下：「更多信息」→「仍要运行」。
- 新装的托盘图标默认收在任务栏右侧的「^」里，可以拖到常驻区。
- 面板比屏幕的可用高度还高时（比如顶部多了一条提示），会先把温度图、风扇转速条和应用列表收紧一些，还不够就改成左右两栏；只有屏幕特别矮时才会出现一条跟随深浅色主题的细滚动条。

命令行参数：

| 参数 | 作用 |
| --- | --- |
| （无） | 启动；已在运行时弹出面板 |
| `--panel` | 启动后直接打开面板 |
| `--settings` / `--tab=N` | 打开设置 / 指定标签页（0 常规 1 托盘 2 风扇 3 提醒） |
| `--mode=auto\|quiet\|balanced\|strong\|manual` | 启动时进入指定风扇模式（仅在风扇可调时有作用） |
| `--exit` | 让正在运行的实例退出 |
| `--demo` | 演示数据，不需要管理员，用来看界面 |
| `--no-elevate` | 真实数据，但不申请管理员权限 |
| `--render-dir=<目录>` | 用演示数据渲染 README 截图后退出 |
| `--tray-png=<路径>` | 导出托盘图标的渲染结果后退出 |

## 风扇是怎么控的

- **通用路径**：LibreHardwareMonitor 能驱动的主板（台式机常见），通过它的 `IControl` 调速。
- **HP 笔记本**：Victus / Omen 的风扇由 EC 固件管理，通用路径看不到。程序改走 HP 自己的 BIOS WMI 信箱（`root\wmi` 的 `hpqBIntM`），也就是 Omen Gaming Hub 用的同一套接口。命令编号和数据格式以 Linux 内核驱动 [hp-wmi.c](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/hp/hp-wmi.c) 为准：

| 命令 | 作用 | 备注 |
| --- | --- | --- |
| `0x2D` | 读两个风扇的转速（单位 100 rpm） | 只读 |
| `0x2F` | 读固件自带的风扇曲线表，得到档位上下限 | 只读 |
| `0x28` | 读系统设计数据，判断是否支持软件控风扇 | 只读 |
| `0x10` → `0x27 {0}` → `0x2E {cpu, gpu}` | 进入「用户定义」风扇状态并写入两路档位（0 = 交还固件） | 只用于进入和交还 |
| `0x2E {cpu, gpu}` | 状态归程序时改档位 | 单发即可，约 2–4 秒生效 |
| `0x10` + `0x2E` | 续期 | 固件 120 秒后自动收回状态 |

安全规则：

- HP 写入路径只在已有机主验证记录的主板 `8BBE`（Victus 16-r0xxx）上启用，其他机型只读。
- 手动 / 曲线档位最低不低于 18（约 1800 rpm），0 只用于交还固件。
- 任何模式下芯片温度 ≥ 95° 强制最高档。
- 非自动模式每 60 秒续期一次，不让固件超时收回；程序回读实际转速，发现低于目标并且在下降就重新进入。切回自动、退出程序、关机时都会把风扇交还固件。
- 完整序列只在进入时发一次：实测两次完整序列隔几秒连发，有一次让固件直接收回了状态。
- Omen Gaming Hub 也在运行时默认照常控制并在面板上提示；两者互相覆盖的话，可在「设置 → 风扇」打开「检测到 Omen Gaming Hub 时不控制风扇」。

## 当前状态

v0.1.2，预览版。个人项目，只在一台 HP Victus 16-r0xxx（i7-13620H / RTX 4060，Windows 11，开着内核隔离「内存完整性」）上测过。

已实机验证（2026-12-19）：

- CPU 温度（Package 与各核）、频率、功耗，SSD 温度，电池；风扇转速读取
- HP 风扇写入：逐条命令验证了进入、单发改档、续期、交还；「强冷」模式下超过固件 120 秒时限仍然保持；退出时交还固件
- 面板、设置各标签页、托盘图标渲染（浅色与深色），以及不需要管理员权限的读数
- 已在运行时再次启动直接唤出面板；普通权限的 `--exit` 能让管理员实例退出并交还风扇
- 面板比屏幕高时自动收紧、窗口四角圆角（本机 2560×1440、150% 缩放，顶部带提示时选的是收紧档）

尚未验证：

- 两栏布局和细滚动条在真实矮屏上的样子：只做了离屏渲染核对（浅色与深色），没有在那么矮的屏幕上实机看过
- 超限提醒的通知、登录时自动启动的计划任务
- 台式机主板（LibreHardwareMonitor 通用路径）的风扇读取与调速
- 其他机型的 CPU 温度

### 适用范围

| 功能 | 适用范围 |
| --- | --- |
| 界面、托盘、设置、主题 | 所有 Windows 10 / 11 x64 电脑 |
| CPU 占用、内存、网速、磁盘空间、电池、应用占用 | 所有电脑，不需要管理员 |
| CPU 温度、功耗、频率 | 大部分 Intel / AMD，需要管理员 |
| GPU 温度、功耗 | NVIDIA / AMD / Intel 显卡；笔记本独显休眠时读不到 |
| SSD 温度 | 大部分 NVMe / SATA，需要管理员 |
| 风扇转速读取和调速 | 台式机主板（风扇接在主板上且芯片被传感器库支持），或 HP Victus / Omen 笔记本（写入仅 `8BBE`） |
| 其他品牌笔记本的风扇 | 读不到也调不了，只能监控 |

没有 x86 和 ARM 版本。

## 已知问题

- 便携驱动（HAWK）的服务在进程退出后保持运行，而传感器库拒绝在它活动时打开，所以程序启动时会先停掉残留的服务。如果另一个程序（比如 LibreHardwareMonitor）正占着同一个驱动，CPU 温度会读不到。
- 传感器库用的是预发布版 `LibreHardwareMonitorLib 0.9.7-pre795`：稳定版 0.9.6 只支持需要单独安装的 PawnIO 驱动，预发布版才带免安装的 HAWK。
- 深色主题下面板和卡片会跟着变，设置窗口里的下拉框、按钮、输入框仍是系统的浅色样式。
- 独显空闲休眠后整块 GPU 会从传感器列表里消失，面板显示「独显休眠中，无读数」，有负载后自动回来。
- 没有自动更新。

## 开发

需要 .NET 10 SDK（`dotnet` 在 PATH 里，便携版设置 `DOTNET_ROOT`）和 PowerShell 7。

```powershell
dotnet build src\Fanito\Fanito.csproj -c Release      # 程序
dotnet build tools\Probe\Probe.csproj -c Release      # 传感器探测
pwsh -File scripts\install.ps1                        # 发布、安装到当前用户、建快捷方式
pwsh -File scripts\uninstall.ps1                      # 卸载（-KeepData 保留设置和历史）
pwsh -File scripts\package.ps1                        # 打 Release 用的 zip
```

- 开发构建不带运行时：运行前设置 `DOTNET_ROOT`，或用 `dotnet src\Fanito\bin\Release\net10.0-windows\Fanito.dll`。
- `Fanito.exe --demo --panel`：不提权直接看界面。
- 传感器探测：`pwsh -File tools\Probe\elevate.ps1 -DotNetRoot <SDK 目录>`（弹一次 UAC，只读，不写任何硬件），输出在 `tools\Probe\probe-out.txt`。
- 提权联调：`pwsh -File scripts\elevated-check.ps1 -DotNetRoot <SDK 目录>`，一次 UAC 里先跑探测，再启动已安装的程序；加 `-FanTest` 改跑风扇写入自检（写两档中等转速、读回、交还）。
- 图标：`pwsh -File tools\make-icon.ps1`，扇叶轮廓和代码里的 `FanGlyph.BladeData` 保持一致。
- 编译日志可读化：`python scripts\show-build.py <日志>`（dotnet 在中文控制台输出 GBK）。

目录结构：

```
src/Fanito/Core    传感器与控制：LhmReader、HpBios、FanControls、FanController、
                   SystemMonitor、MonitorService、HistoryStore、AlertEngine、Settings
src/Fanito/UI      界面：PanelWindow、SettingsWindow、TrayIcon、Controls/（自绘图表与曲线编辑器）
tools/             传感器探测、图标生成、截图辅助
scripts/           安装、卸载、打包、提权联调
```

## 许可证与致谢

- 本项目以 [GNU GPL v3](LICENSE) 发布，与原项目一致。Fanito 的名称、设计与原作品归 Seaony 所有。
- 传感器：[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)（MPL-2.0）；硬件访问驱动 [BlackSharp.Driver / HAWK](https://github.com/Blacktempel/BlackSharp.Driver)（MPL-2.0）。
- HP BIOS WMI 信箱的命令格式与写入顺序参考了 Linux 内核驱动 `hp-wmi.c`、[OmenSuperHub](https://github.com/breadeding/OmenSuperHub) 与 [OmenMon](https://github.com/OmenMon/OmenMon)，没有复制它们的代码。
