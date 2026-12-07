<#
.SYNOPSIS
准备 M1 固定版本 libmpv，仅在仓库 .tools 内下载和解压；不安装系统组件。
.DESCRIPTION
需要 PowerShell 7、HTTPS 和 PATH 中的 7z。下载/校验/解压失败立即报错。
输出固定 DLL 路径；原生依赖仅用于本地验证，不构成分发许可验收。
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# 固定仓库根路径，所有生成文件都限制在任务目录内。
$repoRoot = Split-Path $PSScriptRoot -Parent
$dependency = (Get-Content (Join-Path $repoRoot 'native-dependencies.json') -Raw | ConvertFrom-Json).mpv
$toolsDirectory = Join-Path $repoRoot '.tools'
$nativeDirectory = Join-Path $toolsDirectory 'mpv'
$archive = Join-Path $toolsDirectory 'mpv.7z'
$dll = Join-Path $nativeDirectory 'libmpv-2.dll'
New-Item -ItemType Directory -Force $nativeDirectory | Out-Null

# 只复用已校验 DLL；已有文件损坏时显式失败，避免静默换库。
if (Test-Path -LiteralPath $dll) {
    if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $dependency.dllSha256) {
        throw '本地 libmpv DLL 哈希不匹配；请检查 .tools/mpv 后再运行。'
    }
    Write-Output $dll
    return
}
$extractor = (Get-Command 7z -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
if (-not $extractor -and (Test-Path 'C:\Program Files\7-Zip\7z.exe')) {
    $extractor = 'C:\Program Files\7-Zip\7z.exe'
}
if (-not $extractor) {
    throw '未找到 7z 命令行工具，请先安装 7-Zip。'
}
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -Uri $dependency.url -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $dependency.archiveSha256) {
    throw 'libmpv 压缩包 SHA256 校验失败，未执行解压。'
}

# 只解压哈希匹配的固定归档，不执行归档中的任何脚本。
& $extractor x $archive "-o$nativeDirectory" -y
if ($LASTEXITCODE -ne 0) { throw "解压失败：$LASTEXITCODE" }
if ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $dependency.dllSha256) {
    throw '解压后 DLL SHA256 校验失败。'
}
Write-Output $dll
