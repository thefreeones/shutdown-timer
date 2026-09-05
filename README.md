# 定时关机助手 (Shutdown Timer Assistant)

> A lightweight Windows tool to schedule shutdown / restart / logoff / sleep with a modern dark UI. Single EXE, no installation, no dependencies beyond .NET Framework 4.x (built into Windows).

轻量级 Windows 定时关机工具：支持倒计时 / 指定时间 / 每天每周重复，可执行关机、重启、注销、睡眠。深色主题，单文件绿色运行。

## Features / 功能特性

- ⏱ 倒计时关机（分钟级）
- 🕐 指定时间关机（时:分，已过自动顺延次日）
- 🔁 重复计划：每天 / 每周（指定时间模式下可用，SYSTEM 后台看门狗托管，关机重启后照常执行）
- 🖥 操作类型：关机 / 重启 / 注销 / 睡眠
- 🖼 系统托盘常驻：安排后关窗即最小化到托盘，右键菜单可取消 / 退出，Tooltip 实时显示剩余时间
- ⏰ 到点前 30 秒置顶提醒（带提示音），可一键取消
- 📝 操作日志（`%LOCALAPPDATA%\ShutdownTimer\log.txt`）：记录安排 / 取消 / 执行
- 🎨 深色主题 + 高 DPI 自适应（PerMonitorV2，150% 缩放下文字清晰）
- 🔒 单实例互斥，selftest 自检（`-selftest`）

## Screenshot / 截图

![screenshot](docs/screenshot.png)

## Usage / 使用说明

1. 双击 `定时关机助手.exe`（或从 Release 解压）
2. 选择「倒计时关机」输入分钟数，或「指定时间关机」输入时:分
3. 选择操作类型（关机 / 重启 / 注销 / 睡眠）
4. 需要时选择重复（每天 / 每周）
5. 点击「安排关机」，安排后可直接关闭窗口（最小化到托盘）

命令行参数：

```
定时关机助手.exe -selftest    # 运行自检，结果写入 %TEMP%\shutdown-timer-selftest.txt
定时关机助手.exe -diag         # 环境诊断，结果写入 %TEMP%\shutdown-timer-diag.txt（排查锁屏问题用）
定时关机助手.exe -version     # 显示版本信息
```

## Notes / 注意事项

- **关机 / 重启（不重复）**：注册一次性计划任务（Task Scheduler COM + XML，绝对时刻触发）到点立即执行，程序退出后依然生效。不用系统级 `shutdown /t` 倒计时——Win11 会弹「即将注销你的登录」固定通知（`/s` 实际是关机，该文案是微软对 "signed out" 的错误本地化，无法修改）；到点立即执行则无系统通知，倒计时与提醒由程序内显示
- **注销 / 睡眠**：`shutdown` 的 `/l` `/h` 参数不支持延迟，由程序到点触发，**需要程序保持运行**（托盘常驻即可）
- **重复计划（每天 / 每周）**：由 SYSTEM 看门狗托管（见下），**关机重启后照常执行，无需软件运行**。取消 = 软件内点「取消关机」即可，无需提权
- 到点前 30 秒提醒仅在程序运行时有效；若程序未运行，计划任务仍会按时执行
- **锁屏也能执行（v1.3 看门狗架构）**：Windows 桌面被锁定后，从【用户会话】发起的关机（shutdown.exe / ExitWindowsEx / InitiateSystemShutdownEx）会被系统拒绝——这是 v1.0/v1.1/v1.2 锁屏失效的真正根因。因此关机/重启改由一个以 **SYSTEM（LocalSystem）** 身份运行、每分钟触发一次的看门狗计划任务 `ShutdownTimerWatchdog` 执行：锁屏（Win+L）、程序退出、重启电脑、甚至用户完全注销后都能到点关机
- 首次使用：点「安排关机」（关机/重启）时会弹一次 UAC 授权以注册看门狗（仅一次，COM 注册 SYSTEM 任务，schtasks 兜底）；拒绝注册则锁屏时无法自动关机。执行误差 ≤1 分钟；若电脑处于睡眠/关机错过设定时刻超 3 分钟，不补执行（避免唤醒后突然关机）
- 注销 / 睡眠类操作需要交互会话：一次性由程序到点触发，需程序运行；重复（每天/每周）会注册用户级计划任务，程序退出后仍执行
- 日志与状态文件位于 `%LOCALAPPDATA%\ShutdownTimer\`（state.txt 为当前计划，log.txt 为操作日志，heartbeat.txt 为看门狗心跳——SYSTEM 任务每分钟运行都会更新，主程序以心跳新鲜度判断锁屏执行器是否健康）

## Build / 构建

环境：Windows + .NET Framework 4.x（系统自带 csc.exe，无需 Visual Studio）

```
build.bat
```

或手动编译：

```
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" ^
  -nologo -target:winexe -optimize+ -codepage:65001 ^
  -win32icon:shutdown-timer.ico -win32manifest:app.manifest ^
  -out:定时关机助手.exe ^
  -r:System.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:Microsoft.CSharp.dll ^
  ShutdownTimer.cs
