#Requires -Version 5.1
<#
.SYNOPSIS
    OSS 快捷上传工具 —— 开发构建脚本

.DESCRIPTION
    等价于 `dotnet build`，但不依赖 dotnet 是否在 PATH 里。
    刚装完 SDK 还没重启终端/IDE 时，直接敲 dotnet 会报"无法将 dotnet 项识别为
    cmdlet"，用本脚本则不受影响。

    要出可分发的 exe 请用 publish.ps1，不是这个。

.EXAMPLE
    .\scripts\build.ps1                    # Debug 构建
    .\scripts\build.ps1 -Configuration Release
    .\scripts\build.ps1 -Run               # 构建后直接启动程序

.NOTES
    Resolve-Dotnet 在 build.ps1 和 publish.ps1 里各有一份，是有意重复的：
    这样每个脚本都能单独拷出去用，不依赖同目录的其他文件。
#>

[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    # 构建成功后启动程序
    [switch]$Run
)

$ErrorActionPreference = 'Stop'

function Write-Step { param($m) Write-Host "`n==> $m" -ForegroundColor Cyan }
function Write-Ok   { param($m) Write-Host "    [ OK ] $m" -ForegroundColor Green }
function Write-Fail { param($m) Write-Host "    [失败] $m" -ForegroundColor Red }

# 刚装完 SDK 还没重开终端时，当前会话 PATH 里可能还没有 dotnet，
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

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

Write-Host ""
Write-Host "======================================================"
Write-Host "  OSS 快捷上传工具 —— 构建 ($Configuration)"
Write-Host "======================================================"

# ----------------------------------------------------------------------
# 1. 定位 dotnet
# ----------------------------------------------------------------------
Write-Step "检查 .NET SDK"

$dotnet = Resolve-Dotnet
if (-not $dotnet) {
    Write-Fail "找不到 dotnet，请先运行 .\scripts\install-dev-env.ps1"
    exit 1
}
Write-Ok "dotnet $(& $dotnet --version)  ($dotnet)"

# ----------------------------------------------------------------------
# 2. 定位构建目标：优先解决方案，其次 WPF 项目
# ----------------------------------------------------------------------
Write-Step "定位构建目标"

$target = Get-ChildItem -Path $repoRoot -File |
          Where-Object { $_.Extension -in '.slnx', '.sln' } |
          Select-Object -First 1

if (-not $target) {
    $projects = Get-ChildItem -Path $repoRoot -Filter '*.csproj' -Recurse -File |
                Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

    $target = $projects | Where-Object {
        (Get-Content $_.FullName -Raw) -match '<UseWPF>\s*true\s*</UseWPF>'
    } | Select-Object -First 1

    if (-not $target -and $projects.Count -eq 1) { $target = $projects[0] }
}

if (-not $target) {
    Write-Fail "找不到解决方案或项目文件"
    exit 1
}
Write-Ok $target.Name

# ----------------------------------------------------------------------
# 3. 构建
# ----------------------------------------------------------------------
Write-Step "开始构建"

& $dotnet build $target.FullName --configuration $Configuration --nologo

if ($LASTEXITCODE -ne 0) {
    Write-Fail "构建失败（退出码 $LASTEXITCODE），请查看上方编译错误"
    exit 1
}

Write-Host ""
Write-Host "======================================================" -ForegroundColor Green
Write-Host "  构建成功" -ForegroundColor Green
Write-Host "======================================================" -ForegroundColor Green

# ----------------------------------------------------------------------
# 4. 可选启动
# ----------------------------------------------------------------------
if ($Run) {
    $exe = Get-ChildItem -Path (Join-Path $repoRoot 'src') -Filter 'OssQuickUpload.exe' -Recurse -File |
           Where-Object { $_.FullName -match "\\bin\\$Configuration\\" } |
           Select-Object -First 1

    if ($exe) {
        Write-Step "启动 $($exe.Name)"
        Start-Process $exe.FullName
    }
    else {
        Write-Fail "构建产物里没找到 OssQuickUpload.exe"
        exit 1
    }
}

Write-Host ""
Write-Host "  出可分发的单文件 exe 请用： .\scripts\publish.ps1"
Write-Host ""
