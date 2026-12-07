<#
.SYNOPSIS
  检查本机是否具备运行 ProjTaskTool 的条件，缺什么直接说清楚。
.DESCRIPTION
  Agent 安装本技能后先跑这个脚本，全部 OK 再继续；有 FAIL 项就按提示补齐。
#>
$ErrorActionPreference = 'Continue'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$skillRoot = Split-Path -Parent $here
$ok = 0; $fail = 0; $warn = 0

function Result($level, $msg, $fix) {
    switch ($level) {
        'OK'   { Write-Host "[ OK ] $msg" -ForegroundColor Green; $script:ok++ }
        'WARN' { Write-Host "[WARN] $msg" -ForegroundColor Yellow; $script:warn++ }
        'FAIL' { Write-Host "[FAIL] $msg" -ForegroundColor Red; $script:fail++ }
    }
    if ($fix) { Write-Host "       -> $fix" -ForegroundColor Gray }
}

Write-Host "=== proj-task-register 环境检查 ===" -ForegroundColor Cyan
Write-Host ""

# 1. 配置文件
$cfgPath = Join-Path $here 'proj-defaults.json'
if (Test-Path $cfgPath) {
    Result 'OK' "找到配置文件 proj-defaults.json"
    # PowerShell 5.1 的 ConvertFrom-Json 读无 BOM 的 UTF-8 中文会失败，这里显式指定编码
    $cfg = [System.IO.File]::ReadAllText($cfgPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
} else {
    Result 'FAIL' "缺少 proj-defaults.json" "复制 proj-defaults.example.json 为 proj-defaults.json 并填写"
    $cfg = $null
}

# 2. Proj 程序目录
$baseDir = if ($cfg -and $cfg.base_dir) { $cfg.base_dir } else { 'D:\Proj' }
if (Test-Path (Join-Path $baseDir 'Proj.exe')) {
    Result 'OK' "找到 Proj.exe ($baseDir)"
} else {
    Result 'FAIL' "在 $baseDir 下没找到 Proj.exe" "确认 Proj 装在哪里，把该目录填进 proj-defaults.json 的 base_dir"
}

# 3. 必需依赖 DLL
$needDll = @('BLL.dll', 'Core.dll', 'MySql.Data.dll')
$missing = @()
foreach ($d in $needDll) { if (-not (Test-Path (Join-Path $baseDir $d))) { $missing += $d } }
if ($missing.Count -eq 0) {
    Result 'OK' "依赖 DLL 齐全 (BLL / Core / MySql.Data)"
} else {
    Result 'FAIL' ("缺少依赖: " + ($missing -join ', ')) "这些 DLL 随 Proj 程序一起安装，确认 base_dir 指向正确目录"
}

# 4. .NET Framework
$rel = $null
try { $rel = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction Stop).Release } catch {}
if ($rel -and $rel -ge 528040) {
    Result 'OK' "已装 .NET Framework 4.8 (Release=$rel)"
} elseif ($rel) {
    Result 'WARN' ".NET Framework 版本偏低 (Release=$rel)" "装 4.8 或更高"
} else {
    Result 'WARN' "读不到 .NET Framework 版本" "确认已装 4.8；工具本身可能仍能跑"
}

# 5. 工具本体
if (Test-Path (Join-Path $here 'ProjTaskTool.exe')) {
    Result 'OK' "找到 ProjTaskTool.exe"
} else {
    Result 'FAIL' "缺少 ProjTaskTool.exe" "重新克隆仓库，或用 build.ps1 重编译"
}

# 6. 数据库连通性（用工具自己的试运行做真实探测，不写库）
if ($cfg -and $fail -eq 0) {
    Write-Host ""
    Write-Host "--- 探测数据库连通性（试运行，不写库）---" -ForegroundColor Cyan
    $out = & (Join-Path $here 'ProjTaskTool.exe') --name "__env_check__" 2>&1 | Out-String
    if ($out -match '将登记的字段') {
        Result 'OK' "连上了工单库，能读到字典和默认值"
        if ($out -match '不在字典') {
            Result 'WARN' "配置里的人名不在 developer 字典" "检查 proj-defaults.json 的 oper / leader 是否写的是工单系统里的同事名"
        }
    } else {
        Result 'FAIL' "连不上工单库" "检查 proj-defaults.json 的 conn，或确认本机网络能访问 MySQL 服务器"
        Write-Host ""
        Write-Host ($out -split "`n" | Select-Object -First 5 | Out-String) -ForegroundColor DarkGray
    }
}

Write-Host ""
Write-Host "=== 结果: OK $ok / WARN $warn / FAIL $fail ===" -ForegroundColor Cyan
if ($fail -gt 0) {
    Write-Host "有 $fail 项未通过，先按上面的提示补齐再使用。" -ForegroundColor Red
    exit 1
} else {
    Write-Host "可以正常使用。试运行命令: .\ProjTaskTool.exe --name `"测试任务`"" -ForegroundColor Green
    exit 0
}