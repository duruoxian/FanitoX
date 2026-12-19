# Fanito 0.2.1

2026-12-19 · 第一个 Windows / Linux 双平台版本，两个安装包放在同一个 Release 里。

## 新增

- **Linux 版**：用 C# / Avalonia 11.3.24（.NET 10）重写，读取 `/sys/class/hwmon`、`/proc`、RAPL、`power_supply`，通过 `pwm1` / `pwm1_enable` 控制风扇，设置和历史分别落在 `~/.config/fanito`、`~/.local/state/fanito`。单实例、XDG autostart、`--probe` 诊断都已接上。
- **Linux 安装包** `Fanito-0.2.1-linux-x64.tar.gz`：自包含，解压后 `./install.sh` 装到 `~/.local`；`--with-udev` 会装 `/etc/udev/rules.d/99-fanito.rules` 并建 `fanito` 组，让普通用户能写 `pwm1`。
- **Windows 安装包** `Fanito-0.2.1-win-x64.zip`：与 0.1.2 相同的程序，只跟进版本号；解压运行 `Fanito.exe`，自带运行时。
- **CI**：推 `v*` 标签时两个平台各打一个包，自动发到同一个 Release。

## Linux 版 0.2.1 的进度

- 已完成：hwmon / procfs / RAPL / power_supply 采集，环形历史存储，hwmon pwm 读写与 `platform_profile` 兜底，退出交还自动，设置与历史落盘，单实例，XDG autostart，`--probe`；面板、设置页与托盘也已落地，三张 headless 截图见 README。

本次验证范围：Linux 产物在 WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核）里跑过 `./fanito --version`（`fanito 0.2.1+3864970ac8b`）与 headless 出图；真实 HP 笔记本风扇写入、Fedora / Arch 和其他 Wayland 托盘行为都还没验证。

## 0.2.1 修正

- 窄面板（396 DIP）里的文字截断：`最高 67°` 的度数符号、网速 `↓ 404 KB/s`、磁盘 `已用 639 GB` 都不再被裁掉（主值字号 15→14，标题 `CPU · GPU` 收紧，磁盘主值去掉重复的「已用」）。
- 演示风扇名字改成 `CPU 风扇` / `GPU 风扇`，与 Windows 版一致。
- `--probe` 的说明文字不再自称「骨架阶段」，改为说明 hwmon / RAPL / platform_profile 缺项的含义。
- `src/Fanito.Linux/README.md` 重写为当前实现状态，不再描述骨架。

## 已知限制

- Linux 0.2.1 是预览版，界面已可用，但只在 WSL2 里做过 headless 出图与启动核对，真实桌面会话还没细看。
- Linux 风扇控制只走 hwmon 的 `pwm1` / `pwm1_enable`；内核未加载 `hp-wmi` 或机型不暴露 pwm 时自动只读，`platform_profile` 只能切 quiet / balanced / performance。
- 普通用户写 pwm 要先 `./install.sh --with-udev` 并重新登录，否则当前会话仍然只读。
- Wayland 下托盘依赖 StatusNotifier / AppIndicator，GNOME 默认不带，需要装扩展；扩展缺失时图标不出现。
- Linux 包只在 WSL2 里验证过 `--version`；真实 HP 笔记本的风扇写入、Fedora / Arch、Wayland 托盘都还没验证。
- Windows 侧沿用 0.1.2 的实机验证（一台 HP Victus 16-r0xxx）；HP 风扇写入仅主板 `8BBE` 启用，其他机型只读。
- 两个包都没有数字签名；Windows 首次运行会被 SmartScreen 拦一下，选「更多信息 → 仍要运行」。
- 没有自动更新。

完整功能、安装步骤和验证清单见 [README](../README.md)。原项目 [Fanito](https://github.com/Seaony/Fanito) by Seaony，GPL-3.0；本项目同为 GPL-3.0，详见 [LICENSE](../LICENSE) 与 [NOTICE](../NOTICE.md)。