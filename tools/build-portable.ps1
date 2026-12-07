# 便携版打包脚本（跨平台 / 自包含单文件）
#
# 用途：把本仓库编译成「双击即用」的便携版 —— 目标机器无需安装 .NET、
#       无需装开发环境、无需另外找 ffmpeg。
#
# 依赖：.NET 8 SDK
#   winget install Microsoft.DotNet.SDK.8
#
# 用法（在本仓库根目录执行）：
#   powershell -ExecutionPolicy Bypass -File tools\build-portable.ps1
#
# 产物：
#   release\双机直播助手\双机直播助手.exe   自包含单文件（内置运行时）
#   release\双机直播助手\bin\ffmpeg.exe     中继核心（可选，见下）
#   release\双机直播助手-便携版-win64.zip   分发压缩包

param(
    # 只编译 exe，不下载 ffmpeg、不打 zip（用于快速验证能否编译）
    [switch]$NoFfmpeg,
    [switch]$NoZip
)

# Windows PowerShell 5.1 默认按 GBK 读取无 BOM 的 UTF-8 脚本，会导致中文乱码并解析失败。
# 这里把控制台与脚本读取都强制到 UTF-8，保证 5.1 与 7+ 行为一致。
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$OutputEncoding = [System.Text.Encoding]::UTF8

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)

$Root      = (Get-Location).Path
$Proj      = Join-Path $Root 'src\双机直播助手.csproj'
$Stage     = Join-Path $Root 'release\双机直播助手'
$ZipPath   = Join-Path $Root 'release\双机直播助手-便携版-win64.zip'

Write-Host '===========================================' -ForegroundColor Cyan
Write-Host '  双机直播助手 · 便携版打包' -ForegroundColor Cyan
Write-Host '===========================================' -ForegroundColor Cyan

# ---------- 1. 编译自包含单文件 ----------
if (Test-Path (Join-Path $Stage '双机直播助手.exe')) {
    Remove-Item (Join-Path $Stage '双机直播助手.exe') -Force
}

Write-Host '[1/3] 编译自包含单文件 (net8.0-windows, win-x64) ...' -ForegroundColor Yellow
dotnet publish $Proj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $Stage `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    --nologo

if ($LASTEXITCODE -ne 0) {
    Write-Host '编译失败。' -ForegroundColor Red
    exit 1
}

$Exe = Join-Path $Stage '双机直播助手.exe'
$ExeSize = (Get-Item $Exe).Length
Write-Host ("      生成 {0}  ({1:N0} bytes)" -f '双机直播助手.exe', $ExeSize) -ForegroundColor Green

# ---------- 2. 内置 ffmpeg ----------
if (-not $NoFfmpeg) {
    Write-Host '[2/3] 准备 ffmpeg ...' -ForegroundColor Yellow
    $BinDir = Join-Path $Stage 'bin'
    $Ff     = Join-Path $BinDir 'ffmpeg.exe'

    if (Test-Path $Ff) {
        Write-Host '      已存在，跳过下载' -ForegroundColor DarkGray
    }
    else {
        New-Item -ItemType Directory -Path $BinDir -Force | Out-Null

        # 官方 npm 包（淘宝镜像），版本固定以保证可复现
        $Url  = 'https://registry.npmmirror.com/@ffmpeg-installer/win32-x64/-/win32-x64-4.1.0.tgz'
        $Tgz  = Join-Path $env:TEMP 'ffmpeg-win32-x64.tgz'

        Write-Host ("      下载 {0}" -f $Url) -ForegroundColor DarkGray
        Invoke-WebRequest -Uri $Url -OutFile $Tgz -UseBasicParsing

        # 从 tgz 里取出 package\ffmpeg.exe（tar.gz = gzip + tar）
        $TmpExtract = Join-Path $env:TEMP ('ffmpeg-x-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $TmpExtract -Force | Out-Null
        try {
            & tar -xzf $Tgz -C $TmpExtract
            if ($LASTEXITCODE -ne 0) { throw 'tar 解包失败' }

            $Src = Join-Path $TmpExtract 'package\ffmpeg.exe'
            if (-not (Test-Path $Src)) { throw '包内未找到 ffmpeg.exe' }

            Copy-Item $Src $Ff -Force
        }
        finally {
            Remove-Item $TmpExtract -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item $Tgz -Force -ErrorAction SilentlyContinue
        }

        Write-Host ("      ffmpeg 就绪 ({0:N0} bytes)" -f (Get-Item $Ff).Length) -ForegroundColor Green
        Write-Host '      校验：SHA1 应为 17e8699b5798d4c60e36e2d6326a8ebe5e95a2c5' -ForegroundColor DarkGray
        Write-Host ("      实际 SHA1 = {0}" -f (Get-FileHash $Ff -Algorithm SHA1).Hash.ToLower()) -ForegroundColor DarkGray
    }
}
else {
    Write-Host '[2/3] 跳过 ffmpeg（-NoFfmpeg）' -ForegroundColor DarkGray
}

# ---------- 3. 打包 ----------
if (-not $NoZip) {
    Write-Host '[3/3] 生成分发压缩包 ...' -ForegroundColor Yellow
    if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
    Compress-Archive -Path $Stage -DestinationPath $ZipPath -Force
    Write-Host ("      {0}  ({1:N0} bytes)" -f (Split-Path $Leaf $ZipPath), (Get-Item $ZipPath).Length) -ForegroundColor Green
}
else {
    Write-Host '[3/3] 跳过压缩（-NoZip）' -ForegroundColor DarkGray
}

# ---------- 校验和 ----------
Write-Host ''
Write-Host '产物 SHA256：' -ForegroundColor Cyan
Get-ChildItem -Path $Stage -Recurse -File | Where-Object { $_.Extension -eq '.exe' } | ForEach-Object {
    Write-Host ("  {0}`n    {1}" -f $_.FullName.Replace($Root + '\',''), (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())
}

Write-Host ''
Write-Host '完成。' -ForegroundColor Green
