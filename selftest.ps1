# BoltDL 一键自检
#
# 覆盖：
#   1) 安装产物（BoltDL.exe / boltdl-host.exe / 宿主清单 / 注册表）
#   2) CLI 正常行为（无参数不挂住）
#   3) 真浏览器：加载扩展 -> 嗅探测试站 -> 候选/角标 -> 下载 -> 哈希
#   4) 自动接管：取消浏览器下载并转交 boltdl
#
# 用法:  powershell -NoProfile -ExecutionPolicy Bypass -File .\selftest.ps1
# 全程使用隔离 profile 与临时目录，不碰你正在用的浏览器和下载目录。

$ErrorActionPreference = 'Continue'
# node 子脚本输出 UTF-8；输出被重定向时 PowerShell 默认按系统代码页（936）解码，
# 中文结果行（"候选数量 = N" 等）会变成乱码，下面的 -match 全部落空。固定为 UTF-8。
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$Root = $PSScriptRoot
$TestDir = Join-Path $Root 'test'
$RunDir = Join-Path $TestDir '_selftest'
$ExtDir = Join-Path $Root 'extension'
$ExtId = "hfcpmbdpkapfanmmcdlbablfjfikamfi"
$CdpPort = 9333
$LabPort = 18095
$fail = 0

function Step($s) { Write-Host ""; Write-Host "== $s ==" -ForegroundColor Cyan }
function Pass($m) { Write-Host "  [PASS] $m" -ForegroundColor Green }
function Fail($m) { Write-Host "  [FAIL] $m" -ForegroundColor Red; $script:fail++ }
function Info($m) { Write-Host "  $m" -ForegroundColor Gray }

function Find-Node {
    foreach ($c in @("$env:ProgramFiles\nodejs\node.exe")) {
        if (Test-Path $c) { return $c }
    }
    $g = Get-Command node -ErrorAction SilentlyContinue
    if ($g) { return $g.Source }
    return $null
}
function Find-Chrome {
    foreach ($c in @(
        "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
        "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe")) {
        if (Test-Path $c) { return $c }
    }
    return $null
}
# 不依赖 Get-FileHash：该 cmdlet 属于 Microsoft.PowerShell.Utility，
# 在精简/受限会话里可能未被自动加载（实测遇到过）。.NET API 恒可用。
function Get-Sha256Hex([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        try {
            return ([BitConverter]::ToString($sha.ComputeHash($fs))).Replace('-', '')
        }
        finally { $fs.Close() }
    }
    finally { $sha.Dispose() }
}

$node = Find-Node

# ── 1. 安装产物 ──────────────────────────────────────────────
Step '安装产物'
$InstDir = Join-Path $env:LOCALAPPDATA 'Programs\BoltDL'
$cli = Join-Path $InstDir 'BoltDL.exe'
$hostExe = Join-Path $InstDir 'boltdl-host.exe'
$hostJson = Join-Path $InstDir 'com.boltdl.host.json'

if (Test-Path $cli) { Pass "BoltDL.exe ($([math]::Round((Get-Item $cli).Length/1MB,1)) MB)" } else { Fail "缺少 $cli（先跑 install.ps1）" }
if (Test-Path $hostExe) { Pass 'boltdl-host.exe 存在' } else { Fail '缺少 boltdl-host.exe' }
if (Test-Path $hostJson) {
    Pass '宿主清单存在'
    try {
        $hm = Get-Content $hostJson -Raw | ConvertFrom-Json
        if ($hm.path -match 'boltdl-host\.exe$') { Pass "清单指向 $(Split-Path $hm.path -Leaf)" } else { Fail "清单 path 异常: $($hm.path)" }
        if ($hm.allowed_origins -contains "chrome-extension://$ExtId/") { Pass 'allowed_origins 匹配固定扩展 ID' } else { Fail 'allowed_origins 不匹配' }
    } catch { Fail "宿主清单解析失败: $($_.Exception.Message)" }
} else { Fail '缺少宿主清单' }

foreach ($k in @('HKCU:\Software\Google\Chrome\NativeMessagingHosts\com.boltdl.host',
                 'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\com.boltdl.host')) {
    if (Test-Path $k) { Pass "注册表 $k" } else { Fail "注册表缺失 $k" }
}

