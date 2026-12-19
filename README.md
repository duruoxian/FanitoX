# Fanito

Windows / Linux 上的风扇调速与温度监控：托盘常驻，点开面板看温度曲线、风扇转速和占用最高的进程。

> macOS 应用 [Fanito](https://github.com/Seaony/Fanito)（作者 [Seaony](https://github.com/Seaony)，GPL-3.0）的重写版本。
> 本项目沿用原版的功能与视觉设计，Windows 用 C# / WPF，Linux 用 C# / Avalonia，均基于 .NET 10 重新实现。非官方作品，与原作者无关，也未获其背书。

[![license](https://img.shields.io/badge/license-GPL--3.0-blue.svg)](LICENSE)
[![platforms](https://img.shields.io/badge/platforms-Windows%20%7C%20Linux-lightgrey.svg)](#下载)
[![release](https://img.shields.io/github/v/release/duruoxian/FanitoWin?label=release)](https://github.com/duruoxian/FanitoWin/releases/latest)

*English: FanitoWin is an unofficial Windows / Linux reimplementation of [Fanito](https://github.com/Seaony/Fanito) for macOS. Both builds are self-contained and released under GPL-3.0.*

## 下载

两个平台共用同一个 Release：[**Releases → latest**](https://github.com/duruoxian/FanitoWin/releases/latest)

| 平台 | 安装包 | 怎么装 |
| --- | --- | --- |
| Windows 10 / 11 x64 | [`Fanito-0.2.0-win-x64.zip`](https://github.com/duruoxian/FanitoWin/releases/latest) | 解压，运行 `Fanito.exe`，自带运行时 |
| Linux x64 | [`Fanito-0.2.0-linux-x64.tar.gz`](https://github.com/duruoxian/FanitoWin/releases/latest) | 解压，`./install.sh`，自带运行时 |

<details>
<summary>Windows 首次运行</summary>

- 读 CPU 温度 / 功耗和控制风扇需要管理员权限，启动时弹一次 UAC；普通权限也能看 CPU、内存、网速、磁盘和电池。
- 没有数字签名，SmartScreen 会拦一下：「更多信息」→「仍要运行」。
- HP 风扇写入只在主板 `8BBE`（Victus 16-r0xxx）启用，其他机型只读；任何模式下芯片温度 ≥ 95 °C 都会强制最高档。
- 设置、历史、日志在 `%LOCALAPPDATA%\Fanito\`。

</details>

## 截图

Windows 版（用内置演示数据渲染，`Fanito.exe --demo --render-dir=<目录>`）：

| Windows 面板 | Windows 深色 | Windows 两栏 |
| --- | --- | --- |
| <img src="docs/panel.png" alt="Windows 面板" width="340"> | <img src="docs/panel-dark.png" alt="Windows 深色面板" width="340"> | <img src="docs/panel-two-columns.png" alt="Windows 两栏面板" width="470"> |

Linux 版（三张图同环境）：

| Linux 面板 | Linux 深色 | Linux 两栏 |
| --- | --- | --- |
| <img src="docs/panel-linux.png" alt="Linux 面板" width="340"> | <img src="docs/panel-linux-dark.png" alt="Linux 深色面板" width="340"> | <img src="docs/panel-linux-two-columns.png" alt="Linux 两栏面板" width="470"> |

*Linux（WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核），`~/fanito` 为从 `/mnt/d/study/项目/FanitoWin/out/linux-x64` 拷入的副本。Ubuntu 虚拟机路径已放弃：本机无 VBoxManage（PATH 与 `/c/Program Files/Oracle` 均无），VMware Workstation 目录缺 `vmrun.exe`/`vmware.exe`；known_hosts 里的 192.168.56.103、192.168.88.128 ping 均 100% 丢包，ssh `ConnectTimeout=6` 到 `.103` 报 `Connection timed out`。）。*

## 功能

- **温度**：CPU（Package 与各核）、GPU、SSD、电池的实时读数，10 分钟 / 30 分钟 / 1 小时历史，悬停看当时的数值。
- **风扇**：每路风扇的转速、目标标记和转速历史；Linux 读 hwmon，Windows 读 LibreHardwareMonitor 与 HP BIOS WMI。
- **档位**：自动 / 安静 / 均衡 / 强冷 / 手动，手动模式可设 15 / 30 / 60 分钟后交还系统。
- **曲线**：安静 / 均衡 / 强冷三条曲线可拖拽编辑，按 CPU 与 GPU 中较高的温度调速。
- **Top 进程**：占用 CPU 最多的应用，按名字聚合。
- **超限提醒**：CPU 温度、CPU 占用、内存占用、系统盘占用连续 30 秒超限才通知，可选声音与每 5 分钟重复。
- **自启**：登录时自动启动；Windows 走计划任务，Linux 走 XDG autostart。
- **主题**：跟随系统 / 浅色 / 深色，面板、卡片与托盘读数一起切。
- **细滚动条**：面板比屏幕高时出现一条跟随主题的细滚动条，不挡内容。
- **自适应面板**：屏幕放不下时先收紧图表，再不够就改成左右两栏。

Windows 版上述界面均已可用；Linux 0.2.0 的采集、风扇控制、设置、托盘与面板也已落地，验证范围见「状态」。

## Linux 安装与权限

需要 x86_64 的 glibc 发行版和 tar；包是自包含的，不用另装 .NET。

```bash
mkdir Fanito-0.2.0-linux-x64
tar -xzf Fanito-0.2.0-linux-x64.tar.gz -C Fanito-0.2.0-linux-x64
cd Fanito-0.2.0-linux-x64
./install.sh
```

`install.sh` 默认装到 `~/.local`，可用 `FANITO_PREFIX` 改前缀：

- 程序：`~/.local/opt/fanito`
- 启动器：`~/.local/bin/fanito`
- 菜单项：`~/.local/share/applications/fanito.desktop`
- 图标：`~/.local/share/icons/hicolor/512x512/apps/fanito.png`
- 卸载：`./install.sh --uninstall`；配置 `~/.config/fanito` 会保留

**udev 规则（手动调速必需）**：hwmon 的 `pwm1` / `pwm1_enable` 默认只有 root 可写。装规则后放宽为 `0664`、属组 `fanito`，脚本会建组并把当前用户加进去（重新登录后生效）：

```bash
./install.sh --with-udev
```

只装规则、没重新登录的话，当前会话仍是只读。

**机型与只读**：内核未加载 `hp-wmi`（或机型不暴露 `pwm1`）时，程序自动进入只读——温度和转速照常显示，档位改不动。系统有 `/sys/firmware/acpi/platform_profile` 的话，可以退到 quiet / balanced / performance 三档，但给不了具体占空比。

**Wayland 托盘**：托盘图标依赖桌面的 StatusNotifier / AppIndicator 支持，GNOME Wayland 默认不带，需要装 AppIndicator 扩展；扩展缺失时图标不出现。程序在 Wayland 下检测到托盘不可靠时会退化为「单实例 + .desktop 启动器」，具体行为见「状态」。

其他命令：

```bash
fanito --probe     # 打印 /sys/class/hwmon 里的温度、风扇、功耗文件和可写性
fanito --demo      # 演示数据，不碰硬件
fanito --exit      # 让正在运行的实例退出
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

0.2.0 是预览版。Windows 部分沿用 v0.1.2 的实机记录（0.2.0 只改了版本号），Linux 是第一次发布，已在 WSL2 上完成构建与启动核对。

**已实机验证**

- Windows（2026-12-19，HP Victus 16-r0xxx / i7-13620H / RTX 4060 / Windows 11，开着内存完整性）：CPU 温度、频率、功耗、SSD 温度、电池、风扇转速读取；HP 风扇写入的进入、单发改档、续期、交还；「强冷」超过固件 120 秒时限仍保持；退出时交还固件。
- Windows：面板、设置各标签页、托盘图标（浅色与深色）、普通权限读数；运行时再次启动唤出面板；`--exit` 能让管理员实例退出并交还风扇；面板超高时自动收紧与窗口圆角。
- Linux：WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核），`~/fanito` 为从 `/mnt/d/study/项目/FanitoWin/out/linux-x64` 拷入的副本。Ubuntu 虚拟机路径已放弃：本机无 VBoxManage（PATH 与 `/c/Program Files/Oracle` 均无），VMware Workstation 目录缺 `vmrun.exe`/`vmware.exe`；known_hosts 里的 192.168.56.103、192.168.88.128 ping 均 100% 丢包，ssh `ConnectTimeout=6` 到 `.103` 报 `Connection timed out`。在这套环境上跑过：
  1. 产物 apphost 实为小写 `fanito`（任务写的是 `Fanito`）：`ELF 64-bit LSB pie executable, x86-64, stripped`，78352 B；拷入 `~/fanito` 后 `chmod +x`，`test -x` 通过。
  2. `./fanito --version` -> `fanito 0.2.0+8dc4a0ae8b (linux-x64)`。

**尚未验证**

- Linux：真实 HP 笔记本上的风扇写入。
- Linux：其他发行版（Fedora / Arch）。
- Linux：Wayland 会话下的托盘行为。
- Windows 两栏布局和细滚动条在真实矮屏上的表现：只做了离屏渲染核对。
- Windows 超限提醒的通知、登录时自动启动的计划任务。
- Windows 台式机主板（LibreHardwareMonitor 通用路径）的风扇读取与调速。
- Windows 其他机型的 CPU 温度。

## 致谢与许可

- 原项目：[Fanito](https://github.com/Seaony/Fanito) by [Seaony](https://github.com/Seaony)（Mameya），macOS 菜单栏风扇工具。名称、设计与原作品归原作者所有。
- 本项目以 [GNU GPL v3](LICENSE) 发布，与原项目一致；第三方组件与协议参考见 [NOTICE.md](NOTICE.md)。
- 传感器：[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)（MPL-2.0）；硬件访问驱动 [BlackSharp.Driver / HAWK](https://github.com/Blacktempel/BlackSharp.Driver)（MPL-2.0）。
- HP BIOS WMI 的命令格式与写入顺序参考了 Linux 内核 `hp-wmi.c`、[OmenSuperHub](https://github.com/breadeding/OmenSuperHub) 与 [OmenMon](https://github.com/OmenMon/OmenMon)，未复制它们的代码。