#Requires -Version 5.1
<#
.SYNOPSIS
    OSS 快捷上传工具 —— 编译打包脚本

.DESCRIPTION
    产出一个「单文件 + 自包含」的 exe：
      - 单文件   : 整个程序就一个 exe，没有一堆 dll
      - 自包含   : .NET 运行时打包在内，同事的电脑不用装任何东西
      - 已压缩   : 体积从 ~90MB 降到 ~40MB

    产物路径: dist\OssQuickUpload.exe
    分发方式: 把这个 exe 发给同事，双击运行即可（右键菜单注册走 HKCU，不需要管理员权限）

.EXAMPLE
    .\scripts\publish.ps1

.NOTES
    不启用 PublishTrimmed（裁剪）——WPF 大量依赖反射，裁剪后极易出现运行时崩溃，
    且崩溃点难以定位。用 40MB 换稳定性是划算的。
#>

[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    # 输出目录（相对于仓库根目录）
    [string]$OutDir = 'dist',

    # 若上一版程序正在运行（会锁住 exe），自动结束它而不是报错退出
    [switch]$StopRunning
)

$ErrorActionPreference = 'Stop'

function Write-Step { param($m) Write-Host "`n==> $m" -ForegroundColor Cyan }
function Write-Ok   { param($m) Write-Host "    [ OK ] $m" -ForegroundColor Green }
function Write-Fail { param($m) Write-Host "    [失败] $m" -ForegroundColor Red }

# 刚装完 SDK 还没重开终端时，当前会话的 PATH 里可能还没有 dotnet，
# 所以除了 PATH 也去标准安装位置找一遍。
function Resolve-Dotnet {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    return $null
}

# 仓库根目录 = 本脚本所在目录的上一级
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

Write-Host ""
Write-Host "======================================================"
Write-Host "  OSS 快捷上传工具 —— 编译打包"
Write-Host "======================================================"

# ----------------------------------------------------------------------
# 1. 前置检查
# ----------------------------------------------------------------------
Write-Step "检查 .NET SDK"

$dotnet = Resolve-Dotnet
if (-not $dotnet) {
    Write-Fail "找不到 dotnet 命令，请先运行 .\scripts\install-dev-env.ps1"
    exit 1
}
Write-Ok "dotnet $(& $dotnet --version)  ($dotnet)"

if (-not ((& $dotnet --list-runtimes) -match 'Microsoft\.WindowsDesktop\.App')) {
    Write-Fail "缺少 WindowsDesktop 运行时，WPF 无法编译。请运行 .\scripts\install-dev-env.ps1"
    exit 1
}

# ----------------------------------------------------------------------
# 2. 定位主项目
# ----------------------------------------------------------------------
Write-Step "定位 WPF 主项目"

$projects = Get-ChildItem -Path $repoRoot -Filter '*.csproj' -Recurse -File |
            Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

if ($projects.Count -eq 0) {
    Write-Fail "未找到任何 .csproj。代码还没创建？"
    exit 1
}

# 优先挑带 <UseWPF>true</UseWPF> 的项目，避免误选到测试工程
$target = $projects | Where-Object {
    (Get-Content $_.FullName -Raw) -match '<UseWPF>\s*true\s*</UseWPF>'
} | Select-Object -First 1

if (-not $target) {
    if ($projects.Count -eq 1) {
        $target = $projects[0]
    } else {
        Write-Fail "找到多个项目但没有一个标记了 UseWPF，无法确定主项目："
        $projects | ForEach-Object { Write-Host "      $($_.FullName)" }
        exit 1
    }
}
Write-Ok "主项目: $($target.FullName.Replace($repoRoot, '.'))"

# ----------------------------------------------------------------------
# 3. 清理旧产物
# ----------------------------------------------------------------------
$outPath = Join-Path $repoRoot $OutDir

# 上一版 exe 正在运行时会锁住文件，Remove-Item 会抛 UnauthorizedAccess。
# 这是"跑一下程序 → 改代码 → 重新打包"循环里最常撞到的坑，给明确提示而不是抛原始报错。
$running = @(
    Get-Process -Name 'OssQuickUpload' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($outPath, [StringComparison]::OrdinalIgnoreCase) }
)

