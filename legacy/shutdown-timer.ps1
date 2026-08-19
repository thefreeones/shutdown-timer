#Requires -Version 5.1
<#
.SYNOPSIS
    电脑定时关机助手（Windows）

.DESCRIPTION
    一个轻量的定时关机工具，无需管理员权限，使用系统自带的 shutdown 命令实现。
    支持：
      1. 倒计时关机：N 分钟后自动关机
      2. 指定时间关机：在某个时刻（如 23:00）自动关机，时间已过则顺延到明天
      3. 随时取消已计划的关机
    直接运行进入交互菜单；也可以带参数一键设置。

.PARAMETER Minutes
    多少分钟后关机（正整数）。

.PARAMETER At
    关机时刻，24 小时制，如 23:00 或 23:00:30。

.PARAMETER Cancel
    取消已计划的关机。

.PARAMETER Status
    查看当前计划。

.PARAMETER Watch
    设置后停留在倒计时界面（按 C 取消关机，按 Q 退出倒计时但保留计划）。

.PARAMETER DryRun
    只预览将安排的关机时间，不真正执行（可用于测试）。

.EXAMPLE
    .\shutdown-timer.ps1
    打开交互菜单。

.EXAMPLE
    .\shutdown-timer.ps1 -Minutes 30
    30 分钟后关机。

.EXAMPLE
    .\shutdown-timer.ps1 -At 23:00
    今晚 23:00 关机（若已过则明天 23:00）。

.EXAMPLE
    .\shutdown-timer.ps1 -Cancel
    取消定时关机。

.EXAMPLE
    .\shutdown-timer.ps1 -Status
    查看当前计划。

.EXAMPLE
    .\shutdown-timer.ps1 -Minutes 60 -DryRun
    预览 60 分钟后关机的安排，不真正执行。
