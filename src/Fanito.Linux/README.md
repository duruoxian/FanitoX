# Fanito.Linux

Linux 版（Avalonia 11.3.24 / net10.0）。工程骨架阶段：接口、组合根、空壳界面与主题键已就位，
各模块在自己的目录里填实现，不要改动别人的目录。

## 目录分工

| 目录 | 内容 |
| --- | --- |
| `Core/` | 数据模型（`SensorSnapshot`、`FanState`、`HistoryPoint`）、设置模型、`AppPaths`、六个接口、命令行解析。字段名与 JSON 键和 Windows 版对齐。 |
| `Platform/Linux/` | 各接口的 Linux 实现：hwmon/sysfs、历史、设置、自启、单实例。骨架里未实现的方法抛 `NotImplementedException`。 |
| `Platform/Demo/` | 确定性假数据：`DemoSensorSource`、`DemoFanController`，外加内存设置/不落盘历史/空自启/空单实例。离屏截图走这里。 |
| `Platform/PlatformServices.cs` | 组合根，演示模式与真实运行在此分叉。 |
| `UI/Panel/` | 面板空壳 `PanelView`。 |
| `UI/Settings/` | 设置空壳 `SettingsView`。 |
| `UI/Chrome/` | `ShellWindow`、主题字典 `Light.axaml` / `Dark.axaml`、全局样式 `GlobalStyles.axaml`。 |

## 约定

- 主题画笔只用 `DynamicResource` 引用；键名沿用 Windows 版 `Theme/*.xaml`，主题按 `ThemeVariant` 分桶。
- 设置路径：`$XDG_CONFIG_HOME/fanito/settings.json`；历史与日志：`$XDG_STATE_HOME/fanito/`；socket：`$XDG_RUNTIME_DIR/fanito.sock`。
- 命令行：`--version`、`--exit`、`--probe`、`--render-dir=<dir>`、`--demo`；`--tab` / `--mode` 预留。

## 构建

```
dotnet build src/Fanito.Linux/Fanito.Linux.csproj -c Release
```