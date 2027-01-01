# FanitoX

Windows / Linux 上的风扇调速与温度监控（程序名沿用 **Fanito**）：托盘常驻，默认用精简面板看实时温度、占用和风扇，可切换横条或带历史曲线的详细面板。

> macOS 应用 [Fanito](https://github.com/Seaony/Fanito)（作者 [Seaony](https://github.com/Seaony)，GPL-3.0）的重写版本。
> 本项目沿用原版的功能与视觉设计，Windows 用 C# / WPF，Linux 用 C# / Avalonia，均基于 .NET 10 重新实现。非官方作品，与原作者无关，也未获其背书。

[![license](https://img.shields.io/badge/license-GPL--3.0-blue.svg)](LICENSE)
[![platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20Linux-lightgrey.svg)](#下载)
[![release](https://img.shields.io/github/v/release/duruoxian/FanitoX?label=release)](https://github.com/duruoxian/FanitoX/releases/latest)

*English: FanitoX is an unofficial Windows / Linux reimplementation of [Fanito](https://github.com/Seaony/Fanito) for macOS; the app itself is still called Fanito. Both builds are self-contained and released under GPL-3.0.*

## 下载

两个平台共用同一个 Release：[**Releases → latest**](https://github.com/duruoxian/FanitoX/releases/latest)

| 平台 | 安装包 | 怎么装 |
| --- | --- | --- |
| Windows 10 / 11 x64 | [`Fanito-0.2.3-win-x64.zip`](https://github.com/duruoxian/FanitoX/releases/latest) | 解压，运行 `Fanito.exe`，自带运行时 |
| Linux x64 | [`Fanito-0.2.3-linux-x64.tar.gz`](https://github.com/duruoxian/FanitoX/releases/latest) | 解压，`./install.sh`，自带运行时 |

<details>
<summary>Windows 首次运行</summary>

- 读 CPU 温度 / 功耗和控制风扇需要管理员权限，启动时弹一次 UAC；普通权限也能看 CPU、内存、网速、磁盘和电池。
- 没有数字签名，SmartScreen 会拦一下：「更多信息」→「仍要运行」。
- HP 风扇写入只在主板 `8BBE`（Victus 16-r0xxx）启用，其他机型只读。固件上限低于 18 档时禁用 HP 写入。
- 自动模式由固件管理。应用接管时，芯片温度达到 95 °C、温度失联或样本过期会请求最高档，连续两帧有效降温后恢复。硬件拒写时无法保证实际转速，请检查提示和转速读数。
- Linux 的 PWM 手动档联动所有可控风扇，下限沿用安静档 30%，未验证为各机型的最低安全转速。只有 platform_profile 时只切换固件支持的预设，转速仍由固件决定。
- 设置、历史、日志在 `%LOCALAPPDATA%\Fanito\`。

</details>

## 截图

当前开发分支提供三种展示样式。精简和横条只更新当前读数，跳过曲线和进程行更新；详细面板首次打开时才创建图表和详细控件，后续切换复用。历史记录、保护和提醒仍持续采样。设置中可选托盘附近、四角或记住拖动位置；拖动面板顶部会自动记住位置。开启「保持显示」后失去焦点仍显示，按 Esc 隐藏。快捷菜单可切换样式和复制当前读数；Windows 还可从快捷菜单切换风扇模式，Linux 在详细面板切换档位，设置页可接管或交回控制。错误与保护提示也会保留在小面板中。Linux 的原生 Wayland 窗口位置仍由合成器决定，四角与记忆位置可能不生效。

| Windows 精简 | Windows 深色横条 | Linux 精简 |
| --- | --- | --- |
| <img src="docs/panel-compact.png" alt="Windows 精简面板，演示数据" width="320"> | <img src="docs/panel-strip-dark.png" alt="Windows 深色横条，演示数据" width="440"> | <img src="docs/panel-linux-compact.png" alt="Linux 精简面板，演示数据" width="320"> |

两个平台用同一套面板设计，图都是内置演示数据的离屏渲染结果；数值是演示数据、不是真机传感器读数。

Windows 版：`Fanito.exe --demo --render-dir=<目录>`。渲染输出直接包含 `panel-two-columns.png`，它就是两栏档（`Layouts[3]`，即 `panel-layout3.png` 那一档）的渲染结果，文件名与下表引用一致，不需要再手工改名。

| Windows 面板 | Windows 深色 | Windows 两栏 |
| --- | --- | --- |
| <img src="docs/panel.png" alt="Windows 面板" width="340"> | <img src="docs/panel-dark.png" alt="Windows 深色面板" width="340"> | <img src="docs/panel-two-columns.png" alt="Windows 两栏面板" width="470"> |

| Windows 布局 1（更矮） | Windows 布局 2（最紧凑） | Windows 矮屏滚动 |
| --- | --- | --- |
| <img src="docs/panel-layout1.png" alt="Windows 布局 1" width="340"> | <img src="docs/panel-layout2.png" alt="Windows 布局 2" width="340"> | <img src="docs/panel-scroll.png" alt="Windows 矮屏滚动" width="470"> |

| Windows 矮屏滚动（深色） | Windows 设置（浅色） | Windows 设置（深色） |
| --- | --- | --- |
| <img src="docs/panel-scroll-dark.png" alt="Windows 深色矮屏滚动" width="340"> | <img src="docs/settings-general.png" alt="Windows 设置浅色" width="340"> | <img src="docs/settings-fans-dark.png" alt="Windows 设置深色" width="340"> |

Linux 版：`fanito --demo --render-dir=<目录>`（Avalonia Headless + Skia，不开窗口）。文件名与 Windows 同一套规则，在 Windows 的名字里插 `-linux`（深色仍是 `-dark` 后缀）：

| Linux 面板 | Linux 深色 | Linux 两栏 |
| --- | --- | --- |
| <img src="docs/panel-linux.png" alt="Linux 面板" width="340"> | <img src="docs/panel-linux-dark.png" alt="Linux 深色面板" width="340"> | <img src="docs/panel-linux-two-columns.png" alt="Linux 两栏面板" width="470"> |

| Linux 布局 1（更矮） | Linux 布局 2（最紧凑） | Linux 矮屏滚动 |
| --- | --- | --- |
| <img src="docs/panel-linux-layout1.png" alt="Linux 布局 1" width="340"> | <img src="docs/panel-linux-layout2.png" alt="Linux 布局 2" width="340"> | <img src="docs/panel-linux-scroll.png" alt="Linux 矮屏滚动" width="470"> |

| Linux 矮屏滚动（深色） | Linux 设置（浅色） | Linux 设置（深色） |
| --- | --- | --- |
| <img src="docs/panel-linux-scroll-dark.png" alt="Linux 深色矮屏滚动" width="340"> | <img src="docs/settings-linux.png" alt="Linux 设置浅色" width="340"> | <img src="docs/settings-linux-dark.png" alt="Linux 设置深色" width="340"> |

*0.2.2 起 Linux 主窗口是真实的 `PanelWindow`（内容为 `PanelView`），不是骨架占位；上面这些图是同一份 UI 代码的离屏渲染结果，Avalonia 的 headless 渲染在 Windows 上也能跑，真实桌面会话（X11 / Wayland）下的界面仍没在笔记本上核对过（见「状态」）。*

## 功能

两端完成度不同，分开列（Linux 的缺口与验证范围见「状态」）：

| 功能 | Windows | Linux 0.2.3 |
| --- | --- | --- |
| 温度：CPU（Package 与各核）、GPU、SSD、电池的实时读数 | 已实现 | 已实现（hwmon / procfs / RAPL / power_supply） |
| 温度历史 10 / 30 / 60 分钟，悬停看当时数值 | 已实现 | 已接线（历史写 `$XDG_STATE_HOME/fanito/thermal-history.json`，默认 30 分钟） |
| 风扇转速与转速历史 | 已实现（LibreHardwareMonitor 与 HP BIOS WMI） | 转速读取已实现（hwmon）；风扇历史按每路 rpm 画，刻度与悬停都用 rpm |
| 风扇目标标记 | 已实现 | 未实现（面板只显示转速与百分比） |
| 档位：自动 / 安静 / 均衡 / 强冷 / 手动 | 已实现 | 已实现（固定预设及联动手动档） |
| 手动模式 15 / 30 / 60 分钟后交还系统 | 已实现 | 未实现 |
| 曲线编辑（安静 / 均衡 / 强冷，按 CPU 与 GPU 中较高的温度调速） | 已实现 | 未实现（只有曲线数据模型，没有编辑界面） |
| Top 进程（按名字聚合 CPU 占用） | 已实现 | 未实现（真实采集不产出，只有演示数据会填） |
| 超限提醒 | CPU 温度 / CPU 占用 / 内存 / 系统盘，连续 30 秒超限才通知，可选声音与每 5 分钟重复 | 同样四项阈值、连续 30 秒、5 分钟内不重复；通知走 `notify-send` → 托盘 → 日志，无声音 |
| 登录时自动启动 | 计划任务 | 已接线（XDG autostart 的 `.desktop`） |
| 单实例 / `--exit` | 已实现 | 已实现（`flock` 锁 + Unix socket，`--exit` 找到实例返回 0、否则返回 1） |
| 主题跟随系统 / 浅色 / 深色，细滚动条，自适应两栏面板 | 已实现 | 已实现（Avalonia 同一套设计） |
| 托盘常驻 | 已实现 | 已接线（StatusNotifier / AppIndicator；缺失时退化为 `.desktop` 启动器） |

Windows 版上述界面均已可用；Linux 0.2.3 的采集、风扇控制（pwm 四档）、历史、自启、单实例与托盘都已接进组合根，组合根不再接会抛 `NotImplementedException` 的占位实现，GUI 主窗口换成真实的 `PanelWindow`。Linux 侧仍缺 Top 进程、曲线编辑、手动交还计时与风扇目标标记。

## Linux 安装与权限

需要 x86_64 的 glibc 发行版和 tar；包是自包含的，不用另装 .NET。

```bash
tar -xzf Fanito-0.2.3-linux-x64.tar.gz    # 解出来是一个 Fanito-0.2.3-linux-x64/ 目录
cd Fanito-0.2.3-linux-x64
./install.sh
```

> 0.2.1 及更早的 tar 是平铺解压（没有顶层目录），0.2.2 起的包带单一顶层目录，按上面的命令即可。

打包流程会随 Release 附 `SHA256SUMS`，可以先 `sha256sum -c SHA256SUMS` 核对；直接 `./install.sh Fanito-....tar.gz` 时，脚本在存在同名 `.sha256` 或设置了 `FANITO_TARBALL_SHA256` 环境变量时会先校验。

`install.sh` 默认装到 `~/.local`，可用 `FANITO_PREFIX` 改前缀：

- 程序：`~/.local/opt/fanito`
- 启动器：`~/.local/bin/fanito`
- 菜单项：`~/.local/share/applications/fanito.desktop`
- 图标：`~/.local/share/icons/hicolor/512x512/apps/fanito.png`
- 卸载：`./install.sh --uninstall`；配置 `~/.config/fanito` 会保留

**udev 规则（手动调速必需）**：hwmon 的 `pwm1` / `pwm1_enable`（多风扇机型还有 `pwm2…`）默认只有 root 可写。规则在 hwmon 设备事件里把 `pwm*` 放宽为 `0664`、属组 `fanito`；脚本会建组并把发起安装的用户加进去（用 `sudo` 跑时取 `$SUDO_USER`，重新登录后生效）：

```bash
./install.sh --with-udev
```

只装规则、没重新登录的话，当前会话仍是只读。

**机型与只读**：内核未加载 `hp-wmi`（或机型不暴露 `pwm1`）时，程序自动进入只读——温度和转速照常显示，档位改不动。系统有 `/sys/firmware/acpi/platform_profile` 的话，可以退到 quiet / balanced / performance 三档，但给不了具体占空比。

**Wayland 托盘**：托盘图标依赖桌面的 StatusNotifier / AppIndicator 支持，GNOME Wayland 默认不带，需要装 AppIndicator 扩展；扩展缺失时图标不出现，程序退化为 `.desktop` 启动器 + 单实例转发。0.2.2 起托盘已接进组合根，但 Wayland 会话下的实际行为还没验证（见「状态」）。

其他命令：

```bash
fanito --probe     # 打印运行时、配置/状态目录、socket 路径，以及 /sys/class/hwmon 下每个目录的 name 与 temp/fan/power 属性（[rw] 是当前用户的实际打开结果）
fanito --demo      # 演示数据，不碰硬件
fanito --exit      # 让正在运行的实例退出；找到实例返回 0，没找到返回 1
fanito --tab=general --mode=Quiet   # 转发给已运行的实例：打开设置页并切档位（0.2.3 设置页是单页，tab 值不影响打开哪一页）
```

## 从源码构建

需要 .NET 10 SDK，两个平台都发布自包含目录：

```bash
# Linux x64
dotnet publish src/Fanito.Linux/Fanito.Linux.csproj -c Release -r linux-x64 --self-contained true -o dist/linux

# Windows x64
dotnet publish src/Fanito/Fanito.csproj -c Release -r win-x64 --self-contained true -o dist/win
```

Linux 发布目录还要放入 `packaging/install.sh`、`packaging/fanito.desktop` 和 `packaging/udev/`，解包后才能直接 `./install.sh`；CI 里由 [`.github/workflows/build.yml`](.github/workflows/build.yml) 完成这一步并打 tar.gz / zip。日常开发可以直接 `dotnet build src/Fanito.Linux/Fanito.Linux.csproj -c Release`。

## 状态

0.2.3 是 0.2.2 的收尾修正版：不加新功能，只把复核列出的 10 条收干净（风扇轴语义、卡片等宽、页脚、单位、token、单实例参数、抓图清单与 README）。风扇历史与悬停统一按 rpm 表达——Linux 改读 `fanN_input`，只有 pwm 的通道退回 `%` 轴，旧格式按占空比写入的历史在读取时丢掉风扇值；两端温度刻度都按 1 / 2 / 2.5 / 4 / 5 / 10 的整步长取。面板侧六块统计卡在三列 / 两列下严格等宽，页脚移出滚动区固定在底部，卡片与进程行改固定 DIP 行高，Windows 面板关闭 `UseLayoutRounding` 以对齐两端的 DIP 高度；存储卡片把总容量挪到标题行（`存储 · 477 GiB`），主值只留已用容量。单实例转发的 `--mode` 只在硬件切档成功后同步面板档位，Linux 浅 / 深主题色值逐键对齐 Windows 的 `Theme/*.xaml`。验证沿用 0.2.2 的口径：Windows 仍是 0.1.2 那台 HP Victus 的实机记录（0.2.2 没重跑），Linux 只在 WSL2 上做过构建与 headless 离屏渲染——**0.2.3 的这 10 条改动没有新增实机验证**，面板高度、等宽与页脚要重跑。

**0.2.2 修了什么**

1. **打包与发版**：包名 / artifact 名 / Release 标题 / 发版说明路径统一由 csproj 的 `<Version>` 拼；发版前校验两个 csproj 版本一致。Linux tar 改成单一顶层目录，两个包都带 `LICENSE` / `NOTICE.md` / `README.md`、不带 PDB，Release 附 `SHA256SUMS`；上传前校验包内文件与 `install.sh` 可执行位。
2. **`install.sh` 与 udev 规则**：版本号从包内 `fanito.deps.json` 读；`.desktop` 的 `Exec` 按规范加引号转义；`--with-udev` 用 `sudo` 时把 `$SUDO_USER` 加进 `fanito` 组；卸载收尾删自己建的空目录；可选校验 tar.gz 的 SHA256。udev 规则改为匹配 `hwmon*` 设备并在 `RUN+=` 里对 `pwm*` 做 `chgrp` / `chmod`（原来按属性名 `pwm1` 匹配，实际不会命中）。
3. **Windows 风扇控制**：模式 / 目标 / 设置的读写统一加锁，BIOS 写入移到独立线程（拖滑块不再卡界面）；滑块每动一次都重起交还计时；HP 邮箱 120 秒过期前重发档位；修掉固件 `MaxLevel` 低于地板档时 `min > max` 的钳位异常；退出或交还后定时 tick 不再把风扇抢回来，芯片温度临界时仍强制最高档。
4. **Windows 历史与自启**：历史写入串行化并原子替换，损坏文件保留在旁不再被覆盖，睡眠断档在曲线上断开；计划任务按可执行文件路径判断是否真的指向当前程序，删除不存在的任务算成功；`schtasks` 输出按 OEM 代码页解码（中文「找不到」不再是乱码），管道抽干并加超时。
5. **Linux 接线**：主窗口换成真实的 `PanelWindow`；历史存储、自启、单实例（`flock` + Unix socket）接进组合根，不再有抛 `NotImplementedException` 的桩；`--exit` 返回 0 / 1（原来 3），二次启动的 `--tab` / `--mode` 转发给已运行实例。
6. **Linux 可靠性**：设置与历史统一走 `AtomicFile`（临时文件 → fsync → rename），目录 0700 / 文件 0600；`XDG_RUNTIME_DIR` 缺失或不可信时回退 `~/.cache/fanito`；socket 对端按 `SO_PEERCRED` 校验 uid；hwmon 路径先解析符号链接再限制在 `/sys` 下，只读原因按后端分别记录、每次写入前重探；`--probe` 现在打印 hwmon 明细。

**Linux 0.2.3 的已知缺口**

- GUI：主窗口已是真实 `PanelWindow`，但 README 里的 Linux 图仍来自 headless 离屏渲染；X11 / Wayland 真实桌面会话没跑过。
- 采集：`TopProcesses` 仍是空的，真实 Linux 采集不产出 Top 进程，只有演示数据会填。
- 风扇：四档是固定占空比；曲线编辑、15 / 30 / 60 分钟交还、风扇目标标记都未实现；提醒没有声音（Windows 有）。
- `JsonSettingsStore` / `JsonHistoryStore` / `DesktopAutoStart` / `UnixSocketSingleInstance` 现在只是委托给真实实现的兼容外壳，新代码应直接用后者。

**已实机验证**

- Windows（2026-12-19，HP Victus 16-r0xxx / i7-13620H / RTX 4060 / Windows 11，开着内存完整性）：CPU 温度、频率、功耗、SSD 温度、电池、风扇转速读取；HP 风扇写入的进入、单发改档、续期、交还；「强冷」超过固件 120 秒时限仍保持；退出时交还固件。
- Windows：面板、设置各标签页、托盘图标（浅色与深色）、普通权限读数；运行时再次启动唤出面板；`--exit` 能让管理员实例退出并交还风扇；面板超高时自动收紧与窗口圆角。
- Linux（**0.2.1 发行包**，2026-12-19）：WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核），自包含产物拷到 `~/fanito` 后跑过：
  1. `./fanito --version` -> `fanito 0.2.1+7a133a908af22f5b0fbc28cfbc74ba82a161e547 (linux-x64)`（0.2.1 发行包内的产物；从源码 HEAD 自己构建会显示当前提交的哈希），`--probe` 退出码 0。
  2. `./fanito --render-dir=$HOME/shots` 离屏渲染出 README 里那三张 Linux 面板图（396×862、396×862、620×551）。
  3. 说明：WSL2 没有真实 hwmon 与风扇，所以只验证了启动、路径解析和离屏渲染；传感器读数与风扇写入要在真实笔记本上才能验。**0.2.2 / 0.2.3 都没有重跑这组核对。**

**尚未验证**

- Linux：0.2.3 的真实桌面会话（X11 / Wayland）启动与界面——只在离屏渲染里看过。
- Linux：真实 HP 笔记本上的风扇写入。
- Linux：其他发行版（Fedora / Arch）。
- Linux：Wayland 会话下的托盘行为（托盘已接线，但只在 WSL2 里没有桌面会话可验）。
- Linux：udev 规则在真实 hwmon 机器上的效果（`ls -l /sys/class/hwmon/hwmon*/pwm*` 是否变成 `0664` + `fanito` 组）。
- Windows：0.2.3 调过的面板等宽、页脚固定与固定 DIP 行高，沿用 0.2.2 的实机记录；`UseLayoutRounding` 关闭后 150% 缩放下的实际观感没有重跑。
- Windows 两栏布局和细滚动条在真实矮屏上的表现：只做了离屏渲染核对。
- Windows 超限提醒的通知、登录时自动启动的计划任务。
- Windows 台式机主板（LibreHardwareMonitor 通用路径）的风扇读取与调速。
- Windows 其他机型的 CPU 温度。

## 致谢与许可

- 原项目：[Fanito](https://github.com/Seaony/Fanito) by [Seaony](https://github.com/Seaony)（Mameya），macOS 菜单栏风扇工具。名称、设计与原作品归原作者所有。
- 本项目以 [GNU GPL v3](LICENSE) 发布，与原项目一致；第三方组件与协议参考见 [NOTICE.md](NOTICE.md)。
- 传感器：[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)（MPL-2.0）；硬件访问驱动 [BlackSharp.Driver / HAWK](https://github.com/Blacktempel/BlackSharp.Driver)（MPL-2.0）。
- Linux 界面：[Avalonia](https://github.com/AvaloniaUI/Avalonia)（MIT）、Inter 字体（SIL OFL 1.1）。
- HP BIOS WMI 的命令格式与写入顺序参考了 Linux 内核 `hp-wmi.c`、[OmenSuperHub](https://github.com/breadeding/OmenSuperHub) 与 [OmenMon](https://github.com/OmenMon/OmenMon)，未复制它们的代码。

## 本地回归测试

在仓库根目录使用 .NET 10 SDK。测试使用模拟设备和临时目录，无需管理员权限。WPF 测试需 Windows。

```sh
dotnet run --project tests/Fanito.Windows.Tests -c Release
dotnet run --project tests/Fanito.Linux.Tests -c Release
dotnet run --project src/Fanito -c Release -- --demo --render-dir=artifacts/render-windows
dotnet run --project src/Fanito.Linux -c Release -- --demo --render-dir artifacts/render
```

Windows 离屏渲染还会检查详细控件延迟创建、切换后复用、风扇档位保持，以及窄屏长错误的双向滚动；任何断言或渲染失败都会返回非零退出码。这些检查使用演示数据，没有验证真实鼠标、键盘、失焦行为、多屏 DPI 切换或硬件。上面的历史实机记录不代表本开发分支新增功能已完成实机验证。

Windows 资源采样使用独立的演示实例、设置和日志，不访问硬件；普通演示和真实实例可继续运行。先构建当前 Windows 项目，再从 PowerShell 执行：

```powershell
./scripts/measure-resources.ps1 -Executable ./src/Fanito/bin/Release/net10.0-windows/Fanito.exe -View Hidden -DurationSeconds 300 -Output artifacts/hidden.json
./scripts/measure-resources.ps1 -Executable ./src/Fanito/bin/Release/net10.0-windows/Fanito.exe -View Compact -DurationSeconds 300 -Output artifacts/compact.json
```

`-View` 支持 `Hidden`、`Compact`、`Strip`、`Detailed`，默认预热 15 秒、每 5 秒记录 CPU、私有内存、工作集、句柄和线程。CPU 百分比按全部逻辑处理器归一化。JSON 报告会核对应用启动时自报的窗口可见性与详细视图是否已创建；隐藏、精简与横条启动不应创建详细图表。这是启动状态核对，不能证明窗口在整个采样期间持续可见或能接受真实输入。逐条样本同时写入 `.samples.jsonl`，长时间观察中途也能核查进度；只有采样结束且独立实例正常退出、日志未匹配所检查的应用错误标记时才标记为 `completed`。报告给出私有内存首尾差与句柄变化，不能只用启动后的短时增长判断泄漏。

每次使用随机 `--demo-session=<32位GUID>`，数据保留在 `%LOCALAPPDATA%/Fanito/demo-sessions/<GUID>` 供复查；可手动配合 `--demo-view=Compact`、`--demo-placement=TopRight` 做隔离交互检查。脚本仅停止自己启动的进程，不使用全局 `--exit`，也拒绝启动尚不支持隔离参数的旧构建。演示采样不包含真实传感器与驱动开销，结果只适用于所测机器、显示缩放、样式与测试时长。

[2027-01-01 资源观察报告](docs/resource-observation-2027-01-01.md)记录了三种样式各5分钟、各45分钟及隐藏状态220分钟的隔离演示采样，包含构建哈希、分窗趋势、完成证据和验证范围。