```

> 注：`-codepage:65001` 用于正确解析 UTF-8 中文源码；`app.manifest` 声明了 PerMonitorV2 DPI 感知。

## Files / 文件说明

| 文件 | 说明 |
|------|------|
| `ShutdownTimer.cs` | 全部源码（单文件，约 2400 行） |
| `app.manifest` | DPI 感知 + Win10 兼容声明 |
| `shutdown-timer.ico` | 程序图标 |
| `build.bat` | 一键构建脚本 |
| `docs/` | 文档与截图 |
| `legacy/` | 旧版 PowerShell CLI 脚本（GUI 出现前的第一代实现，仅供参考） |

## Technical / 技术要点

- 纯 WinForms，无设计器，控件全部自绘（圆角卡片 / 按钮 / 单选钮 / 数字输入框）
- 高 DPI：PerMonitorV2 + `GetDpiForWindow` 手动缩放布局（.NET 4.0 下 `DeviceDpi` 恒为 96 的坑见代码注释）
- 自绘单选钮必须继承 `Control` 而非 `RadioButton`——RadioButton 基类不完全支持 UserPaint，系统默认绘制会与自绘叠加导致文字重影
- 自绘控件的"不可选"状态不要用 `Control.Enabled=false`——禁用态会被系统叠加约 35% 灰色滤镜，导致灰字几乎不可见；改用自定义 `Available` 属性自己控制颜色
- 关机/重启由 **SYSTEM 看门狗计划任务**执行（锁屏/注销均可）：注册时以 COM + XML 创建每分钟触发、以 LocalSystem（S-1-5-18）运行的 `ShutdownTimerWatchdog`（Command/Arguments 分离，规避 schtasks `/tr` 引号嵌套解析缺陷；schtasks 仅作 fallback；注册需一次 UAC）。用户数据目录随任务命令行固化——SYSTEM 会话的 %LOCALAPPDATA% 指向 systemprofile，不能用来找用户数据。到点判断纯程序内实现：读 `state.txt` → 到点执行 `shutdown /s|/r /t 0`，每分钟误差 ≤1 分钟
- 看门狗健康检查用**心跳文件**而非任务查询：普通权限进程对「SYSTEM + HighestAvailable」任务的查询会被拒绝/隐藏（schtasks 拒绝访问 / COM E_ACCESSDENIED / CIM 不可见——实测），所以 SYSTEM 任务每次运行写 `heartbeat.txt` 时间戳，主程序以「心跳 5 分钟内新鲜 + exe 路径匹配」判断锁屏执行器就绪

## License / 开源协议

[MIT](LICENSE)

---

**English summary**: Single-file C# WinForms utility. Schedule shutdown/restart/logoff/sleep by countdown or at a specific time, with daily/weekly repeat, tray residency, pre-shutdown reminder, and a fully custom dark UI. MIT licensed.
