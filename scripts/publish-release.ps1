<#
.SYNOPSIS
    NG_bear 一键发布：Release 构建 → 单元测试 → win-x64 Self-contained 发布 → 产物校验 → MicaSetup 安装包。

.DESCRIPTION
    - 版本唯一来源：NG_bear.csproj 的 <Version>，同时用于程序文件版本与安装包文件名。
    - 任何一步失败都立即中止，不会在测试失败后继续生成安装包。
    - 只从 artifacts\publish\win-x64 打包，绝不读取 bin\Debug 或源码目录。
    - 安装包使用 MicaSetup（7z 归档 + makemica 编译），需要 Visual Studio 2022+ 的 MSBuild。

.PARAMETER SkipTests
    跳过单元测试。默认必须运行测试；跳过时会输出醒目警告。

.PARAMETER SkipInstaller
    只生成发布目录，不编译 MicaSetup 安装包。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish-release.ps1
#>
param(
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'NG_bear.csproj'
$publishDir = Join-Path $root 'artifacts\publish\win-x64'
$releaseDir = Join-Path $root 'artifacts\release'
$assetsRoot = Join-Path $root 'assets'
$micaToolsProj = Join-Path $root 'installer\mica\MicaTools.proj'
$micaTemplate = Join-Path $root 'installer\mica\micasetup.template.json'
$micaStage = Join-Path $root 'artifacts\mica'
$micaSetupVersion = '2.6.1'
$installerReadme = Join-Path $root 'installer\README.txt'
$testScript = Join-Path $root 'scripts\run-tests.ps1'

function Write-Step([string]$Text) {
    Write-Host ""
    Write-Host ("== " + $Text + " ==") -ForegroundColor Cyan
}

function Fail([string]$Message) {
    Write-Host ""
    Write-Host ("发布失败：" + $Message) -ForegroundColor Red
    exit 1
}

function Get-PEMachine([string]$Path) {
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        $br = New-Object System.IO.BinaryReader($fs)
        $fs.Position = 0x3C
        $peOffset = $br.ReadInt32()
        if ($peOffset -le 0 -or $peOffset -ge ($fs.Length - 6)) { return 0 }
        $fs.Position = $peOffset
        if ($br.ReadUInt32() -ne 0x00004550) { return 0 }
        return $br.ReadUInt16()
    }
    finally {
        $fs.Dispose()
    }
}

# ---------- 版本唯一来源 ----------
Write-Step "读取版本"
[xml]$csproj = Get-Content $project
$version = @($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if (-not $version) { Fail "NG_bear.csproj 中没有 <Version>，无法确定发布版本。" }
Write-Host ("版本：v" + $version)

# 只用进程名判断会把已退出但进程对象残留的僵尸项也算在内，需再排除 HasExited 的实例
$runningBear = @(Get-Process -Name 'NG_bear' -ErrorAction SilentlyContinue | Where-Object { -not $_.HasExited })
if ($runningBear.Count -gt 0) {
    Fail "NG_bear 正在运行，请先退出程序再发布（避免 exe/dll 被占用）。"
}

# ---------- 1. 清理旧产物 ----------
Write-Step "清理旧发布目录"
Remove-Item $publishDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $releaseDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $micaStage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
Write-Host ("已清理：" + $publishDir)
Write-Host ("已清理：" + $releaseDir)

# ---------- 2. Release 构建 ----------
Write-Step "Release 构建"
& dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { Fail "Release 构建失败（exit " + $LASTEXITCODE + "）。" }

# ---------- 3. 单元测试 ----------
Write-Step "单元测试"
if ($SkipTests) {
    Write-Host ""
    Write-Host "警告：已通过 -SkipTests 跳过单元测试，本次发布未经测试验证！" -ForegroundColor Yellow
    Write-Host ""
}
else {
    if (-not (Test-Path $testScript)) { Fail ("找不到测试脚本：" + $testScript) }
    & powershell -NoProfile -ExecutionPolicy Bypass -File $testScript
    if ($LASTEXITCODE -ne 0) { Fail "单元测试失败（exit " + $LASTEXITCODE + "），已停止发布，不生成安装包。" }
}

# ---------- 4. Self-contained Publish ----------
Write-Step "win-x64 Self-contained 发布"
& dotnet publish $project -c Release -r win-x64 --self-contained true -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) {
    Fail "dotnet publish 失败（exit " + $LASTEXITCODE + "）。若为 NuGet 下载失败，请检查网络/代理后重试。"
}

# ---------- 5. 校验 Assets ----------
Write-Step "校验 Assets 资源"
$missingAssets = New-Object System.Collections.Generic.List[string]
Get-ChildItem $assetsRoot -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($assetsRoot.Length).TrimStart('\')
    $target = Join-Path (Join-Path $publishDir 'Assets') $relative
    if (-not (Test-Path $target)) { $missingAssets.Add($relative) }
}
if ($missingAssets.Count -gt 0) {
    $missingAssets | ForEach-Object { Write-Host ("  缺失：" + $_) -ForegroundColor Red }
    Fail ("发布目录缺少 " + $missingAssets.Count + " 个 Assets 文件。")
}
$assetCount = (Get-ChildItem (Join-Path $publishDir 'Assets') -Recurse -File | Measure-Object).Count
Write-Host ("Assets 完整：" + $assetCount + " 个文件，目录结构已保留。")

