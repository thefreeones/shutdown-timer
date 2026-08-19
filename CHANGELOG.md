# Changelog

## [1.0.0] - 2026-08-19

首个开源版本。

### Added
- 操作类型选择：关机 / 重启 / 注销 / 睡眠
- 系统托盘常驻：关窗最小化到托盘、托盘右键菜单（显示主窗口 / 取消定时操作 / 关于 / 退出）、Tooltip 实时剩余时间
- 到点前 30 秒置顶提醒（带提示音，可一键取消）
- 重复计划：每天 / 每周 + 星期几选择器（指定时间模式下可用），通过 Windows 计划任务（schtasks）实现，关机重启后照常执行
- 操作日志（%LOCALAPPDATA%\ShutdownTimer\log.txt）
- 版本信息与关于对话框（-version 参数）
- README / LICENSE (MIT) / build.bat / CHANGELOG

### Changed
- 修复单选按钮不自绘重叠问题（RadioButton 基类 UserPaint 不完整，改为继承 Control 自绘）
- 修复单选按钮互斥（此前两个模式可同时选中）
- 自绘控件的"不可选"状态改用自定义 Available 属性（Control.Enabled 禁用态会被系统叠加灰色滤镜导致灰字不可见）
- state 文件升级为 v4（时间 / 操作类型 / 重复 / 星期几），兼容旧格式
- 深色主题全面自绘，无系统控件残留

### Fixed
- 关机方式文字重叠（双重绘制）根因修复
- 重复计划从"程序内 Timer 触发"改为系统计划任务，修复关机重启后计划失效的缺陷
