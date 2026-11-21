param(
    [switch]$NoBuild
)

# 自动化测试入口：运行全部单元/离线测试，生成机器可读 (latest.json) 与
# 人类可读 (latest.md) 报告，并与上次结果做差异对比。
# 测试失败时脚本返回非零退出码。

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$reportDir = Join-Path $root 'tests\reports'
$project = Join-Path $root 'tests\NG_bear.Tests\NG_bear.Tests.csproj'

New-Item -ItemType Directory -Force -Path $reportDir | Out-Null

$trxPath = Join-Path $reportDir 'latest.trx'
$metricsPath = Join-Path $reportDir 'metrics.txt'
$latestJson = Join-Path $reportDir 'latest.json'
$latestMd = Join-Path $reportDir 'latest.md'
$previousJson = Join-Path $reportDir 'previous.json'

foreach ($file in @($trxPath, $metricsPath)) {
    if (Test-Path $file) { Remove-Item $file -Force }
}

$env:NG_BEAR_TEST_METRICS = $metricsPath

$testArgs = @(
    'test', $project,
    '--logger', 'trx;LogFileName=latest.trx',
    '--results-directory', $reportDir,
    '--nologo'
)
if ($NoBuild) { $testArgs += '--no-build' }

Write-Host "== dotnet test ==" -ForegroundColor Cyan
& dotnet @testArgs
$exitCode = $LASTEXITCODE

# ---------- 解析 TRX ----------
$total = 0; $passed = 0; $failed = 0; $skipped = 0
$failures = @()

if (Test-Path $trxPath) {
    [xml]$trx = Get-Content -Path $trxPath -Encoding UTF8
    $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')

    $counters = $trx.SelectSingleNode('//t:ResultSummary/t:Counters', $ns)
    if ($counters -ne $null) {
        $total = [int]$counters.total
        $passed = [int]$counters.passed
        $failed = [int]$counters.failed
        $skipped = [int]$counters.notExecuted
    }

    foreach ($result in $trx.SelectNodes('//t:UnitTestResult', $ns)) {
        if ($result.outcome -eq 'Passed') { continue }

        $message = ''
        $stack = ''
        if ($result.Output -ne $null -and $result.Output.ErrorInfo -ne $null) {
            $message = [string]$result.Output.ErrorInfo.Message
            $stack = [string]$result.Output.ErrorInfo.StackTrace
        }

        $failures += [pscustomobject]@{
            name    = [string]$result.testName
            message = ($message -replace '\s+', ' ').Trim()
            stack   = ($stack -replace '\s+', ' ').Trim()
        }
    }
}
else {
    Write-Warning "未找到 TRX 结果文件：$trxPath"
}

# ---------- 解析指标 ----------
$metrics = @{}
if (Test-Path $metricsPath) {
    foreach ($line in Get-Content -Path $metricsPath -Encoding UTF8) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $idx = $line.IndexOf('=')
        if ($idx -le 0) { continue }

        $key = $line.Substring(0, $idx)
        $raw = $line.Substring($idx + 1)
        $number = 0.0
        if ([double]::TryParse($raw, [ref]$number)) {
            $metrics[$key] = $number
        }
        else {
            $metrics[$key] = $raw
        }
    }
}

# ---------- 未覆盖场景（需要实机验证，不能由离线测试证明） ----------
$notCovered = @(
    '真实游戏画面的模板命中率与状态确认时长（需实机录屏/日志）',
    '真实 HUD OCR 的误识别率与显示延迟（需实机日志）',
    '真实跨世界传送与普通传送的轨迹重置行为（需实机）',
    '多开场景下「操作哪个窗口」的归属正确性（需实机）',
    '退出 / 重启辅助时识别线程与原生库的释放顺序（需实机）',
    '监控循环的线程调度、暂停恢复与前台切换（需实机）'
)

# ---------- 回归对比 ----------
$regression = [pscustomobject]@{
    passedDelta = $null
    failedDelta = $null
    metricChanges = @{}
}