# ---------- 6. 校验原生依赖 ----------
Write-Step "校验原生依赖"
$requiredNative = @(
    'OpenCvSharpExtern.dll',
    'opencv_videoio_ffmpeg4130_64.dll',
    'paddle_inference_c.dll',
    'common.dll',
    'phi.dll',
    'mkldnn.dll',
    'mklml.dll',
    'libiomp5md.dll',
    'onnxruntime.dll',
    'onnxruntime_providers_shared.dll',
    'paddle2onnx.dll'
)
$missingNative = @()
foreach ($name in $requiredNative) {
    if (-not (Test-Path (Join-Path $publishDir $name))) { $missingNative += $name }
}
if ($missingNative.Count -gt 0) {
    $missingNative | ForEach-Object { Write-Host ("  缺失：" + $_) -ForegroundColor Red }
    Fail ("发布目录缺少 " + $missingNative.Count + " 个原生 DLL（Build 正常不代表 Publish 完整）。")
}

$selfContainedMarkers = @('hostfxr.dll', 'coreclr.dll', 'hostpolicy.dll')
foreach ($name in $selfContainedMarkers) {
    if (-not (Test-Path (Join-Path $publishDir $name))) {
        Fail ("发布目录缺少 " + $name + "，Self-contained 部署不完整。")
    }
}
Write-Host ("原生 DLL 完整：" + $requiredNative.Count + " 个；Self-contained 运行时标记齐全。")

# ---------- 7. 校验 NG_bear.exe 与版本 ----------
Write-Step "校验主程序与版本"
$exePath = Join-Path $publishDir 'NG_bear.exe'
if (-not (Test-Path $exePath)) { Fail "发布目录缺少 NG_bear.exe。" }

$versionInfo = (Get-Item $exePath).VersionInfo
Write-Host ("FileVersion        = " + $versionInfo.FileVersion)
Write-Host ("ProductVersion     = " + $versionInfo.ProductVersion)
Write-Host ("ProductName        = " + $versionInfo.ProductName)
if ($versionInfo.FileVersion -ne ($version + ".0")) {
    Fail ("FileVersion (" + $versionInfo.FileVersion + ") 与 csproj Version (" + $version + ") 不一致。")
}
if ($versionInfo.ProductVersion -ne $version) {
    Fail ("ProductVersion (" + $versionInfo.ProductVersion + ") 与 csproj Version (" + $version + ") 不一致。")
}

# ---------- 8. 校验 x64 架构 ----------
Write-Step "校验 x64 架构"
$peTargets = @($exePath) + ($requiredNative | ForEach-Object { Join-Path $publishDir $_ })
$notX64 = @()
foreach ($path in $peTargets) {
    $machine = Get-PEMachine $path
    if ($machine -ne 0x8664) {
        $notX64 += ((Split-Path -Leaf $path) + " (machine=0x" + $machine.ToString('X4') + ")")
    }
}
if ($notX64.Count -gt 0) {
    $notX64 | ForEach-Object { Write-Host ("  非 x64：" + $_) -ForegroundColor Red }
    Fail "存在非 x64 的 PE 文件。"
}
Write-Host ("架构正确：exe + " + $requiredNative.Count + " 个原生 DLL 均为 x64 (0x8664)。")

# ---------- 9. 校验没有混入测试/开发文件 ----------
Write-Step "校验发布内容"
$forbidden = @('NG_bear.Tests.dll', 'xunit.runner.visualstudio.dll', 'Microsoft.TestPlatform.CrossTargeting.dll')
foreach ($name in $forbidden) {
    if (Get-ChildItem $publishDir -Recurse -File -Filter $name -ErrorAction SilentlyContinue) {
        Fail ("发布目录混入了测试文件：" + $name)
    }
}
$sourceLeak = Get-ChildItem $publishDir -Recurse -File -Include *.cs, *.xaml -ErrorAction SilentlyContinue
if ($sourceLeak) { Fail "发布目录混入了源码文件（.cs / .xaml）。" }
Write-Host "没有测试工程或源码文件混入。"

# ---------- 10. 发布统计 ----------
$publishStats = Get-ChildItem $publishDir -Recurse -File | Measure-Object -Property Length -Sum
$publishMb = [math]::Round($publishStats.Sum / 1MB, 1)
Write-Host ("发布目录：" + $publishDir)
Write-Host ("文件数：" + $publishStats.Count + "，总大小：" + $publishMb + " MB")

