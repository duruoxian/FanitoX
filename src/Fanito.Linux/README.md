# Fanito.Linux

Linux 版（Avalonia 11.3.24 / net10.0）。面板、图表、设置页、托盘、hwmon 传感器与风扇读写都已实现；
用户文档见仓库根目录的 [README](../../README.md)。

## 目录分工

| 目录 | 内容 |
| --- | --- |
| `Core/` | 数据模型（`SensorSnapshot`、`FanState`、`HistoryPoint`）、设置模型、`AppPaths`、六个接口、命令行解析。字段名与 JSON 键和 Windows 版对齐。 |
| `Platform/Linux/` | Linux 实现：`LinuxSensorSource`（/proc + hwmon + RAPL + power_supply）、`LinuxFanController`（pwm1/pwm1_enable、platform_profile 兜底、只读降级）、`JsonSettingsStore`、`JsonHistoryStore`、`DesktopAutoStart`、`UnixSocketSingleInstance`。 |
| `Platform/Demo/` | 确定性假数据：`DemoSensorSource`、`DemoFanController`，温度/风扇只由 tick 决定，离屏截图走这里。 |
| `Platform/PlatformServices.cs` | 组合根，演示模式与真实运行在此分叉。 |
| `UI/Panel/` | 面板 `PanelView`：四档自适应布局、统计卡、Top 进程、底部悬停信息。 |
| `UI/Charts/` | `HistoryChart`（折线 + 渐变填充）、`Sparkline`、`LegendDot`。 |
| `UI/Settings/` | 设置页与托盘（Linux 无可靠 TrayIcon 时退化为单实例 + `.desktop` 启动器）。 |
| `UI/Chrome/` | `ShellWindow`、主题字典 `Light.axaml` / `Dark.axaml`、细滚动条 `ThinScrollBar.axaml`、`ThemeManager`。 |

## 约定

- 主题画刷只用 `DynamicResource` 引用，键名只有 18 个（见 `UI/Chrome/Light.axaml`），不要在控件里写死颜色。
- 路径：设置 `$XDG_CONFIG_HOME/fanito/settings.json`；历史与状态 `$XDG_STATE_HOME/fanito/`；socket `$XDG_RUNTIME_DIR/fanito.sock`。
- 命令行：`--version`、`--exit`、`--probe`、`--render-dir=<dir>`、`--demo`；`--tab` / `--mode` 预留。
- 风扇写入靠 udev 给 `pwm1` / `pwm1_enable` 的组权限，程序本身不提权；写不进去就只读并说明原因。

## 构建与自检

```
dotnet build src/Fanito.Linux/Fanito.Linux.csproj -c Release
dotnet src/Fanito.Linux/bin/Debug/net10.0/fanito.dll --probe          # 打印运行时与路径
dotnet src/Fanito.Linux/bin/Debug/net10.0/fanito.dll --demo --render-dir=docs   # 离屏出图，不开窗口
```

`--render-dir` 用 Avalonia.Headless + Skia 渲染，Windows 上也能跑（同一份 UI 代码），
输出 `panel-linux.png`、`panel-linux-dark.png`、`panel-linux-two-columns.png`。