# Fanito.Linux

Linux 版（Avalonia 11.3.24 / net10.0）。面板、图表、设置页、托盘、hwmon 传感器与风扇读写都已实现；
用户文档见仓库根目录的 [README](../../README.md)。

## 目录分工

| 目录 | 内容 |
| --- | --- |
| `Core/` | 数据模型（`SensorSnapshot`、`FanState`、`HistoryPoint`）、设置模型、`AppPaths`、`AtomicFile`、六个接口、命令行解析。字段名与 JSON 键和 Windows 版对齐。 |
| `Platform/Linux/` | Linux 实现：`LinuxSensorSource`（/proc + hwmon + RAPL + power_supply + `/proc/net/dev` + `/proc/diskstats` + DRM）、`LinuxFanController`（pwmN/pwmN_enable、platform_profile 兜底、只读降级）、`LinuxSettingsStore`、`LinuxHistoryStore`、`LinuxAutoStart`、`LinuxSingleInstance`（lock + UDS）。 |
| `Platform/Demo/` | 确定性假数据：`DemoSensorSource`、`DemoFanController`，温度/风扇只由 tick 决定，离屏截图走这里。 |
| `Platform/PlatformServices.cs` | 组合根，演示模式与真实运行在此分叉。 |
| `UI/Panel/` | 面板 `PanelView`：四档自适应布局、统计卡、Top 进程、底部悬停信息。 |
| `UI/Charts/` | `HistoryChart`（折线 + 渐变填充）、`Sparkline`、`LegendDot`。 |
| `UI/Settings/` | 设置页与托盘（Linux 无可靠 TrayIcon 时退化为单实例 + `.desktop` 启动器）。 |
| `UI/Chrome/` | `PanelWindow`（真实主窗口，宿主 `PanelView`）、主题字典 `Light.axaml` / `Dark.axaml`、细滚动条 `ThinScrollBar.axaml`、`ThemeManager`。 |

`JsonSettingsStore`、`JsonHistoryStore`、`DesktopAutoStart`、`UnixSocketSingleInstance` 是兼容外壳，
内部委托给对应的真实实现（`LinuxSettingsStore` / `LinuxHistoryStore` / `LinuxAutoStart` / `LinuxSingleInstance`），
组合根不再接线到任何会抛 `NotImplementedException` 的桩。

## 约定

- 主题画刷只用 `DynamicResource` 引用，键名只有 18 个（见 `UI/Chrome/Light.axaml`），不要在控件里写死颜色。
- 路径：
  - 设置 `$XDG_CONFIG_HOME/fanito/settings.json`（目录与文件 0700 / 0600）；
  - 历史 `$XDG_STATE_HOME/fanito/thermal-history.json`，日志 `$XDG_STATE_HOME/fanito/fanito.log`；
    升级后第一次读新路径时，若旧位置 `$XDG_DATA_HOME/fanito/history.json` 存在会读入并写回新路径（旧文件保留）；
  - socket `$XDG_RUNTIME_DIR/fanito.sock`，`XDG_RUNTIME_DIR` 缺失或不可信（相对路径、组/其他可写，如 `/tmp`）时
    统一回退 `~/.cache/fanito`。`--probe` 打印的就是运行时实际使用的值。
- 落盘统一走 `Core/AtomicFile`：同目录临时文件（pid + Guid）→ `Flush(flushToDisk)` → `rename` 覆盖 → fsync 目录。
  设置与历史都不会留下半个 JSON；目标位置的符号链接会被 rename 替换，不会被写穿。
- 命令行：`--version`、`--exit`、`--probe`、`--render-dir=<dir>`、`--demo`、`--tray`；
  再次启动时 `--tab=...` 转发给已运行实例并打开设置页，`--mode=Auto|Quiet|Balanced|Strong|Manual`
  （也接受 `performance`，映射到 `Strong`）先在首个实例上应用档位再显示面板。
  `--exit` 找到运行中的实例返回 0，否则返回 1（不再返回 3）。
- 单实例：`fanito.lock` 用 `flock`（`FileShare.None`）+ `fanito.sock`。运行期目录必须是本用户私有的 0700 目录；
  锁文件 0600、打开前拒绝符号链接；socket 路径超长时回落到 `/tmp/fanito-<uid>-<hash>`，
  目录不是自己建的（chmod 失败）就拒绝启动；accept 后按 `SO_PEERCRED` 校验对端 uid；退出只删 socket，保留 lock。
- 风扇写入靠 udev 给 `pwm1` / `pwm1_enable` 的组权限，程序本身不提权；写不进去就只读并说明原因。
  只读原因按后端分开记录（hwmon / platform_profile），每次真正写入前重新探测权限，
  瞬时失败恢复后无需重启进程；交还时优先恢复启动时读到的 `platform_profile`。
- 设置里的 `HwmonPath` 可指定 hwmon 目录，优先级低于构造参数与环境变量
  `FANITO_HWMON_PATH` / `FANITO_HWMON`；hwmon 路径只接受 `/sys` 下的目录，
  `/sys/class/hwmon/hwmonN` 这类符号链接会先解析到真实路径再校验前缀。
- 历史里的 `FanValues` 统一是每路风扇的转速（`fanN_input`，rpm）；没有 `fanN_input` 的通道退回
  `pwmN` 的百分比并带 `FanValuesArePercent` 标记，风扇图在全部通道都没有转速时才按 0–100 画。

## 运行时

- `App` 创建 `PanelWindow`（内容就是 `PanelView`），按设置里的刷新间隔采样、写历史、刷新面板；
  关闭窗口只隐藏。
- `SettingsRuntime.Start` 接上托盘、超限提醒与风扇仲裁定时器；托盘「显示面板 / 设置 / 退出」与
  第二次启动转发的 `show` / `settings` 都通过 `SingleInstanceRouter.Handle` 路由。
- 采样失败连续 3 次才在面板上显示错误条；提醒与仲裁的异常只记录到各自状态，不会以未观察异常结束进程。

## 构建与自检

```
dotnet build src/Fanito.Linux/Fanito.Linux.csproj -c Release
dotnet src/Fanito.Linux/bin/Release/net10.0/fanito.dll --probe          # 打印运行时、真实路径与 hwmon 属性
dotnet src/Fanito.Linux/bin/Release/net10.0/fanito.dll --demo --render-dir=docs   # 离屏出图，不开窗口
```

`--probe` 会额外打印 `/sys/class/hwmon` 下每个目录的 name 与 temp/fan/power 属性，
`[rw]` 是「当前用户实际能否读写」的打开结果（不是只看 mode 位）。

`--render-dir` 用 Avalonia.Headless + Skia 渲染，Windows 上也能跑（同一份 UI 代码）。
出图文件名与 Windows 版同一套规则：Windows 的名字里插 `-linux`，深色沿用 `-dark` 后缀。

- 面板：`panel-linux.png`、`panel-linux-dark.png`、`panel-linux-two-columns.png`（两栏，`Layouts[3]`）
- 布局：`panel-linux-layout1.png`、`panel-linux-layout2.png`（更矮 / 最紧凑的一栏档）
- 矮屏滚动：`panel-linux-scroll.png`、`panel-linux-scroll-dark.png`（定高 420 DIP，ScrollViewer 出滚动条）、
  `panel-linux-scroll-narrow.png`（一栏 396 宽、同样 420 DIP）
- 设置：`settings-linux.png`、`settings-linux-dark.png`（单页，浅 / 深各一张）