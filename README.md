# FanitoX

Windows / Linux 上的风扇调速与温度监控（程序名沿用 **Fanito**）：托盘常驻，点开面板看温度曲线、风扇转速和占用最高的进程。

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
| Windows 10 / 11 x64 | [`Fanito-0.2.1-win-x64.zip`](https://github.com/duruoxian/FanitoX/releases/latest) | 解压，运行 `Fanito.exe`，自带运行时 |
| Linux x64 | [`Fanito-0.2.1-linux-x64.tar.gz`](https://github.com/duruoxian/FanitoX/releases/latest) | 解压，`./install.sh`，自带运行时 |

<details>
<summary>Windows 首次运行</summary>

- 读 CPU 温度 / 功耗和控制风扇需要管理员权限，启动时弹一次 UAC；普通权限也能看 CPU、内存、网速、磁盘和电池。
- 没有数字签名，SmartScreen 会拦一下：「更多信息」→「仍要运行」。
- HP 风扇写入只在主板 `8BBE`（Victus 16-r0xxx）启用，其他机型只读；任何模式下芯片温度 ≥ 95 °C 都会强制最高档。
- 设置、历史、日志在 `%LOCALAPPDATA%\Fanito\`。

</details>

## 截图

Windows 版（用内置演示数据渲染，`Fanito.exe --demo --render-dir=<目录>`；README 里的两栏图就是渲染输出里的 `panel-layout3.png`，改名成 `panel-two-columns.png` 后引用）：

| Windows 面板 | Windows 深色 | Windows 两栏 |
| --- | --- | --- |
| <img src="docs/panel.png" alt="Windows 面板" width="340"> | <img src="docs/panel-dark.png" alt="Windows 深色面板" width="340"> | <img src="docs/panel-two-columns.png" alt="Windows 两栏面板" width="470"> |

Linux 版（三张图同环境）：

| Linux 面板 | Linux 深色 | Linux 两栏 |
| --- | --- | --- |
| <img src="docs/panel-linux.png" alt="Linux 面板" width="340"> | <img src="docs/panel-linux-dark.png" alt="Linux 深色面板" width="340"> | <img src="docs/panel-linux-two-columns.png" alt="Linux 两栏面板" width="470"> |

*Linux 版用与 Windows 同一套面板设计（Avalonia 11）。三张图是 `fanito --demo --render-dir=<目录>` 的离屏渲染结果，渲染环境为 WSL2 的 Ubuntu 24.04（内核 6.18），所以数值是演示数据、不是真机传感器读数。0.2.1 的主窗口还是「Fanito 骨架」占位，这三张图不代表运行时界面（见「状态」）。*

## 功能

两端完成度不同，分开列（Linux 的缺口与验证范围见「状态」）：

| 功能 | Windows | Linux 0.2.1 |
| --- | --- | --- |
| 温度：CPU（Package 与各核）、GPU、SSD、电池的实时读数 | 已实现 | 已实现（hwmon / procfs / RAPL / power_supply） |
| 温度历史 10 / 30 / 60 分钟，悬停看当时数值 | 已实现 | 未接线（历史存储是抛异常的占位实现） |
| 风扇转速与转速历史 | 已实现（LibreHardwareMonitor 与 HP BIOS WMI） | 转速读取已实现（hwmon）；转速历史随历史存储一起未接线 |
| 风扇目标标记 | 已实现 | 未实现（面板只显示转速） |
| 档位：自动 / 安静 / 均衡 / 强冷 / 手动 | 已实现 | 已实现（四档固定占空比） |
| 手动模式 15 / 30 / 60 分钟后交还系统 | 已实现 | 未实现 |
| 曲线编辑（安静 / 均衡 / 强冷，按 CPU 与 GPU 中较高的温度调速） | 已实现 | 未实现 |
| Top 进程（按名字聚合 CPU 占用） | 已实现 | 未实现（只有演示数据会填） |
| 超限提醒 | CPU 温度 / CPU 占用 / 内存 / 系统盘，连续 30 秒超限才通知，可选声音与每 5 分钟重复 | 只有 CPU 温度一个阈值，无声音 |
| 登录时自动启动 | 计划任务 | 未接线（组合根仍接占位实现） |
| 单实例 / `--exit` | 已实现 | 未实现（占位实现抛 `NotImplementedException`，`--exit` 返回退出码 3） |
| 主题跟随系统 / 浅色 / 深色，细滚动条，自适应两栏面板 | 已实现 | 已实现（Avalonia 同一套设计） |
| 托盘常驻 | 已实现 | 未接线 |

Windows 版上述界面均已可用；Linux 0.2.1 的采集、风扇控制（pwm 四档）已接进组合根，设置走 `JsonSettingsStore`，但历史存储、自启、单实例仍是占位实现，GUI 只有 headless 出图。

## Linux 安装与权限

需要 x86_64 的 glibc 发行版和 tar；包是自包含的，不用另装 .NET。

```bash
tar -xzf Fanito-0.2.1-linux-x64.tar.gz    # 解出来是一个 Fanito-0.2.1-linux-x64/ 目录
cd Fanito-0.2.1-linux-x64
./install.sh
```

> 已发布的 0.2.1 tar 还是平铺解压（没有顶层目录）：先 `mkdir Fanito-0.2.1-linux-x64`，再 `tar -xzf ... -C Fanito-0.2.1-linux-x64`，其余步骤相同；下一次构建起的包带顶层目录。

打包流程会随 Release 附 `SHA256SUMS`（已发布的 0.2.1 资产没有，下一次构建起有），可以先 `sha256sum -c SHA256SUMS` 核对；直接 `./install.sh Fanito-....tar.gz` 时，脚本在存在同名 `.sha256` 或设置了 `FANITO_TARBALL_SHA256` 环境变量时会先校验。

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

**Wayland 托盘**：托盘图标依赖桌面的 StatusNotifier / AppIndicator 支持，GNOME Wayland 默认不带，需要装 AppIndicator 扩展；扩展缺失时图标不出现。Linux 0.2.1 的托盘与单实例都还没接线，Wayland 会话下的托盘行为未验证（见「状态」）。

其他命令：

```bash
fanito --probe     # 打印运行时、配置/状态目录与 socket 路径（0.2.1 不枚举 hwmon 明细）
fanito --demo      # 演示数据，不碰硬件
fanito --exit      # 让正在运行的实例退出（0.2.1 未接线，调用返回退出码 3）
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

0.2.1 是 0.2.0 的修正版：相对 0.2.0 只修了窄面板的文字截断、演示风扇名称与 `--probe` 说明，Windows 程序本身没有改动。Windows 部分沿用 v0.1.2 的实机记录；Linux 只在 WSL2 上做了构建、启动与 headless 出图核对，GUI 主窗口、历史存储、自启与单实例仍是占位实现。

**Linux 0.2.1 的已知缺口**

- GUI：主窗口还是「Fanito 骨架」占位，面板、设置页、托盘没有接进 App；README 里的三张 Linux 图来自 headless 离屏渲染，不是运行时界面。
- 历史 / 自启 / 单实例：组合根接的是占位实现，历史读写、写 `.desktop` 自启项、`--exit` 转发都会抛 `NotImplementedException`（`--exit` 返回退出码 3）；已写好的 `LinuxHistoryStore` / `LinuxAutoStart` / `LinuxSingleInstance` 没有引用点。
- 采集：`TopProcesses` 只由演示数据填充，真实 Linux 采集不产出 Top 进程。
- 风扇：四档是固定占空比；曲线编辑、15 / 30 / 60 分钟交还、风扇目标标记、提醒声音都未实现，超限提醒只有 CPU 温度一个阈值。
- `--probe` 只打印运行时与路径，不枚举 hwmon 明细。
- 设置走 `JsonSettingsStore`，已写好的 `LinuxSettingsStore` 没有引用点。

**已实机验证**

- Windows（2026-12-19，HP Victus 16-r0xxx / i7-13620H / RTX 4060 / Windows 11，开着内存完整性）：CPU 温度、频率、功耗、SSD 温度、电池、风扇转速读取；HP 风扇写入的进入、单发改档、续期、交还；「强冷」超过固件 120 秒时限仍保持；退出时交还固件。
- Windows：面板、设置各标签页、托盘图标（浅色与深色）、普通权限读数；运行时再次启动唤出面板；`--exit` 能让管理员实例退出并交还风扇；面板超高时自动收紧与窗口圆角。
- Linux：WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核），自包含产物拷到 `~/fanito` 后跑过：
  1. `./fanito --version` -> `fanito 0.2.1+7a133a908af22f5b0fbc28cfbc74ba82a161e547 (linux-x64)`（0.2.1 发行包内的产物；从源码 HEAD 自己构建会显示当前提交的哈希），`--probe` 退出码 0。
  2. `./fanito --render-dir=$HOME/shots` 离屏渲染出 README 里那三张 Linux 面板图（396×862、396×862、620×551）。
  3. 说明：WSL2 没有真实 hwmon 与风扇，所以只验证了启动、路径解析和离屏渲染；传感器读数与风扇写入要在真实笔记本上才能验。

**尚未验证**

- Linux：真实 HP 笔记本上的风扇写入。
- Linux：其他发行版（Fedora / Arch）。
- Linux：Wayland 会话下的托盘行为（托盘本身尚未接线）。
- Linux：udev 规则在真实 hwmon 机器上的效果（`ls -l /sys/class/hwmon/hwmon*/pwm*` 是否变成 `0664` + `fanito` 组）。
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