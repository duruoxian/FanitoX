# Fanito 0.2.2

2026-12-19 · 审查修正版。Windows / Linux 两个安装包仍放在同一个 Release 里。

## 本版为审查修正版

0.2.1 发出去时，仓库里已经改好的打包问题还没进包（Linux tar 平铺、缺 `LICENSE` / `NOTICE.md` / `README.md`、两个包都带 PDB、包内 `install.sh` 还写着 0.2.0），Linux 组合根里也还挂着一批没有引用点的占位实现。本版不加新功能，只把审查列出的问题修完、让修正真正生效；界面与功能范围跟 0.2.1 相同。

## 修复要点

- **打包与发版**：包名 / artifact 名 / Release 标题 / 发版说明路径统一由 csproj 的 `<Version>` 拼，不再写死；发版 job 先校验两个 csproj 版本一致再继续。Linux tar 改成单一顶层目录 `Fanito-<版本>-linux-x64/`；两个包都放入 `LICENSE`、`NOTICE.md`、`README.md`，关闭调试符号，上传前校验包内文件、`install.sh` 可执行位与「包里没有 PDB」；Release 额外附 `SHA256SUMS`。顶层 `permissions` 收成只读，写权限只给 release job。
- **`install.sh` 与 udev 规则**：版本号从包内 `fanito.deps.json` 读，不再写死；`.desktop` 的 `Exec` 按 Desktop Entry 规范加引号并转义；`--with-udev` 用 `sudo` 跑时把 `$SUDO_USER` 加进 `fanito` 组；卸载收尾删除自己建的空目录；`--src ""` 直接报错；可选校验 tar.gz 的 SHA256。udev 规则改为匹配 `hwmon*` 设备、在 `RUN+=` 里对 `pwm*` 做 `chgrp fanito` / `chmod 0664`（原来按属性名 `pwm1` 匹配，实际不会命中）。
- **Windows 风扇控制**：模式、目标与设置的读写统一加锁；BIOS/WMI 写入移到独立线程，拖滑块或点档位不再卡住 UI；拖动滑块每次都重起交还计时（原来只有第一次）；HP 邮箱状态 120 秒过期，无变化也重发档位；修掉固件 `MaxLevel` 低于地板档时 `min > max` 导致 `Math.Clamp` 抛异常的路径；退出或交还后定时 tick 不再把风扇抢回来，芯片温度临界时仍强制最高档。
- **Windows 历史与自启**：历史写入串行化并原子替换（先临时文件再换名），写坏的旧文件留在旁边、不再被下一次保存覆盖；睡眠 / 休眠造成的断档在曲线上断开而不是连成直线；计划任务按可执行文件路径判断是否真的指向当前程序（原来只看退出码，换个目录跑的副本也会报「已启用」）；删除一个本来就不存在的任务算成功；`schtasks` 的输出按系统 OEM 代码页解码（中文「找不到」不再变乱码），两个管道都抽干并加硬超时。
- **Linux 接线**：主窗口从占位换成真实的 `PanelWindow`；历史存储、XDG autostart、单实例（`flock` + Unix socket）接进组合根，组合根不再接任何抛 `NotImplementedException` 的桩。`--exit` 找到运行中的实例返回 0、否则返回 1（不再返回 3）；二次启动的 `--tab` / `--mode` 转发给已运行实例。托盘接进 `SettingsRuntime`，通知走 `notify-send` → 托盘提示 → 日志三级降级。
- **Linux 可靠性**：设置与历史统一走 `AtomicFile`（同目录临时文件 → `flush(flushToDisk)` → `rename` → fsync 目录），目录 0700、文件 0600；`XDG_RUNTIME_DIR` 缺失或不可信（相对路径、组/其他可写）时回退 `~/.cache/fanito`；socket 接受连接后按 `SO_PEERCRED` 校验对端 uid；hwmon 路径先解析符号链接再限制在 `/sys` 下；只读原因按 hwmon / platform_profile 分开记录，每次真正写入前重新探测权限，瞬时失败恢复后不用重启进程；`--probe` 打印 `/sys/class/hwmon` 下每个目录的 name 与 temp/fan/power 属性，`[rw]` 是当前用户的实际打开结果。超限提醒补齐到 CPU 温度 / CPU 占用 / 内存 / 系统盘四项（连续 30 秒、5 分钟内不重复）。

## 验证范围

- **Windows**：0.2.2 没有针对本版改动重跑实机验证。唯一的真机依据仍是 0.1.2 那台 HP Victus 16-r0xxx（i7-13620H / RTX 4060 / Windows 11，开着内存完整性）：温度、频率、功耗、SSD、电池、风扇转速读取，HP 风扇写入的进入 / 单发改档 / 续期 / 交还，退出交还，「强冷」跨过固件 120 秒时限，面板与设置各页、托盘、`--exit`。本版改过的风扇仲裁、历史写入、计划任务需要重跑：进入 / 续期 / 交还、拖滑块计时、睡眠唤醒后的历史断点、任务计划程序里自启项是否指向当前 exe。
- **Linux**：只在 WSL2 发行版 Ubuntu 24.04.4 LTS（内核 6.18.33.2-microsoft-standard-WSL2，16 核）上做过构建与 headless 离屏渲染；0.2.2 没有重跑 `--version` / `--probe` 核对。真实桌面会话（X11 / Wayland）、真实 hwmon 风扇写入、udev 规则效果、Fedora / Arch 都还没验证。
- **自动化**：仓库里没有测试工程，两端的检查靠构建加手工核对；本版没有新增自动化测试。

## 已知限制

- Linux 0.2.2 的界面只在 WSL2 里做过离屏渲染，真实桌面会话没跑过；托盘是否出现取决于桌面是否支持 StatusNotifier / AppIndicator（GNOME Wayland 默认不带，要装扩展）。
- Linux 的 Top 进程仍是空的：真实采集不产出，只有演示数据会填。
- Linux 风扇只有四档固定占空比；曲线编辑、手动 15 / 30 / 60 分钟交还、风扇目标标记都未实现；提醒没有声音（Windows 有）。
- Linux 风扇控制只走 hwmon 的 `pwmN` / `pwmN_enable`；内核未加载 `hp-wmi` 或机型不暴露 pwm 时自动只读，`platform_profile` 只能切 quiet / balanced / performance。交还时优先恢复启动时读到的 `platform_profile`。
- 普通用户写 pwm 要先 `./install.sh --with-udev` 并重新登录，否则当前会话仍然只读；装好后用 `ls -l /sys/class/hwmon/hwmon*/pwm*` 确认权限。
- Windows 侧 HP 风扇写入仅主板 `8BBE` 启用，其他机型只读；任何模式下芯片温度 ≥ 95 °C 都会强制最高档。
- 两个包都没有数字签名；Windows 首次运行会被 SmartScreen 拦一下（「更多信息」→「仍要运行」）。没有自动更新。

完整功能、安装步骤和验证清单见 [README](https://github.com/duruoxian/FanitoX/blob/v0.2.2/README.md)。原项目 [Fanito](https://github.com/Seaony/Fanito) by Seaony，GPL-3.0；本项目同为 GPL-3.0，详见 [LICENSE](https://github.com/duruoxian/FanitoX/blob/v0.2.2/LICENSE) 与 [NOTICE](https://github.com/duruoxian/FanitoX/blob/v0.2.2/NOTICE.md)。