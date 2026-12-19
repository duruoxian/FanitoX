# Fanito 0.2.3

2026-12-20 · 0.2.2 的收尾修正版。Windows / Linux 两个安装包仍放在同一个 Release 里：`Fanito-0.2.3-win-x64.zip`、`Fanito-0.2.3-linux-x64.tar.gz`。

0.2.3 不加新功能，只把 0.2.2 之后复核剩下的 10 条收干净；包名、安装步骤与权限要求与 0.2.2 相同。

## 修复要点

- **风扇轴语义**：Linux 风扇历史与悬停统一按 rpm 表达，采集改读 `fanN_input`；只有 `pwmN`、没有转速的通道退回 `%` 轴，旧版按占空比写入的历史点在读取时丢弃风扇值、保留温度曲线。
- **温度刻度**：两平台温度图统一按 1 / 2 / 2.5 / 4 / 5 / 10 的整步长取刻度，同一量程下数字一致。
- **统计卡等宽**：六块统计卡改星形列网格，三列 / 两列下都严格等宽。
- **页脚固定**：页脚（悬停读数 + 设置 / 退出）移出 `ScrollViewer`，固定在面板底部。
- **存储卡**：总容量挪到标题行（`存储 · 477 GiB`），主值只留已用容量。
- **Linux 单位**：内存与存储统一按 GiB（2^30）显示，不再标成 GB。
- **主题 token**：Linux 浅 / 深主题色值逐键对齐 Windows 的 `Theme/*.xaml`。
- **单实例转发**：二次启动的 `--tab` / `--mode` 转发给已运行实例；`--mode` 只在硬件切档成功后同步面板档位，失败时模式条保持与 pwm 一致。
- **字体 fallback 与抓图清单**：Linux 面板与骨架窗口统一指定 `Noto Sans SC`；`--render-dir` 出图清单按 Windows 命名规则补齐（`panel-linux-layout1/2`、`panel-linux-scroll*`、`settings-linux*`，Windows 直接写出 `panel-two-columns.png`）。
- **README**：去掉「主窗口是骨架」的旧说法，截图表与文件名引用改为与实际输出一致。

## 验证范围

- **Windows**：用 `Fanito.exe --demo --render-dir=<目录>` 做离屏渲染核对（与 Linux 同一套演示数据），未新增实机验证。
- **Linux**：在 WSL2 Ubuntu 24.04.4 LTS 下构建并运行 `--version` / `--probe` / `--render-dir`（Avalonia Headless + Skia 离屏渲染），未新增实机验证。
- 实机记录仍沿用 0.1.2 那台 HP Victus 16-r0xxx（i7-13620H / RTX 4060 / Windows 11），0.2.2 与 0.2.3 都没有重跑；仓库仍没有测试工程，两端靠构建加离屏 / 手工核对，本版没有新增自动化测试。

## 已知限制

沿用 0.2.2：

- 真实 HP 笔记本上的 Linux 风扇写入未验；真实 hwmon 传感器读数与 udev 规则效果也未验。
- Fedora / Arch 等其他发行版未验。
- Wayland 会话下的托盘行为未验；托盘是否出现取决于桌面是否支持 StatusNotifier / AppIndicator（GNOME Wayland 默认不带，要装扩展）。
- 两个包都没有数字签名；Windows 首次运行会被 SmartScreen 拦一下（「更多信息」→「仍要运行」）。没有自动更新。
- Linux 的 Top 进程仍是空的，只有演示数据会填；风扇只有四档固定占空比，曲线编辑、手动 15 / 30 / 60 分钟交还、风扇目标标记都未实现，提醒没有声音（Windows 有）。
- Linux 上只有 `pwmN`、没有 `fanN_input` 的机型，风扇历史走 `%` 轴，与有转速机型的 rpm 轴不通用；升级前按占空比写入的旧历史点会被丢弃。
- 普通用户写 pwm 要先 `./install.sh --with-udev` 并重新登录，否则当前会话仍然只读；装好后用 `ls -l /sys/class/hwmon/hwmon*/pwm*` 确认权限。
- Windows 侧 HP 风扇写入仅主板 `8BBE` 启用，其他机型只读；任何模式下芯片温度 ≥ 95 °C 都会强制最高档。

完整功能、安装步骤和验证清单见 [README](https://github.com/duruoxian/FanitoX/blob/v0.2.3/README.md)。原项目 [Fanito](https://github.com/Seaony/Fanito) by Seaony，GPL-3.0；本项目同为 GPL-3.0，详见 [LICENSE](https://github.com/duruoxian/FanitoX/blob/v0.2.3/LICENSE) 与 [NOTICE](https://github.com/duruoxian/FanitoX/blob/v0.2.3/NOTICE.md)。
