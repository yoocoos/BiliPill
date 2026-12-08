<div align="center">

<img src="docs/logo.png" width="84" height="84" alt="BiliPill Logo" />

# BiliPill

**一个极简、超轻量的 Windows 桌面 B 站纯音频小胶囊播放器**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?style=flat-square)](https://github.com/yoocoos/BiliPill)
[![Runtime](https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?style=flat-square)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-MIT-FB7299?style=flat-square)](LICENSE)

直接拉取 B 站 DASH 纯音频流播放，不加载网页、不解码视频画面、无 Electron / 浏览器内核负担，常驻桌面就像一枚安静的小胶囊。

</div>

---

## 预览

<div align="center">

**桌面悬浮小胶囊（头像环形粉色进度条 + 无缝滚动歌名）**

<img src="docs/preview-pill.png" alt="BiliPill Floating Pill" />

<br/><br/>

**点击头像展开的控制面板（扫码登录 / 万能链接直连 / 歌单 / 音量 / 透明度 / 尺寸）**

<img src="docs/preview-panel.png" width="380" alt="BiliPill Menu Panel" />

</div>

---

## 核心特性

- **纯音频极低占用**：仅请求 B 站 DASH 纯音频流（最高支持 192K AAC），通过本地回环代理送入 Windows 原生 Media Foundation 引擎播放，CPU 占用近乎 0%，告别网页开着 B 站吃内存的烦恼。
- **万能链接直连（免登录也能用）**：
  - 公开收藏夹链接（`favlist?fid=...`、`/ml...`）或纯数字 ID
  - UP 主视频合集（`lists/...?type=season`、`collectiondetail?sid=...`）
  - UP 主视频系列（`lists/...?type=series`、`seriesdetail?sid=...`）
  - 单视频 / 多 P 歌单视频（粘贴 `BV...` 自动拆分所有分 P；带 `?p=N` 自动定位到对应分 P；若单视频隶属合集则自动展开整张合集）
  - 手机 App 分享短链（`https://b23.tv/...`，支持直接粘贴整段分享文案）
- **官方扫码登录**：扫码同步你账号下全部**创建的收藏夹、订阅的收藏夹与订阅合集**，支持播放私密收藏夹与高码率音轨。
- **极简桌面美学**：
  - 纯黑扁平圆角胶囊，支持 **小 / 中 / 大** 三档预设尺寸一键切换；
  - 支持 **50% – 100%** 背景不透明度实时调节；
  - 环绕头像边缘的樱花粉圆形进度环 + 无缝循环跑马灯歌名；
  - 自动过滤并跳过收藏夹中已失效视频。
- **顺手交互与原生集成**：
  - 原生接入 Windows **SMTC 系统媒体控制**，直接响应物理键盘 / 蓝牙耳机的播放、暂停、切歌键；
  - 系统托盘常驻、自动记住上次窗口位置 / 播放源 / 曲目 / 音量 / 外观偏好。

---

## 快速上手

### 方式一：直接下载运行（推荐）
1. 前往本仓库右侧的 **[Releases](https://github.com/yoocoos/BiliPill/releases)** 页面下载最新的 `BiliPill.exe`。
2. 确保系统已安装 [.NET 9.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0)（若下载的是独立版则无需额外安装）。
3. 双击 `BiliPill.exe` 即可使用！

### 方式二：从源码自行编译
环境要求：Windows 10 (19041+) / Windows 11 + [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

```bash
git clone https://github.com/yoocoos/BiliPill.git
cd BiliPill

# 本地调试运行
dotnet run

# 发布单文件 Release（框架依赖，体积小）
dotnet publish BiliPill.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

---

## 操作指南

| 操作 | 功能 |
| :--- | :--- |
| **左键点击头像圆标** | 展开 / 收起控制面板（扫码登录、粘贴链接、切换收藏夹、选歌、音量、透明度、尺寸） |
| **左键点击 `▶` / `⏸`** | 播放 / 暂停 |
| **左键点击 `>`** | 下一首 |
| **右键点击 `>`** | 上一首 |
| **悬停胶囊滚动鼠标滚轮** | 快速调节音量 |
| **按住胶囊文字 / 空白处拖动** | 自由移动位置（自动记忆） |
| **右键点击胶囊** | 打开快捷菜单（切歌、播放模式、三档尺寸、封面/头像切换、置顶、隐藏托盘、退出） |
| **左键点击右下角托盘图标** | 快速隐藏 / 呼出悬浮胶囊 |

---

## 隐私与安全说明

- 本软件**不会**向任何第三方服务器上传你的任何数据，所有网络请求仅直接发往 Bilibili 官方接口及 CDN。
- 扫码登录获取的凭证与个人偏好仅保存在你本机的 `%LocalAppData%\BiliPill\config.json` 中；点击面板右上角「退出登录」即可清除本地登录信息。

---

## 贡献者 (Contributors)

- **Gemini 4 Neon** — 核心架构设计、全栈开发与交互打磨
- **鸢克斯 ([@yoocoos](https://github.com/yoocoos))** — 产品创意、UI 视觉原型设计、测试反馈与开源维护

---

## 免责声明与开源协议

- 本项目仅供个人学习、技术研究及日常轻量化听歌使用，与哔哩哔哩（Bilibili）官方无任何关联；所有音视频内容版权均归原平台及 UP 主所有。
- 本项目基于 [MIT License](LICENSE) 开源，欢迎 Star、Fork 与提 Issue / PR！