if ($running.Count -gt 0) {
    if ($StopRunning) {
        Write-Step "结束正在运行的程序"
        foreach ($p in $running) {
            Write-Host "    停止 PID $($p.Id)"
            Stop-Process -Id $p.Id -Force
        }
        Start-Sleep -Milliseconds 500
        Write-Ok "已结束 $($running.Count) 个进程"
    }
    else {
        Write-Fail "程序正在运行，产物文件被占用，无法打包："
        foreach ($p in $running) { Write-Host "      PID $($p.Id)   $($p.Path)" }
        Write-Host ""
        Write-Host "    请先关闭程序后重试；若确认可以直接结束它，用："
        Write-Host "      .\scripts\publish.ps1 -StopRunning" -ForegroundColor Yellow
        Write-Host ""
        exit 1
    }
}

if (Test-Path $outPath) {
    Write-Step "清理旧产物"
    Remove-Item $outPath -Recurse -Force
    Write-Ok "已清空 $OutDir\"
}

# ----------------------------------------------------------------------
# 4. 打包
# ----------------------------------------------------------------------
Write-Step "开始打包 ($Configuration / $Runtime)"
Write-Host "    首次打包需要还原 NuGet 包，可能要几分钟..."

$publishArgs = @(
    'publish', $target.FullName,
    '--configuration', $Configuration,
    '--runtime', $Runtime,
    '--self-contained', 'true',
    '--output', $outPath,
    '-p:PublishSingleFile=true',                    # 打成单个 exe
    '-p:IncludeNativeLibrariesForSelfExtract=true', # 原生 dll 也塞进去
    '-p:EnableCompressionInSingleFile=true',        # 压缩，体积减半
    '-p:DebugType=none',                            # 不生成 pdb
    '-p:GenerateDocumentationFile=false',
    '--nologo'
)

& $dotnet @publishArgs

if ($LASTEXITCODE -ne 0) {
    Write-Fail "打包失败（退出码 $LASTEXITCODE），请查看上方编译错误"
    exit 1
}

# ----------------------------------------------------------------------
# 5. 汇报结果
# ----------------------------------------------------------------------
Write-Step "打包结果"

$exe = Get-ChildItem -Path $outPath -Filter '*.exe' -File | Select-Object -First 1
if (-not $exe) {
    Write-Fail "打包目录里没有找到 exe，请检查项目配置"
    exit 1
}

$sizeMB = [math]::Round($exe.Length / 1MB, 1)

# 单文件模式下理论上只该有一个 exe，多出来的文件提示一下
$extras = Get-ChildItem -Path $outPath -File | Where-Object { $_.Name -ne $exe.Name }

Write-Ok "$($exe.Name)  ($sizeMB MB)"
Write-Host "    完整路径: $($exe.FullName)"
if ($extras) {
    Write-Host ""
    Write-Host "    附带文件（分发时需一并拷贝）:" -ForegroundColor Yellow
    $extras | ForEach-Object { Write-Host "      $($_.Name)" }
}

Write-Host ""
Write-Host "======================================================" -ForegroundColor Green
Write-Host "  打包完成" -ForegroundColor Green
Write-Host "======================================================" -ForegroundColor Green
Write-Host ""
Write-Host "  分发给同事的步骤："
Write-Host "    1. 把 $($exe.Name) 拷贝到对方电脑任意目录（建议固定位置，别放桌面）"
Write-Host "    2. 双击运行，在【设置】里填入各自的 OSS 配置"
Write-Host "    3. 点击【开启右键上传】完成注册表注册"
Write-Host ""
Write-Host "  提醒："
Write-Host "    - 未做代码签名，首次运行 Windows 会弹 SmartScreen 拦截，"
Write-Host "      点【更多信息】->【仍要运行】即可"
Write-Host "    - exe 移动位置后需重新点一次【开启右键上传】刷新注册表路径"
Write-Host ""
