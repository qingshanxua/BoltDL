<div align="center">

# BoltDL

**零第三方依赖的 .NET 9 多线程分段 & HLS 极速下载器（附 MV3 浏览器扩展）**  
**Zero-Dependency .NET 9 Multi-Thread Segmented & HLS Download Manager with MV3 Browser Extension**

[![Release](https://img.shields.io/github/v/release/qingshanxua/BoltDL?style=flat-square&color=6366f1)](https://github.com/qingshanxua/BoltDL/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64%20%7C%20ARM64-0ea5e9?style=flat-square)](#安装与下载--download--installation)
[![Deps](https://img.shields.io/badge/NuGet%20Dependencies-0-10b981?style=flat-square)](#技术架构--architecture)
[![License](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-f59e0b?style=flat-square)](./LICENSE)

[下载最新版本 / Download Latest](https://github.com/qingshanxua/BoltDL/releases/latest) · [核心特性 / Features](#核心特性--key-features) · [浏览器扩展安装 / Browser Extension](#浏览器扩展安装--browser-extension) · [许可协议 / License](#开源协议--license)

</div>

---

## 界面预览 / Preview

<div align="center">
  <img src="docs/screenshots/main.png" alt="BoltDL Main Interface" width="90%" />
  <br />
  <sub>主任务管理与分类队列界面 / Main download queue, categories, and task dashboard.</sub>
  <br /><br />
  <img src="docs/screenshots/progress.png" alt="BoltDL Multi-Thread Chunk Progress" width="68%" />
  <br />
  <sub>动态 8 线程分片可视化进度与实时速率监控 / Real-time multi-segment chunk visualization and per-thread telemetry.</sub>
</div>

---

## 为什么选择 BoltDL？ / Why BoltDL?

**BoltDL** 是一个**零外部 NuGet 包依赖**的纯手写 C# / `.NET 9` 下载引擎，从底层 HTTP 探测、动态分片位图到 HLS 流媒体切片并发拉取全部自主可控；同时将桌面 GUI、命令行 CLI 与浏览器 Native Messaging 宿主合为单一轻量二进制，无激活弹窗、无广告、绿色便携。  
**BoltDL** is a handcrafted C# / `.NET 9` download engine with **zero external NuGet dependencies**. From HTTP probing and dynamic range-chunking to concurrent HLS segment merging, everything is transparent, fast, and compiled into a single binary serving GUI, CLI, and Browser Native Messaging Host modes.

---

## 核心特性 / Key Features

- **纯自研动态多线程分段引擎 / Handcrafted Dynamic Multi-Segment Engine**
  - 支持 HTTP Range 动态切分、慢速分片自动窃取、断点续传、持久化分片位图（`ChunkMap`）、全局与单任务限速、HTTP/HTTPS/SOCKS 代理支持。
  - Dynamic HTTP Range segmentation, resumable chunk bitmaps (`ChunkMap`), global & per-task speed throttling, and proxy support.
- **原生 HLS 流媒体下载与合并 / Native HLS (`.m3u8`) Downloader**
  - 支持 `.m3u8` 播放列表解析、fMP4 / TS 分片并发下载与自动无损合并，配合浏览器扩展一键嗅探网页流媒体。
  - Concurrent `.m3u8` / fMP4 / TS segment fetching and lossless muxing paired with browser media sniffing.
- **安全与效率细节拉满 / Security & Productivity Built-In**
  - 跨域重定向自动剥离 Cookie 防止凭据泄漏；支持批量通配符 URL 下载、站点资源抓取器（Site Grabber）、多队列定时计划任务调度。
  - Automatic Cookie stripping on cross-origin redirects, wildcard batch downloads, Site Grabber, and multi-queue task scheduling.
- **单文件三形态 + Chromium MV3 扩展 / All-in-One Binary + Chromium MV3 Extension**
  - 单一可执行程序无缝支持 WinForms 桌面界面、命令行模式（`BoltDL.exe --help`）与 Chrome/Edge/Brave Native Messaging 宿主（`com.boltdl.host` + `BoltDL.Pipe` 命名管道通信）。
  - One executable powers the desktop GUI, CLI (`BoltDL.exe --help`), and Chromium MV3 Native Messaging Host (`com.boltdl.host`).

---

## 安装与下载 / Download & Installation

前往 [**GitHub Releases**](https://github.com/qingshanxua/BoltDL/releases/latest) 下载（附 `SHA256SUMS.txt`）：  
Download prebuilt packages with `SHA256SUMS.txt` from [**GitHub Releases**](https://github.com/qingshanxua/BoltDL/releases/latest):

| 发行包 / Package | 说明 / Description |
|---|---|
| `BoltDL-v*-win-x64-portable.zip` | Windows x64 完整包（含 `BoltDL.exe`、`boltdl-host.exe`、一键注册脚本 `install.ps1` 与 `extension/`） |
| `BoltDL-v*-win-arm64-portable.zip` | Windows ARM64 完整便携包 |
| `BoltDL-v*-browser-extension-mv3.zip` | 独立 Chromium MV3 浏览器扩展包（Chrome / Edge / Brave） |

### 浏览器扩展安装 / Browser Extension

1. 解压便携包后，在目录中运行 `powershell -ExecutionPolicy Bypass -File .\install.ps1` 自动将程序部署至 `%LOCALAPPDATA%\Programs\BoltDL` 并注册 Native Messaging Host（`com.boltdl.host`）。
2. 打开 Chrome / Edge 扩展管理页（`chrome://extensions`），开启**开发者模式（Developer Mode）**，点击**加载已解压的扩展程序（Load unpacked）**并选择 `extension/` 目录即可接管下载与嗅探媒体。

---

## 技术架构 / Architecture

- **核心与桌面端 / Core & UI**：C# / `.NET 9` (`net9.0-windows`, WinForms)，**0 个第三方 NuGet 依赖**（纯 .NET BCL 实现 `Net/`、`Http/`、`Dl/`）。
- **浏览器扩展 / Extension**：原生 JavaScript / HTML（Manifest V3，固定公钥导出扩展 ID：`hfcpmbdpkapfanmmcdlbablfjfikamfi`）。

---

## 源码构建 / Build from Source

要求 / Prerequisites：**.NET 9 SDK** (Windows)

```powershell
git clone https://github.com/qingshanxua/BoltDL.git
cd BoltDL

# 发布单文件自包含可执行程序 / Publish self-contained single-file binary
dotnet publish BoltDL.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./out

# 复制宿主副本并验证 CLI / Create native host copy & run CLI smoke check
Copy-Item ./out/BoltDL.exe ./out/boltdl-host.exe
./out/BoltDL.exe --help
```

---

## 开源协议 / License

本项目采用 **[PolyForm Noncommercial License 1.0.0](./LICENSE)**（`SPDX: PolyForm-Noncommercial-1.0.0`）发布。  
- ✅ 允许个人学习、研究与**非商业用途**下的免费使用、修改与分发。  
- ❌ **严禁任何商业用途**。

Licensed under the **[PolyForm Noncommercial License 1.0.0](./LICENSE)**. Free for personal and **noncommercial** use; **commercial use is strictly prohibited**.

---

## 作者开源桌面工具矩阵 / More Desktop Tools by [@qingshanxua](https://github.com/qingshanxua)

| 项目 / Project | 定位 / Category | 平台 / Platforms | 技术栈 / Stack |
|---|---|---|---|
| [**Lumina**](https://github.com/qingshanxua/Lumina) | 画廊级视觉资产库与极速看图器 / Visual Asset Manager & Viewer | Win / macOS / Linux | Electron + React 19 + Three.js |
| [**Strata (盘序)**](https://github.com/qingshanxua/Strata) | 纯 Rust 磁盘分区管理与数据恢复工作台 / Pure Rust Disk & Recovery Suite | Win (Core: Cross-Platform) | Rust (Edition 2024) + egui |
| [**PrismSnap (棱镜截图)**](https://github.com/qingshanxua/PrismSnap) | 全能截屏、长图拼接、离线 OCR 与录屏剪辑 / Screenshot, OCR & Recorder | Windows + macOS | .NET 10 + WPF / Avalonia |
| [**NeoArc**](https://github.com/qingshanxua/NeoArc) | 现代双主题多格式归档压缩管理器 / Modern Multi-Format Archive Studio | Windows | .NET 9 + WPF |
| [**BoltDL**](https://github.com/qingshanxua/BoltDL) | 零依赖多线程分段与 HLS 极速下载器 / Zero-Dep Multi-Thread & HLS Downloader | Windows + MV3 Ext | .NET 9 + WinForms |
