#Requires -Version 5.1
<#
.SYNOPSIS
    OSS 快捷上传工具 —— 开发环境一键安装脚本

.DESCRIPTION
    本项目是 Windows 桌面程序 (WPF)，编译和打包只依赖 .NET SDK 一个东西。
    不需要 Visual Studio，不需要签名证书，不需要额外的打包工具。

    脚本会做四件事：
      1. 自检当前环境（Windows 版本 / 已有 SDK）
      2. 通过 winget 安装 .NET SDK（失败则回退到微软官方安装脚本）
      3. 刷新当前会话的 PATH
      4. 验证 WPF 编译能力是否就绪

.EXAMPLE
    # 推荐：右键 PowerShell -> 以管理员身份运行，然后执行
    powershell -ExecutionPolicy Bypass -File .\scripts\install-dev-env.ps1

.NOTES
    脚本可重复执行，已安装则自动跳过。
#>

[CmdletBinding()]
param(
    # 目标 .NET 主版本号（10 = 当前 LTS，支持到 2028-11）
    [int]$MajorVersion = 10,

    # 即使已安装也强制重新安装
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference    = 'SilentlyContinue'   # 让 Invoke-WebRequest 快很多

# ----------------------------------------------------------------------
# 输出辅助
# ----------------------------------------------------------------------
function Write-Step { param($m) Write-Host "`n==> $m" -ForegroundColor Cyan }
function Write-Ok   { param($m) Write-Host "    [ OK ] $m" -ForegroundColor Green }
function Write-Note { param($m) Write-Host "    [注意] $m" -ForegroundColor Yellow }
function Write-Fail { param($m) Write-Host "    [失败] $m" -ForegroundColor Red }

# ----------------------------------------------------------------------
# 工具函数
# ----------------------------------------------------------------------
function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object Security.Principal.WindowsPrincipal($id)
    return $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# 刷新当前 PowerShell 会话的 PATH，免得装完还要重开窗口
function Update-SessionPath {
    $machine  = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user     = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = ($machine, $user | Where-Object { $_ }) -join ';'
}

# 返回已安装的 SDK 主版本号数组，如 @(8, 10)
function Get-InstalledSdkMajors {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return @() }
    try { $lines = & dotnet --list-sdks 2>$null } catch { return @() }
    $result = @()
    foreach ($line in $lines) {
        if ($line -match '^(\d+)\.') { $result += [int]$Matches[1] }
    }
    return ($result | Sort-Object -Unique)
}

# ----------------------------------------------------------------------
# 1. 环境自检
# ----------------------------------------------------------------------
Write-Host ""
Write-Host "======================================================"
Write-Host "  OSS 快捷上传工具 —— 开发环境安装"
Write-Host "======================================================"

Write-Step "检查当前环境"

$osVersion = [Environment]::OSVersion.Version
Write-Host "    Windows     : $osVersion"
Write-Host "    PowerShell  : $($PSVersionTable.PSVersion)"
Write-Host "    架构        : $env:PROCESSOR_ARCHITECTURE"

if ($osVersion.Build -ge 22000) {
    Write-Note "检测到 Windows 11：右键菜单项会被折叠进【显示更多选项】，这是系统行为，属预期"
}

if (Test-Admin) {
    Write-Ok "当前是管理员权限"
} else {
    Write-Note "当前非管理员权限，安装时会弹出 UAC 授权框，点【是】即可"
}

# ----------------------------------------------------------------------
# 2. 检查是否已装
# ----------------------------------------------------------------------
Write-Step "检查 .NET SDK"

$majors = Get-InstalledSdkMajors
if ($majors.Count -gt 0) {
    Write-Host "    已安装的 SDK 主版本: $($majors -join ', ')"
} else {
    Write-Host "    未检测到任何 .NET SDK"
}

$needInstall = $true
if (($majors -contains $MajorVersion) -and (-not $Force)) {
    Write-Ok ".NET SDK $MajorVersion 已安装，跳过安装步骤（加 -Force 可强制重装）"
    $needInstall = $false
}