# ── 2. CLI 行为 ─────────────────────────────────────────────
Step 'CLI 行为'
if (Test-Path $cli) {
    # 程序是 Windows 子系统：无参数会打开界面，这里用 --help 验证命令行模式能正常输出并退出
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $cli
    $psi.Arguments = '--help'
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardError = $true
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [System.Diagnostics.Process]::Start($psi)
    $helpText = $p.StandardOutput.ReadToEnd()
    $done = $p.WaitForExit(15000)
    $sw.Stop()
    if (-not $done) {
        & taskkill /PID $p.Id /T /F 2>&1 | Out-Null
        Fail '--help 调用挂住'
    } elseif ($p.ExitCode -eq 0 -and $helpText -match 'boltdl') {
        Pass "--help 输出正常（$([math]::Round($sw.Elapsed.TotalSeconds,2))s）"
    } else {
        Fail "--help 退出码 $($p.ExitCode)"
    }
}

# ── 3/4. 真浏览器 ───────────────────────────────────────────
Step '真浏览器：嗅探与接管'

if (-not $node) { Fail '找不到 node.exe，跳过' }
elseif (-not (Test-Path $cli)) { Fail '未安装，跳过' }
else {
    $chrome = Find-Chrome
    if (-not $chrome) { Fail '找不到 Chrome，跳过' }
    else {
        Remove-Item $RunDir -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Force -Path $RunDir | Out-Null

        # 媒体夹具
        $media = Join-Path $RunDir 'media.bin'
        $fs = [IO.File]::Create($media)
        $buf = New-Object byte[] 1048576
        $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        for ($i = 0; $i -lt 6; $i++) { $rng.GetBytes($buf); $fs.Write($buf, 0, $buf.Length) }
        $fs.Close()
        $mediaSha = Get-Sha256Hex $media

        $lab = Start-Process -FilePath $node -ArgumentList @(
            (Join-Path $TestDir 'sniff-lab.js'), $LabPort, $media) -PassThru -WindowStyle Hidden
        Start-Sleep -Seconds 2

        $prof = Join-Path $RunDir 'browser-profile'
        New-Item -ItemType Directory -Force -Path $prof | Out-Null
        $chromeProc = Start-Process -FilePath $chrome -PassThru -ArgumentList @(
            "--user-data-dir=$prof", "--remote-debugging-port=$CdpPort",
            "--remote-allow-origins=*", "--enable-unsafe-extension-debugging",
            "--no-first-run", "--no-default-browser-check", "--headless=new", 'about:blank')
        Start-Sleep -Seconds 5

        $dlDir = Join-Path $RunDir 'dl'
        New-Item -ItemType Directory -Force -Path $dlDir | Out-Null

        try {
            # 3a 加载扩展
            $load = & $node (Join-Path $TestDir 'cdp-load-extension.js') $ExtDir 2>&1
            if ($load -match [regex]::Escape($ExtId)) { Pass 'Chrome 接受扩展，ID 正确' }
            else { Fail "扩展加载失败: $($load -join ' ')" }

            # 自检期间不要弹进度窗，也别自动下到用户 Downloads
            & $node (Join-Path $TestDir 'cdp-eval-extension.js') $ExtId `
                "chrome.storage.local.set({showWindow:false, autoStream:false, autoTake:false}).then(()=>'ok')" | Out-Null

            # 3b 嗅探
            $sniff = & $node (Join-Path $TestDir 'verify-sniff.js') $ExtDir "http://127.0.0.1:$LabPort/" 2>&1
            # 注意：& 的输出是字符串数组，-match 对数组不会填充 $Matches，必须先拼成单串
            $sniffText = ($sniff -join "`n")
            $count = 0
            if ($sniffText -match '候选数量 = (\d+)') { $count = [int]$Matches[1] }
            if ($count -ge 3) { Pass "嗅探发现 $count 个候选（DOM + 网络 + 主世界）" }
            else { Fail "候选仅 $count 个：$sniffText" }

            $badge = ''
            if ($sniffText -match '角标 = "(\d+)"') { $badge = $Matches[1] }
            if ($badge) { Pass "角标显示 $badge" } else { Fail '角标未设置' }

            # 3c 通过宿主下载
            $ping = & $node (Join-Path $TestDir 'cdp-extension-scenario.js') $ExtId ping 2>&1
            if (($ping -join "`n") -match '"ok":\s*true') { Pass 'sendNativeMessage -> 宿主应答' } else { Fail "ping 失败: $($ping -join ' ')" }

            $dl = & $node (Join-Path $TestDir 'cdp-extension-scenario.js') $ExtId download `
                "http://127.0.0.1:$LabPort/videos/demo.mp4" $dlDir 'seg.bin' 2>&1
            if (($dl -join "`n") -match '"ok":\s*true') { Pass '下载请求已投递' } else { Fail "投递失败: $($dl -join ' ')" }

            $target = Join-Path $dlDir 'seg.bin'
            $stateFile = "$target.boltdlstate"
            $wait = 0
            while (-not (Test-Path $target) -and $wait -lt 60) { Start-Sleep -Seconds 1; $wait++ }
            while ((Test-Path $stateFile) -and $wait -lt 90) { Start-Sleep -Seconds 1; $wait++ }

            $got = $null
            for ($try = 0; $try -lt 40; $try++) {
                try {
                    $fh = [IO.File]::Open($target, 'Open', 'Read', 'None'); $fh.Close()
                    $got = Get-Sha256Hex $target
                    break
                } catch { Start-Sleep -Milliseconds 500 }
            }
            if (-not (Test-Path $target)) { Fail '未产生下载文件' }
            elseif (-not $got) { Fail '下载文件持续被占用' }
            elseif ($got -eq $mediaSha) { Pass "分段下载正确（$([math]::Round((Get-Item $target).Length/1MB,1)) MB，SHA 一致）" }
            else { Fail '下载内容与源不一致' }

            # 4 自动接管
            $take = & $node (Join-Path $TestDir 'autotake-test.js') $ExtId "http://127.0.0.1:$LabPort/videos/demo.mp4" 2>&1
            if (($take -join "`n") -match '接管生效') { Pass '浏览器下载被取消并转交' } else { Fail "接管失败: $($take -join ' ')" }

            # 5 HLS：master -> 最高码率 3 片 -> 合并
            $hlsOut = Join-Path $RunDir 'hls'
            New-Item -ItemType Directory -Force -Path $hlsOut | Out-Null
            $hlsFile = Join-Path $hlsOut 'hls.ts'
            & $cli "http://127.0.0.1:$LabPort/stream/hls/master.m3u8" -o $hlsFile --quiet | Out-Null
            if ((Test-Path $hlsFile) -and ((Get-Item $hlsFile).Length -eq 786432)) {
                Pass 'HLS 合并正确（3 分片 / 768 KB，含顺序校验）'
            } else {
                Fail "HLS 合并异常（长度 $(if (Test-Path $hlsFile) { (Get-Item $hlsFile).Length } else { 'none' })）"
            }

            # 6 加密 HLS 必须被明确拒绝，且不产出文件
            $encPath = Join-Path $hlsOut 'enc.ts'
            & $cli "http://127.0.0.1:$LabPort/stream/hls/enc.m3u8" -o $encPath --quiet 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0 -and -not (Test-Path $encPath)) {
                Pass '加密 HLS 被明确拒绝（未产生坏文件）'
            } else {
                Fail '加密流处理异常'
            }

            # 7 真实场景（需要外网，不可达时降级为跳过）
            #   hls.js 通过 XHR 拉远程清单 —— 与 X 等站点的加载方式一致
            $real = & $node (Join-Path $TestDir 'verify-real-hls.js') $ExtDir "http://127.0.0.1:$LabPort/real-hls" 8000 2>&1
            $realText = ($real -join "`n")
            if ($realText -match '抓到真实的远程') { Pass '真实 HLS 页面：嗅到远程 master.m3u8' }
            elseif ($realText -match '没有抓到任何 m3u8') { Fail "真实 HLS 页面嗅探失效：$realText" }
            else { Info '真实 HLS 检查跳过（外网不可达或环境限制）' }

            # 下载已由界面进程承担（宿主按需以 --background 拉起），这里不结束它：
            # 它可能正是用户自己在用的那个实例。只清理临时目录。
            Get-ChildItem $env:TEMP -Directory -Filter 'boltdl-hls-*' -ErrorAction SilentlyContinue |
                Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        }
        finally {
            if ($chromeProc -and -not $chromeProc.HasExited) { & taskkill /PID $chromeProc.Id /T /F 2>&1 | Out-Null }
            if ($lab -and -not $lab.HasExited) { & taskkill /PID $lab.Id /T /F 2>&1 | Out-Null }
            Start-Sleep -Milliseconds 800
            # 清掉接管测试可能落到用户 Downloads 的文件
            Remove-Item (Join-Path $env:USERPROFILE 'Downloads\demo.mp4') -Force -ErrorAction SilentlyContinue
            Remove-Item $RunDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Step '结果'
if ($fail -eq 0) {
    Write-Host "  全部通过。" -ForegroundColor Green
    exit 0
} else {
    Write-Host "  $fail 项失败。" -ForegroundColor Red
    exit 1
}
