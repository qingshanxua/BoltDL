# BoltDL 实机演示（在你自己的桌面上运行，能看到浏览器和下载进度窗口）
#
# 流程：启动嗅探测试站 → 用独立 profile 打开一个可见 Chrome → 自动加载扩展 →
#       打开测试页嗅探 → 经扩展投递下载（弹出进度窗口）→ 校验 SHA
# 不碰你正在用的 Chrome 配置；演示结束按回车清理。
#
# 用法:  powershell -NoProfile -ExecutionPolicy Bypass -File .\test\demo.ps1

param([switch]$NoWait)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

$Root = Split-Path $PSScriptRoot -Parent
$Work = Join-Path $PSScriptRoot '_demo'
$Media = Join-Path $Work 'media.bin'
$DlDir = Join-Path $Work 'dl'
$ChromeProfile = Join-Path $Work 'browser-profile'   # 不能叫 $Profile：那是 PowerShell 自动变量
$CdpPort = 9333
$LabPort = 18095

$node = (Get-Command node -ErrorAction SilentlyContinue).Source
$chrome = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
            "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
            "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $node) { throw '找不到 node' }
if (-not $chrome) { throw '找不到 Chrome' }
if (-not (Test-Path "$env:LOCALAPPDATA\BoltDL\boltdl-host.exe")) { throw '先运行 .\install.ps1' }

New-Item -ItemType Directory -Force -Path $Work, $DlDir | Out-Null
Remove-Item (Join-Path $DlDir '*') -Force -ErrorAction SilentlyContinue

if (-not (Test-Path $Media) -or (Get-Item $Media).Length -ne 400MB) {
    Write-Host '生成 400 MB 演示文件…'
    $f = [IO.File]::Create($Media); $buf = New-Object byte[] 4MB
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    for ($i = 0; $i -lt 100; $i++) { $rng.GetBytes($buf); $f.Write($buf, 0, $buf.Length) }
    $f.Close()
}

$lab = Start-Process -PassThru -WindowStyle Hidden -FilePath $node -ArgumentList @((Join-Path $PSScriptRoot 'sniff-lab.js'), $LabPort, $Media)
$browser = Start-Process -PassThru -FilePath $chrome -ArgumentList @(
    "--user-data-dir=$ChromeProfile", "--remote-debugging-port=$CdpPort", '--remote-allow-origins=*',
    '--enable-unsafe-extension-debugging', '--no-first-run', '--no-default-browser-check', '--new-window', 'about:blank')

try {
    # 等 CDP 就绪
    for ($i = 0; $i -lt 30; $i++) {
        try { Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$CdpPort/json/version" -TimeoutSec 1 | Out-Null; break }
        catch { Start-Sleep -Milliseconds 500 }
    }
    & $node (Join-Path $PSScriptRoot 'demo-live.js') (Join-Path $Root 'extension') $DlDir $Media
    Write-Host ''
    Write-Host "下载产物在: $DlDir" -ForegroundColor Gray
    Write-Host '浏览器窗口保持打开：可以点工具栏上的 BoltDL 图标看候选列表、手动点下载、右键链接试试。' -ForegroundColor Gray
    if (-not $NoWait) { Read-Host '演示结束后按回车清理（关闭演示 Chrome 和测试站）' }
}
finally {
    foreach ($p in @($browser, $lab)) { if ($p -and -not $p.HasExited) { & taskkill /PID $p.Id /T /F 2>&1 | Out-Null } }
}
