#requires -Version 7.0
<#
.SYNOPSIS
从当前 NuGet 还原结果收集许可证据，不访问网络、不发布软件。
.DESCRIPTION
输出新目录，保留包内许可/NOTICE 原文和哈希；缺失材料写入 manifest 的 gaps。
清单包含构建依赖，不等于最终分发文件清单，也不证明许可审计完成。
#>
[CmdletBinding()]
param([string]$OutputDirectory, [string]$BuildDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo ('artifacts/dependency-notices-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')) }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw '输出目录已存在；请使用新目录，避免混入旧材料。' }
$assetsPath = Join-Path $repo 'src/Vela.App/obj/project.assets.json'
$assets = Get-Content -Raw -LiteralPath $assetsPath | ConvertFrom-Json -AsHashtable
$packageLibraries = @{}
foreach ($key in $assets.libraries.Keys) { $packageLibraries[$key] = $assets.libraries[$key] }
# 运行时与引用包记录在 downloadDependencies，不一定出现在 libraries。
foreach ($framework in $assets.project.frameworks.Values) {
    foreach ($dependency in $framework.downloadDependencies) {
        $versionRange = [regex]::Match($dependency.version, '^\[([^,\]]+),\s*([^,\]]+)\]$')
        if (!$versionRange.Success -or $versionRange.Groups[1].Value -ne $versionRange.Groups[2].Value) { throw '下载依赖版本不是精确版本，无法收集确定材料。' }
        $version = $versionRange.Groups[1].Value
        $key = $dependency.name + '/' + $version
        if (!$packageLibraries.ContainsKey($key)) {
            $packageLibraries[$key] = @{ type = 'package'; path = $key.ToLowerInvariant(); category = 'downloadDependency' }
        }
    }
}
$supplementRoot = Join-Path $repo 'licenses'
$supplements = Get-Content -Raw -LiteralPath (Join-Path $supplementRoot 'supplemental.json') | ConvertFrom-Json -AsHashtable
if ($supplements.schemaVersion -ne 1) { throw '不支持的补充许可清单版本。' }
$packages = [Collections.Generic.List[object]]::new()
$gaps = [Collections.Generic.List[string]]::new()
New-Item -ItemType Directory -Path $output | Out-Null
function Resolve-PackageFile([string]$Root, [string]$Relative) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $candidate = [IO.Path]::GetFullPath((Join-Path $Root $Relative))
    if (!$candidate.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw '包文件路径超出包目录。' }
    return $candidate
}
foreach ($key in @($packageLibraries.Keys | Sort-Object)) {
    $library = $packageLibraries[$key]
    if ($library.type -ne 'package') { continue }
    $packageDir = $null
    foreach ($root in $assets.packageFolders.Keys) {
        $candidate = Resolve-PackageFile $root $library.path
        if (Test-Path -LiteralPath $candidate -PathType Container) { $packageDir = $candidate; break }
    }
    if (!$packageDir) { throw "找不到已还原的包：$key" }
    $packageHash = if ($library.ContainsKey('sha512')) { $library.sha512 } else { $null }
    if (!$packageHash) {
        $hashFiles = @(Get-ChildItem -LiteralPath $packageDir -Filter '*.nupkg.sha512' -File)
        if ($hashFiles.Count -ne 1) { throw "缺少唯一的运行时包哈希：$key" }
        $packageHash = (Get-Content -Raw -LiteralPath $hashFiles[0].FullName).Trim()
    }
    $specs = @(Get-ChildItem -LiteralPath $packageDir -Filter '*.nuspec' -File)
    if ($specs.Count -ne 1) { throw "包描述文件数量异常：$key" }
    [xml]$spec = Get-Content -Raw -LiteralPath $specs[0].FullName
    $metadata = $spec.SelectSingleNode('//*[local-name()="metadata"]')
    $license = $metadata.SelectSingleNode('*[local-name()="license"]')
    $licenseUrl = $metadata.SelectSingleNode('*[local-name()="licenseUrl"]')
    $repository = $metadata.SelectSingleNode('*[local-name()="repository"]')
    $licenseType = if ($license) { $license.GetAttribute('type') } else { 'unspecified' }
    $licenseValue = if ($license) { $license.InnerText } else { $null }
    $texts = [Collections.Generic.List[object]]::new()
    $files = @{}
    if ($licenseType -eq 'file') {
        $declared = Resolve-PackageFile $packageDir $licenseValue
        if (Test-Path -LiteralPath $declared -PathType Leaf) { $files[$declared] = $true }
        else { $gaps.Add("${key}: 声明的许可文件缺失。") }
    }
    foreach ($file in Get-ChildItem -LiteralPath $packageDir -File) {
        if ($file.Name -match '^(LICENSE|LICENCE|NOTICE|COPYING|THIRD[-_. ]?PARTY(?:[-_. ]?NOTICES?)?)(\..*)?$') { $files[$file.FullName] = $true }
    }
    $packageRelative = 'packages/' + ($key -replace '/', '-')
    foreach ($file in @($files.Keys | Sort-Object)) {
        $relative = [IO.Path]::GetRelativePath($packageDir, $file).Replace('\', '/')
        $targetRelative = $packageRelative + '/' + $relative
        $target = Join-Path $output $targetRelative
        New-Item -ItemType Directory -Force (Split-Path $target -Parent) | Out-Null
        Copy-Item -LiteralPath $file -Destination $target
        $hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()) { throw "许可文件复制校验失败：$key" }
        $texts.Add([ordered]@{ path = $targetRelative; sha256 = $hash })
    }
    if ($texts.Count -eq 0) {
        $supplementMatches = @($supplements.entries | Where-Object { $key -in $_.packages })
        if ($supplementMatches.Count -gt 1) { throw "补充许可映射重复：$key" }
        if ($supplementMatches.Count -eq 1) {
            $supplement = $supplementMatches[0]
            $matchingExpression = $licenseType -eq 'expression' -and $licenseValue -eq $supplement.license
            $matchingUrl = $licenseType -eq 'unspecified' -and $licenseUrl -and $supplement.ContainsKey('licenseUrl') -and $licenseUrl.InnerText -eq $supplement.licenseUrl
            if (!$matchingExpression -and !$matchingUrl) { throw "补充许可与包声明不匹配：$key" }
            $sourceFile = Resolve-PackageFile $supplementRoot $supplement.file
            if ((Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash.ToLowerInvariant() -ne $supplement.sha256) { throw "补充许可哈希不匹配：$key" }
            $targetRelative = $packageRelative + '/LICENSE.source' + [IO.Path]::GetExtension($supplement.file)
            $target = Join-Path $output $targetRelative
            New-Item -ItemType Directory -Force (Split-Path $target -Parent) | Out-Null
            Copy-Item -LiteralPath $sourceFile -Destination $target
            if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() -ne $supplement.sha256) { throw "补充许可复制校验失败：$key" }
            $texts.Add([ordered]@{ path = $targetRelative; sha256 = $supplement.sha256; source = $supplement.source; revision = $supplement.revision; evidence = $supplement.evidence })
        }
    }
    if ($texts.Count -eq 0) { $gaps.Add("${key}: 包内和固定版本补充材料均未找到许可原文。") }
    $packages.Add([ordered]@{
        package = $key; packageSha512 = $packageHash
        category = $(if ($library.ContainsKey('category')) { $library.category } else { 'library' })
        licenseType = $licenseType; license = $licenseValue
        licenseUrl = $(if ($licenseUrl) { $licenseUrl.InnerText } else { $null })
        repository = $(if ($repository) { $repository.GetAttribute('url') } else { $null })
        repositoryCommit = $(if ($repository) { $repository.GetAttribute('commit') } else { $null })
        texts = @($texts.ToArray())
    })
}
$native = Get-Content -Raw -LiteralPath (Join-Path $repo 'native-dependencies.json') | ConvertFrom-Json -AsHashtable
$mpvPath = Join-Path $repo '.tools/mpv/libmpv-2.dll'
$mpvHash = (Get-FileHash -LiteralPath $mpvPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($mpvHash -ne $native.mpv.dllSha256) { throw '当前 MPV 与锁定哈希不一致。' }
$sqliteEvidence = Get-Content -Raw -LiteralPath (Join-Path $supplementRoot 'sqlite-native-2.1.12-win-x64.json') | ConvertFrom-Json -AsHashtable
if (!$assets.libraries.ContainsKey($sqliteEvidence.package)) { throw 'SQLite 原生证据与已还原包版本不匹配。' }
$sqliteBinary = $null
foreach ($root in $assets.packageFolders.Keys) {
    $sqlitePackage = Resolve-PackageFile $root $assets.libraries[$sqliteEvidence.package].path
    $candidate = Resolve-PackageFile $sqlitePackage $sqliteEvidence.packageFile
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { $sqliteBinary = $candidate; break }
}
if (!$sqliteBinary -or (Get-FileHash -LiteralPath $sqliteBinary -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sqliteEvidence.dllSha256) { throw 'SQLite 原生二进制与证据哈希不匹配。' }
$gaps.Add('MPV/FFmpeg 及其静态链接依赖：完整许可、构建选项和对应源码尚未收集核对。')
$gaps.Add('SQLite 原生库：已记录实际版本/源码 ID/哈希及官方版权说明地址，但具体构建来源与源码对应关系尚未验证。')
$runtimeEvidence = $null
if ($BuildDirectory) {
    $configPath = Join-Path $BuildDirectory 'Vela.App.runtimeconfig.json'
    $runtimeConfig = Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json -AsHashtable
    $included = @($runtimeConfig.runtimeOptions.includedFrameworks)
    $core = @($included | Where-Object { $_.name -eq 'Microsoft.NETCore.App' })
    if ($core.Count -ne 1) { throw '构建产物没有唯一的自包含 .NET 运行时声明。' }
    $corePackageKey = 'Microsoft.NETCore.App.Runtime.win-x64/' + $core[0].version
    if (!$packageLibraries.ContainsKey($corePackageKey)) { throw '构建产物运行时版本与还原结果不匹配。' }
    $restoredCore = $null
    foreach ($root in $assets.packageFolders.Keys) {
        $pack = Resolve-PackageFile $root $packageLibraries[$corePackageKey].path
        $candidate = Resolve-PackageFile $pack 'runtimes/win-x64/native/coreclr.dll'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { $restoredCore = $candidate; break }
    }
    $builtCoreHash = (Get-FileHash -LiteralPath (Join-Path $BuildDirectory 'coreclr.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
    if (!$restoredCore -or $builtCoreHash -ne (Get-FileHash -LiteralPath $restoredCore -Algorithm SHA256).Hash.ToLowerInvariant()) { throw '构建输出 coreclr.dll 与运行时包不匹配。' }
    $runtimeEvidence = [ordered]@{ includedFrameworks = $included; corePackage = $corePackageKey; verifiedCoreClrSha256 = $builtCoreHash; configSha256 = (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash.ToLowerInvariant() }
}
else { $gaps.Add('未提供 BuildDirectory，未核对自包含运行时与实际构建产物的对应关系。') }
$gaps.Add('运行时许可原文已按还原包收集；最终分发的全部 .NET/Windows App SDK 文件及对应源码要求仍需逐项核对。')
$origins = Get-Content -Raw -LiteralPath (Join-Path $supplementRoot 'origins.json') | ConvertFrom-Json -AsHashtable
if ($origins.schemaVersion -ne 1) { throw '不支持的应用来源证据版本。' }
foreach ($originAsset in $origins.assets) {
    $assetPath = Resolve-PackageFile $repo $originAsset.file
    if ((Get-FileHash -LiteralPath $assetPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $originAsset.sha256) { throw '应用素材与已记录来源哈希不匹配。' }
}
foreach ($originDocument in $origins.documents) {
    $documentPath = Resolve-PackageFile $supplementRoot $originDocument.file
    if ((Get-FileHash -LiteralPath $documentPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $originDocument.sha256) { throw '应用来源文档哈希不匹配。' }
    $documentTarget = 'origins/' + $originDocument.file
    $destination = Join-Path $output $documentTarget
    New-Item -ItemType Directory -Force (Split-Path $destination -Parent) | Out-Null
    Copy-Item -LiteralPath $documentPath -Destination $destination
    if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant() -ne $originDocument.sha256) { throw '应用来源文档复制校验失败。' }
    $originDocument.outputPath = $documentTarget
}
$gaps.Add('已保留 Vela 来源许可和品牌说明；第三方服务标识的独立品牌使用条件及最终发行归属仍待完整核对。')
$manifest = [ordered]@{
    schemaVersion = 1; status = 'incomplete'
    scope = '当前 Vela.App project.assets.json 的 libraries 与精确 downloadDependencies，包含运行时、引用包及构建依赖；不是最终分发清单。'
    assetsSha256 = (Get-FileHash -LiteralPath $assetsPath -Algorithm SHA256).Hash.ToLowerInvariant()
    packages = @($packages.ToArray())
    native = [ordered]@{ mpv = $native.mpv; verifiedDllSha256 = $mpvHash; sqlite = $sqliteEvidence }
    runtime = $runtimeEvidence
    origins = $origins
    gaps = @($gaps.ToArray())
}
$manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $output 'manifest.json') -Encoding utf8
@'
许可材料收集结果（未完成发行审计）

manifest.json 记录实际还原包的版本、包哈希、包声明的许可与源码位置。
packages/ 保留包内许可和 NOTICE 原文，manifest 为每份文本记录 SHA256。
清单包括构建依赖；有许可文件并不证明它覆盖所有最终分发组件。
请逐项处理 gaps，并针对最终发行目录核对组件与对应源码，不能将本目录标作许可齐备。
生成脚本不访问网络、不复制凭据或媒体文件、不发布软件。
'@ | Set-Content -LiteralPath (Join-Path $output 'README.txt') -Encoding utf8
Write-Output "已收集 $($packages.Count) 个包，尚有 $($gaps.Count) 项材料缺口。"
Write-Output $output