# ----------------------------------------------------------------------
# 3. 安装
# ----------------------------------------------------------------------
if ($needInstall) {

    $installed = $false

    # --- 方式 A: winget（优先，装到 C:\Program Files\dotnet 并自动配好 PATH）---
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        $pkgId = "Microsoft.DotNet.SDK.$MajorVersion"
        Write-Step "通过 winget 安装 $pkgId"
        Write-Host "    （首次安装约 200-300MB，请耐心等待）"

        try {
            winget install --id $pkgId --exact --source winget `
                           --accept-package-agreements --accept-source-agreements
            # winget 退出码: 0 成功, -1978335189 已是最新版
            if ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq -1978335189) {
                $installed = $true
                Write-Ok "winget 安装完成"
            } else {
                Write-Note "winget 返回退出码 $LASTEXITCODE，改用官方安装脚本重试"
            }
        } catch {
            Write-Note "winget 执行异常：$($_.Exception.Message)"
        }
    } else {
        Write-Note "未找到 winget，改用官方安装脚本"
    }

    # --- 方式 B: 微软官方 dotnet-install.ps1（兜底）---
    if (-not $installed) {
        Write-Step "通过微软官方脚本安装 .NET SDK $MajorVersion"

        $installDir = Join-Path $env:ProgramFiles 'dotnet'
        $scriptPath = Join-Path $env:TEMP 'dotnet-install.ps1'

        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' `
                              -OutFile $scriptPath -UseBasicParsing
            Write-Ok "已下载安装脚本"

            & $scriptPath -Channel "$MajorVersion.0" -InstallDir $installDir
            $installed = $true
            Write-Ok "官方脚本安装完成 -> $installDir"

            # 官方脚本不会写系统 PATH，这里补上
            $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
            if ($machinePath -notlike "*$installDir*") {
                if (Test-Admin) {
                    [Environment]::SetEnvironmentVariable(
                        'Path', "$machinePath;$installDir", 'Machine')
                    Write-Ok "已把 $installDir 加入系统 PATH"
                } else {
                    Write-Note "无管理员权限，无法写入系统 PATH，请手动添加：$installDir"
                }
            }
        } catch {
            Write-Fail "安装失败：$($_.Exception.Message)"
            Write-Host ""
            Write-Host "    请手动下载安装：https://dotnet.microsoft.com/download/dotnet/$MajorVersion.0"
            Write-Host "    注意选择 [SDK]，不要选 [Runtime]。"
            exit 1
        }
    }

    Update-SessionPath
}

# ----------------------------------------------------------------------
# 4. 验证
# ----------------------------------------------------------------------
Write-Step "验证安装结果"

Update-SessionPath
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Fail "找不到 dotnet 命令。请关闭并重新打开 PowerShell 后再次运行本脚本验证。"
    exit 1
}

Write-Host "    dotnet 版本 : $(& dotnet --version)"
Write-Host "    已安装 SDK  :"
& dotnet --list-sdks | ForEach-Object { Write-Host "      $_" }

# 关键检查：WPF 依赖 WindowsDesktop 运行时/目标包，缺了就编译不了
$hasDesktop = (& dotnet --list-runtimes) -match 'Microsoft\.WindowsDesktop\.App'
if ($hasDesktop) {
    Write-Ok "WindowsDesktop 运行时就绪，WPF 可正常编译"
} else {
    Write-Fail "缺少 Microsoft.WindowsDesktop.App，WPF 将无法编译"
    Write-Host "    请确认安装的是 [.NET SDK] 而非 [ASP.NET Core Runtime]。"
    exit 1
}

$majorsAfter = Get-InstalledSdkMajors
if (-not ($majorsAfter -contains $MajorVersion)) {
    Write-Note "未检测到 SDK $MajorVersion（当前: $($majorsAfter -join ', ')）"
    Write-Note "如果版本较低，请检查 global.json 或重新运行本脚本"
}

# ----------------------------------------------------------------------
# 完成
# ----------------------------------------------------------------------
Write-Host ""
Write-Host "======================================================" -ForegroundColor Green
Write-Host "  环境就绪" -ForegroundColor Green
Write-Host "======================================================" -ForegroundColor Green
Write-Host ""
Write-Host "  接下来可以："
Write-Host ""
Write-Host "    调试运行 : dotnet run --project src\OssQuickUpload"
Write-Host "    编译打包 : .\scripts\publish.ps1"
Write-Host ""
Write-Host "  打包产物会输出到 dist\ 目录，是一个独立的 exe，"
Write-Host "  同事的电脑无需安装 .NET 运行时，拷过去直接双击即可使用。"
Write-Host ""