# ---------- 11. 安装包（MicaSetup） ----------
Copy-Item $installerReadme (Join-Path $releaseDir 'README.txt') -Force
Write-Host ("已复制使用说明：README.txt")

if ($SkipInstaller) {
    Write-Host ""
    Write-Host "已通过 -SkipInstaller 跳过安装包编译。" -ForegroundColor Yellow
}
else {
    Write-Step "编译 MicaSetup 安装包"

    if (-not (Test-Path $micaToolsProj)) { Fail ("找不到 MicaSetup 工具工程：" + $micaToolsProj) }
    if (-not (Test-Path $micaTemplate)) { Fail ("找不到 MicaSetup 配置模板：" + $micaTemplate) }

    $vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path $vswhere)) {
        Fail "未找到 Visual Studio Installer（vswhere.exe）。MicaSetup 需要 Visual Studio 2022+ / Build Tools 的 MSBuild 才能编译安装包。"
    }

    Write-Host "还原 MicaSetup.Tools ..."
    & dotnet restore $micaToolsProj --nologo
    if ($LASTEXITCODE -ne 0) { Fail ("MicaSetup.Tools 还原失败（exit " + $LASTEXITCODE + "）。请检查 NuGet 网络后重试。") }

    $globalPackagesLine = (& dotnet nuget locals global-packages --list) | Out-String
    $globalPackages = ($globalPackagesLine -split ':\s*', 2)[1]
    if (-not $globalPackages) { Fail "无法解析 NuGet 全局包目录。" }
    $globalPackages = $globalPackages.Trim()

    $micaDir = Join-Path $globalPackages ('micasetup.tools\' + $micaSetupVersion + '\build')
    $makemica = Join-Path $micaDir 'makemica.exe'
    $sevenZip = Join-Path $micaDir 'bin\7z.exe'
    if (-not (Test-Path $makemica)) { Fail ("未找到 makemica.exe：" + $makemica) }
    if (-not (Test-Path $sevenZip)) { Fail ("未找到 7z.exe：" + $sevenZip) }

    New-Item -ItemType Directory -Force -Path $micaStage | Out-Null
    Copy-Item (Join-Path $root 'installer\assets\installer_icon.ico') (Join-Path $micaStage 'installer_icon.ico') -Force

    Write-Host "7z 归档发布目录 ..."
    Push-Location $publishDir
    try {
        & $sevenZip a (Join-Path $micaStage 'NG_bear.7z') '.\*' -t7z -mx=5 -mf=BCJ2 -r -y | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail ("7z 归档失败（exit " + $LASTEXITCODE + "）。") }
    }
    finally {
        Pop-Location
    }

    $configJson = (Get-Content $micaTemplate -Raw) -replace '\{\{VERSION\}\}', $version
    $configPath = Join-Path $micaStage 'micasetup.json'
    [System.IO.File]::WriteAllText($configPath, $configJson, (New-Object System.Text.UTF8Encoding($false)))

    Write-Host ("生成安装包：makemica v" + $micaSetupVersion)
    & $makemica $configPath
    if ($LASTEXITCODE -ne 0) { Fail ("MicaSetup 编译失败（exit " + $LASTEXITCODE + "）。请确认已安装 Visual Studio 2022+（含 .NET Framework 4.7.2 目标包与 MSBuild）。") }

    $builtSetup = Join-Path $micaStage ('NG_bear_Setup_v' + $version + '_x64.exe')
    if (-not (Test-Path $builtSetup)) { Fail ("安装包未生成：" + $builtSetup) }

    $setupPath = Join-Path $releaseDir ('NG_bear_Setup_v' + $version + '_x64.exe')
    Move-Item $builtSetup $setupPath -Force
    Remove-Item $micaStage -Recurse -Force -ErrorAction SilentlyContinue

    $setupMb = [math]::Round((Get-Item $setupPath).Length / 1MB, 1)
    Write-Host ("安装包：" + $setupPath + "（" + $setupMb + " MB）")
}

# ---------- 12. 结果汇总 ----------
Write-Step "发布完成"
Write-Host ("版本        : v" + $version)
Write-Host ("发布目录    : " + $publishDir)
Write-Host ("交付目录    : " + $releaseDir)
Write-Host ("单元测试    : " + $(if ($SkipTests) { "已跳过（警告）" } else { "通过" }))
Write-Host ("Assets      : 完整（" + $assetCount + " 个文件）")
Write-Host ("原生 DLL    : 完整（" + $requiredNative.Count + " 个，x64）")
Write-Host ("归档检查    : 未混入测试工程 / 源码")
if (-not $SkipInstaller) {
    Write-Host ("安装包      : " + (Join-Path $releaseDir ("NG_bear_Setup_v" + $version + "_x64.exe")) + "（MicaSetup）")
}
Write-Host ""
Write-Host "提示：安装包只从 artifacts\publish\win-x64 打包，用户数据保存在 %AppData%\NG_bear，覆盖升级/卸载均不受影响。"
