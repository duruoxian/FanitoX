# Fanito 0.2.1

2026-12-19 · 0.2.0 的修正版，Windows / Linux 两个安装包仍放在同一个 Release 里。

## 变更

- **窄面板修字**：396 DIP 宽时 `最高 67°` 的度数符号、网速 `↓ 404 KB/s`、磁盘 `已用 639 GB` 不再被裁掉（主值字号 15→14，标题 `CPU · GPU` 收紧，磁盘主值去掉重复的「已用」）。
- **演示风扇名**：改成 `CPU 风扇` / `GPU 风扇`，与 Windows 版一致。
- **`--probe` 说明文字**：不再自称「骨架阶段」，改为说明 hwmon / RAPL / platform_profile 缺项的含义（`--probe` 本身仍只打印运行时与路径）。

## 打包与脚本修复（对下一次构建生效）

下面这些是仓库里已修的打包 / 脚本问题，已发布的 0.2.1 安装包仍是旧行为：

- `install.sh`：版本号改为从包内 `fanito.deps.json` 读取（不再写死 0.2.0）；`.desktop` 的 `Exec` 按 Desktop Entry 规范加引号并转义；`--with-udev` 用 `sudo` 运行时把 `$SUDO_USER` 加进 `fanito` 组（root 判定的坑一并修掉）；卸载收尾删除自己建的空目录；`--src ""` 直接报错；可选校验 tar.gz 的 SHA256。
- `udev` 规则：改为匹配 `hwmon*` 设备并在 `RUN+=` 里对 `pwm*` 做 `chgrp fanito` / `chmod 0664`（原来按属性名 `pwm1` 匹配，实际不会命中）。
- `CI`：包名 / artifact 名 / Release 名 / 发版说明路径改为从 csproj 的 `<Version>` 拼，不再硬编码；上传前校验包内文件、`install.sh` 可执行位与 PDB；顶层 permissions 收成只读，写权限只给 release job；action 升到 v5；Linux tar 改成单一顶层目录，两个包都放入 `LICENSE`、`NOTICE.md`、`README.md` 并关闭调试符号，Release 额外附 `SHA256SUMS`。

## Linux 版 0.2.1 的进度

- 已接进组合根：hwmon / procfs / RAPL / power_supply 采集，hwmon pwm 读写与 `platform_profile` 兜底，退出交还自动，设置（`JsonSettingsStore`）。
- 尚未接线：历史落盘（`JsonHistoryStore` 的方法直接抛 `NotImplementedException`）、XDG autostart、单实例与 `--exit` 转发——组合根仍接占位实现（`--exit` 返回退出码 3）；已写好的 `LinuxHistoryStore` / `LinuxAutoStart` / `LinuxSingleInstance` 没有引用点。GUI 主窗口还是「Fanito 骨架」占位，面板 / 设置页 / 托盘没有接进 App，README 的截图来自 headless 离屏渲染。
- 未实现：Top 进程（只有演示数据会填）、曲线编辑、手动 15 / 30 / 60 分钟交还、风扇目标标记、提醒声音；超限提醒只有 CPU 温度一个阈值。
- `--probe` 只打印运行时与路径，不枚举 hwmon 明细。

本次验证范围：Linux 产物在 WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核）里跑过 `./fanito --version`（0.2.1 发行包内是 `fanito 0.2.1+7a133a908af22f5b0fbc28cfbc74ba82a161e547`）与 headless 出图；真实 HP 笔记本风扇写入、Fedora / Arch 和其他 Wayland 托盘行为都还没验证。

## 已知限制

- Linux 0.2.1 的界面只在 WSL2 里做过 headless 出图与启动核对，运行时 GUI 尚未接线，真实桌面会话还没细看。
- Linux 风扇控制只走 hwmon 的 `pwm1` / `pwm1_enable`；内核未加载 `hp-wmi` 或机型不暴露 pwm 时自动只读，`platform_profile` 只能切 quiet / balanced / performance。
- 普通用户写 pwm 要先 `./install.sh --with-udev` 并重新登录，否则当前会话仍然只读；udev 规则还没在真实 hwmon 机器上验证过，装好后用 `ls -l /sys/class/hwmon/hwmon*/pwm*` 确认权限。
- Wayland 下托盘依赖 StatusNotifier / AppIndicator，GNOME 默认不带，需要装扩展；扩展缺失时图标不出现。
- Linux 包只在 WSL2 里验证过 `--version` 与离屏出图；真实 HP 笔记本的风扇写入、Fedora / Arch、Wayland 托盘都还没验证。
- Windows 侧沿用 0.1.2 的实机验证（一台 HP Victus 16-r0xxx）；HP 风扇写入仅主板 `8BBE` 启用，其他机型只读。
- 已发布的 0.2.1 包里没有 `LICENSE` / `NOTICE.md` / `README.md`，Linux tar 没有顶层目录，两个包都带 PDB，Linux 包内 `install.sh` 还写着 0.2.0；这些在仓库里已修，随下一次构建生效。
- 两个包都没有数字签名；Windows 首次运行会被 SmartScreen 拦一下，选「更多信息 → 仍要运行」。
- 没有自动更新。

完整功能、安装步骤和验证清单见 [README](https://github.com/duruoxian/FanitoX/blob/v0.2.1/README.md)。原项目 [Fanito](https://github.com/Seaony/Fanito) by Seaony，GPL-3.0；本项目同为 GPL-3.0，详见 [LICENSE](https://github.com/duruoxian/FanitoX/blob/v0.2.1/LICENSE) 与 [NOTICE](https://github.com/duruoxian/FanitoX/blob/v0.2.1/NOTICE.md)。