#>
[CmdletBinding()]
param(
    [int]$Minutes,
    [string]$At,
    [switch]$Cancel,
    [switch]$Status,
    [switch]$Watch,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

# 控制台 UTF-8 输出，避免中文乱码
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

# 状态文件：记录本脚本安排的关机计划（用于 -Status / 菜单显示）
$baseDir = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { $env:TEMP }
$StateDir  = Join-Path $baseDir 'ShutdownTimer'
$StateFile = Join-Path $StateDir 'state.json'

function Read-Plan {
    if (-not (Test-Path -LiteralPath $StateFile)) { return $null }
    try {
        return Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

function Save-Plan {
    param([datetime]$Target)
    if (-not (Test-Path -LiteralPath $StateDir)) {
        New-Item -ItemType Directory -Path $StateDir -Force | Out-Null
    }
    $plan = [ordered]@{
        PlannedLocal = $Target.ToString('yyyy-MM-dd HH:mm:ss')
    }
    $plan | ConvertTo-Json | Set-Content -LiteralPath $StateFile -Encoding UTF8
}

function Remove-Plan {
    if (Test-Path -LiteralPath $StateFile) { Remove-Item -LiteralPath $StateFile -Force }
}

function Format-Duration {
    param([int]$Seconds)
    if ($Seconds -lt 0) { $Seconds = 0 }
    $h = [int][math]::Floor($Seconds / 3600)
    $m = [int][math]::Floor(($Seconds % 3600) / 60)
    $s = $Seconds % 60
    return ('{0} 小时 {1} 分钟 {2} 秒' -f $h, $m, $s)
}

function Show-Status {
    $plan = Read-Plan
    if ($null -ne $plan -and $plan.PlannedLocal) {
        try {
            $target = [datetime]::ParseExact($plan.PlannedLocal, 'yyyy-MM-dd HH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture)
        } catch {
            Write-Host '状态文件损坏，已忽略。' -ForegroundColor DarkGray
            return
        }
        if ($target -gt (Get-Date)) {
            $remain = [int](($target - (Get-Date)).TotalSeconds)
            Write-Host ('当前计划：{0} 关机' -f $target.ToString('yyyy-MM-dd HH:mm:ss')) -ForegroundColor Yellow
            Write-Host ('剩余时间：{0}' -f (Format-Duration $remain)) -ForegroundColor Yellow
            Write-Host '（本计划由本脚本记录；若曾手动用 shutdown /a 取消，则可能已失效）' -ForegroundColor DarkGray
        } else {
            Write-Host ('状态文件显示曾有 {0} 的关机计划（应已执行）。' -f $plan.PlannedLocal) -ForegroundColor DarkGray
        }
    } else {
        Write-Host '当前没有本脚本设置的待执行关机计划。' -ForegroundColor DarkGray
    }
}

function Resolve-TargetTime {
    param([string]$Text)
    $parts = $Text -split ':'
    if ($parts.Count -lt 2 -or $parts.Count -gt 3) {
        Write-Host ('时间格式不正确：{0}（示例：23:00 或 23:00:30）' -f $Text) -ForegroundColor Red
        return $null
    }
    $h = $parts[0] -as [int]
    $m = $parts[1] -as [int]
    $s = 0
    if ($parts.Count -eq 3) { $s = $parts[2] -as [int] }
    if ($null -eq $h -or $null -eq $m -or $null -eq $s -or
        $h -lt 0 -or $h -gt 23 -or $m -lt 0 -or $m -gt 59 -or $s -lt 0 -or $s -gt 59) {
        Write-Host ('时间无效：{0}（时 0-23，分、秒 0-59）' -f $Text) -ForegroundColor Red
        return $null
    }
    $target = Get-Date -Hour $h -Minute $m -Second $s
    if ($target -le (Get-Date)) {
        $target = $target.AddDays(1)
        Write-Host ('（{0} 已经过了，自动顺延到明天 {1}）' -f $Text, $target.ToString('HH:mm:ss')) -ForegroundColor DarkYellow
    }
    return $target
}

function Invoke-Cancel {
    $null = & shutdown.exe /a 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host '✔ 已取消定时关机。' -ForegroundColor Green
    } else {
        Write-Host '没有检测到待执行的关机计划（可能已执行，或不是由本脚本安排的）。' -ForegroundColor DarkGray
    }
    Remove-Plan
}

function Show-Countdown {
    param([datetime]$Target)
    Write-Host ''
    Write-Host '倒计时中（按 C 取消关机，按 Q 退出倒计时但保留计划，Ctrl+C 强制退出脚本）：' -ForegroundColor Cyan
    while ($true) {
        $remain = [int](($Target - (Get-Date)).TotalSeconds)
        if ($remain -le 0) {
            Write-Host '到时间了，系统即将关机！' -ForegroundColor Magenta
            break
        }
        $h = [int][math]::Floor($remain / 3600)
        $m = [int][math]::Floor(($remain % 3600) / 60)
        $s = $remain % 60
        Write-Host ('剩余 {0:00}:{1:00}:{2:00}   `r' -f $h, $m, $s) -NoNewline
        Start-Sleep -Seconds 1

        $keyAvailable = $false
        try { $keyAvailable = [Console]::KeyAvailable } catch { }
        if ($keyAvailable) {
            try {
                $key = [Console]::ReadKey($true)
                if ($key.Key -eq [ConsoleKey]::C) {
                    $null = & shutdown.exe /a 2>&1
                    Remove-Plan
                    Write-Host "`n已取消关机计划。" -ForegroundColor Yellow
                    return
                }
                if ($key.Key -eq [ConsoleKey]::Q) {
                    Write-Host "`n已退出倒计时（关机计划保留）。" -ForegroundColor DarkGray
                    return
                }
            } catch { }
        }
    }
}

function Invoke-ShutdownSchedule {
    param([datetime]$Target, [switch]$Watch, [switch]$DryRun)

    $seconds = [int][math]::Ceiling((($Target - (Get-Date)).TotalSeconds))
    if ($seconds -le 0) {
        Write-Host '目标时间已过，请重新设置。' -ForegroundColor Red
        return
    }
    if ($seconds -gt 315360000) {
        Write-Host '目标时间超过系统支持的 10 年上限，无法设置。' -ForegroundColor Red
        return
    }

    if ($DryRun) {
        Write-Host ''
        Write-Host ('（模拟）将安排关机：{0}' -f $Target.ToString('yyyy-MM-dd HH:mm:ss')) -ForegroundColor Cyan
        Write-Host ('（模拟）剩余时间：{0}' -f (Format-Duration $seconds)) -ForegroundColor Cyan
        return
    }

    $out = & shutdown.exe /s /t $seconds 2>&1
    if ($LASTEXITCODE -eq 1190) {
        # 系统已存在别的关机计划，先取消再重试
        Write-Host '检测到旧的关机计划，正在取消并重新安排……' -ForegroundColor DarkYellow
        $null = & shutdown.exe /a 2>&1
        $out = & shutdown.exe /s /t $seconds 2>&1
    }
    if ($LASTEXITCODE -ne 0) {
        Write-Host ('设置失败（退出码 {0}）：{1}' -f $LASTEXITCODE, ($out -join ' ')) -ForegroundColor Red
        return
    }

    Save-Plan -Target $Target
    Write-Host ''
    Write-Host ('✔ 已安排关机：{0}' -f $Target.ToString('yyyy-MM-dd HH:mm:ss')) -ForegroundColor Green
    Write-Host ('  剩余时间：{0}' -f (Format-Duration $seconds)) -ForegroundColor Green
    Write-Host '  如需取消：运行 shutdown /a，或重新运行本脚本选“取消定时关机”。' -ForegroundColor DarkGray

    if ($Watch) { Show-Countdown -Target $Target }
}

function Show-Menu {
    Write-Host ''
    Write-Host '============================================' -ForegroundColor Cyan
    Write-Host '          电脑定时关机助手' -ForegroundColor Cyan
    Write-Host '============================================' -ForegroundColor Cyan
    Show-Status
    Write-Host ''
    Write-Host '  [1] 倒计时关机（N 分钟后）' -ForegroundColor White
    Write-Host '  [2] 指定时间关机（如 23:00）' -ForegroundColor White
    Write-Host '  [3] 取消定时关机' -ForegroundColor White
    Write-Host '  [4] 查看当前计划' -ForegroundColor White
    Write-Host '  [0] 退出' -ForegroundColor White
    Write-Host ''
    return Read-Host '  请输入编号'
}

function Main-Interactive {
    while ($true) {
        $choice = Show-Menu
        switch ($choice) {
            '1' {
                $minsText = Read-Host '  请输入分钟数（如 30）'
                $n = $minsText -as [int]
                if ($null -eq $n -or $n -lt 1) {
                    Write-Host '  输入无效，请输入正整数分钟数。' -ForegroundColor Red
                } else {
                    Invoke-ShutdownSchedule -Target (Get-Date).AddMinutes($n) -Watch
                }
            }
            '2' {
                $atText = Read-Host '  请输入关机时间（24 小时制，如 23:00）'
                $target = Resolve-TargetTime -Text $atText
                if ($null -ne $target) { Invoke-ShutdownSchedule -Target $target }
            }
            '3' { Invoke-Cancel }
            '4' { Show-Status }
            '0' {
                Write-Host '再见！' -ForegroundColor Cyan
                return
            }
            default { Write-Host '  无效选择。' -ForegroundColor Red }
        }
        Write-Host ''
        $null = Read-Host '  按回车键继续……'
    }
}

# ---------------- 主入口 ----------------
$hasMinutes = $PSBoundParameters.ContainsKey('Minutes')
$hasAt = $PSBoundParameters.ContainsKey('At')

if (($hasMinutes -and $hasAt) -or
    (($hasMinutes -or $hasAt) -and ($Cancel -or $Status))) {
    Write-Host '错误：-Minutes / -At / -Cancel / -Status 只能同时使用其中一个。' -ForegroundColor Red
    exit 1
}
if ($DryRun -and -not ($hasMinutes -or $hasAt)) {
    Write-Host '错误：-DryRun 需要配合 -Minutes 或 -At 使用。' -ForegroundColor Red
    exit 1
}

if ($Status) { Show-Status; exit 0 }
if ($Cancel) { Invoke-Cancel; exit 0 }

if ($hasMinutes) {
    if ($Minutes -lt 1) {
        Write-Host '错误：分钟数必须大于 0。' -ForegroundColor Red
        exit 1
    }
    Invoke-ShutdownSchedule -Target (Get-Date).AddMinutes($Minutes) -Watch:$Watch -DryRun:$DryRun
    exit 0
}

if ($hasAt) {
    if (-not $At) {
        Write-Host '错误：时间不能为空，示例：-At 23:00' -ForegroundColor Red
        exit 1
    }
    $target = Resolve-TargetTime -Text $At
    if ($null -eq $target) { exit 1 }
    Invoke-ShutdownSchedule -Target $target -Watch:$Watch -DryRun:$DryRun
    exit 0
}

Main-Interactive

