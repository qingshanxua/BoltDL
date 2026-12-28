# BoltDL 安装脚本 (Windows)
#
# 用法：
#   .\install.ps1                 # 安装 / 升级到 %LOCALAPPDATA%\Programs\BoltDL
#   .\install.ps1 -NoCopy         # 就地注册
#   .\install.ps1 -Uninstall      # 卸载

param(
    [switch]$Uninstall,
    [switch]$NoCopy,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\BoltDL')
)

$ErrorActionPreference = 'Stop'
$HostName = 'com.boltdl.host'
$ExtId = 'hfcpmbdpkapfanmmcdlbablfjfikamfi'
$Root = $PSScriptRoot

function Write-Section($t) { Write-Host ""; Write-Host "== $t ==" -ForegroundColor Cyan }

$BrowserRoots = @{
    'Google Chrome'   = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts'
    'Microsoft Edge'  = 'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts'
    'Brave'           = 'HKCU:\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts'
    'Chromium'        = 'HKCU:\Software\Chromium\NativeMessagingHosts'
}

$Shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'BoltDL.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'BoltDL.lnk')
)

function Stop-Running {
    Get-Process BoltDL, boltdl-host -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            if (-not $_.WaitForExit(100)) { & taskkill /F /PID $_.Id 2>&1 | Out-Null }
            if (-not $_.WaitForExit(2000)) { $_.Kill() }
        } catch { }
    }
}

if ($Uninstall) {
    Write-Section '卸载 BoltDL'
    Stop-Running
    foreach ($kv in $BrowserRoots.GetEnumerator()) {
        $key = Join-Path $kv.Value $HostName
        if (Test-Path $key) {
            Remove-Item $key -Recurse -Force
            Write-Host "  已移除注册项: $($kv.Key)"
        }
    }
    foreach ($f in @(
        (Join-Path $InstallDir "$HostName.json"),
        (Join-Path $InstallDir 'BoltDL.exe'),
        (Join-Path $InstallDir 'boltdl-host.exe')
    )) {
        if (Test-Path $f) { Remove-Item $f -Force }
    }
    foreach ($lnk in $Shortcuts) {
        if (Test-Path $lnk) { Remove-Item $lnk -Force }
    }
    Write-Host "  卸载完成。" -ForegroundColor Green
    exit 0
}

Write-Section '定位 BoltDL.exe'
$candidates = @(
    (Join-Path $Root 'BoltDL.exe'),
    (Join-Path $Root 'publish\BoltDL.exe'),
    (Join-Path $Root 'bin\Release\net9.0-windows\win-x64\publish\BoltDL.exe'),
    (Join-Path $Root 'bin\Release\net9.0-windows\win-x64\BoltDL.exe')
)
$sourceExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $sourceExe) {
    throw "找不到 BoltDL.exe。请先运行：dotnet publish BoltDL.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish"
}
Write-Host "  源程序: $sourceExe"

if ($NoCopy) {
    $finalExe = $sourceExe
    $hostExe = Join-Path (Split-Path $sourceExe -Parent) 'boltdl-host.exe'
    Copy-Item $sourceExe $hostExe -Force
} else {
    Stop-Running
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    $finalExe = Join-Path $InstallDir 'BoltDL.exe'
    Copy-Item $sourceExe $finalExe -Force
    $hostExe = Join-Path $InstallDir 'boltdl-host.exe'
    Copy-Item $sourceExe $hostExe -Force
    $srcExt = Join-Path $Root 'extension'
    if (Test-Path $srcExt) {
        $dstExt = Join-Path $InstallDir 'extension'
        New-Item -ItemType Directory -Force -Path $dstExt | Out-Null
        Copy-Item (Join-Path $srcExt '*') $dstExt -Recurse -Force
    }
}

Write-Section '注册 Native Messaging 宿主'
$hostManifestPath = Join-Path (Split-Path $finalExe -Parent) "$HostName.json"
$manifest = [ordered]@{
    name            = $HostName
    description     = 'BoltDL native messaging host'
    path            = $hostExe
    type            = 'stdio'
    allowed_origins = @("chrome-extension://$ExtId/")
}
$json = $manifest | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText($hostManifestPath, $json, (New-Object Text.UTF8Encoding($false)))

foreach ($kv in $BrowserRoots.GetEnumerator()) {
    $key = Join-Path $kv.Value $HostName
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty -Path $key -Name '(Default)' -Value $hostManifestPath
    Write-Host "  $($kv.Key): 已注册"
}

if (-not $NoCopy) {
    Write-Section '快捷方式与 PATH'
    try {
        $shell = New-Object -ComObject WScript.Shell
        foreach ($lnk in $Shortcuts) {
            $s = $shell.CreateShortcut($lnk)
            $s.TargetPath = $finalExe
            $s.WorkingDirectory = $InstallDir
            $s.Description = 'BoltDL 高速多线程下载器'
            $s.Save()
        }
    } catch { }

    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if ($userPath -notlike "*$InstallDir*") {
        [Environment]::SetEnvironmentVariable('Path', "$userPath;$InstallDir", 'User')
    }
}

Write-Host "`n安装完成！在 Chrome/Edge 扩展页加载解压扩展目录：$(Join-Path $InstallDir 'extension')，确认 ID 为 $ExtId。" -ForegroundColor Green