if (Test-Path $previousJson) {
    try {
        $previous = Get-Content -Path $previousJson -Raw -Encoding UTF8 | ConvertFrom-Json
        $regression.passedDelta = $passed - [int]$previous.totals.passed
        $regression.failedDelta = $failed - [int]$previous.totals.failed

        foreach ($key in $metrics.Keys) {
            $old = $previous.metrics.$key
            if ($old -eq $null) { continue }
            if ($metrics[$key] -is [double] -and $old -is [double]) {
                if ([math]::Abs([double]$metrics[$key] - [double]$old) -gt 1e-9) {
                    $regression.metricChanges[$key] = [pscustomobject]@{
                        before = $old
                        after  = $metrics[$key]
                    }
                }
            }
        }
    }
    catch {
        Write-Warning "上次结果解析失败，跳过回归对比：$($_.Exception.Message)"
    }
}

$summary = [pscustomobject]@{
    generatedAt = (Get-Date).ToString('s')
    exitCode    = $exitCode
    totals      = [pscustomobject]@{
        total      = $total
        passed     = $passed
        failed     = $failed
        skipped    = $skipped
        notCovered = $notCovered.Count
    }
    failures    = $failures
    metrics     = $metrics
    notCovered  = $notCovered
    regression  = $regression
}

$summary | ConvertTo-Json -Depth 8 | Set-Content -Path $latestJson -Encoding UTF8

# ---------- 人类可读报告 ----------
$md = New-Object System.Collections.Generic.List[string]
$md.Add('# NG_bear 自动化测试报告')
$md.Add('')
$md.Add("- 生成时间：$($summary.generatedAt)")
$md.Add("- 退出码：$exitCode（0 = 全部通过）")
$md.Add('')
$md.Add('## 结果汇总')
$md.Add('')
$md.Add('| 指标 | 数值 |')
$md.Add('| --- | --- |')
$md.Add("| 总用例 | $total |")
$md.Add("| 通过 | $passed |")
$md.Add("| 失败 | $failed |")
$md.Add("| 跳过 | $skipped |")
$md.Add("| 未覆盖（需实机） | $($notCovered.Count) |")
$md.Add('')

if ($failed -gt 0) {
    $md.Add('## 失败用例')
    $md.Add('')
    foreach ($failure in $failures) {
        $md.Add("### $($failure.name)")
        $md.Add('')
        $md.Add('```')
        $md.Add($failure.message)
        $md.Add('```')
        $md.Add('')
    }
}

if ($metrics.Count -gt 0) {
    $md.Add('## 算法与资源指标')
    $md.Add('')
    $md.Add('| 指标 | 数值 |')
    $md.Add('| --- | --- |')
    foreach ($key in ($metrics.Keys | Sort-Object)) {
        $md.Add("| $key | $($metrics[$key]) |")
    }
    $md.Add('')
}

$md.Add('## 回归差异')
$md.Add('')
if ($regression.passedDelta -eq $null) {
    $md.Add('无上次结果，首次运行，不做对比。')
}
else {
    $md.Add("- 通过数变化：$($regression.passedDelta)")
    $md.Add("- 失败数变化：$($regression.failedDelta)")
    if ($regression.metricChanges.Count -eq 0) {
        $md.Add('- 指标无变化')
    }
    else {
        foreach ($key in ($regression.metricChanges.Keys | Sort-Object)) {
            $change = $regression.metricChanges[$key]
            $md.Add("- $key：$($change.before) → $($change.after)")
        }
    }
}
$md.Add('')

$md.Add('## 未覆盖（必须实机验证）')
$md.Add('')
foreach ($item in $notCovered) {
    $md.Add("- $item")
}
$md.Add('')
$md.Add('> 说明：合成平移只能验证算法内部符号与状态契约，不能代表真实三维相机旋转精度。')

$md | Set-Content -Path $latestMd -Encoding UTF8
Copy-Item -Path $latestJson -Destination $previousJson -Force

Write-Host ""
Write-Host "报告：$latestMd" -ForegroundColor Green
Write-Host "机器可读：$latestJson" -ForegroundColor Green
Write-Host "统 ${total} / 过 $passed / 败 $failed / 跳 $skipped" -ForegroundColor Green

exit $exitCode
