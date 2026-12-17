<div align="center">

<img src="docs/logo.png" width="84" height="84" alt="BiliPill Logo" />

# BiliPill

**一个极简、超轻量的 B 站纯音频播放器（Windows 桌面小胶囊 + Android 手机端）**

[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Android-0078D6?style=flat-square)](https://github.com/yoocoos/BiliPill)
[![Runtime](https://img.shields.io/badge/Stack-.NET%209%20WPF%20%2B%20Kotlin%20Compose-512BD4?style=flat-square)](https://github.com/yoocoos/BiliPill)
[![License](https://img.shields.io/badge/License-MIT-FB7299?style=flat-square)](LICENSE)

直接拉取 B 站 DASH 纯音频流播放，不加载网页、不解码视频画面、无 Electron / 浏览器内核负担，常驻桌面就像一枚安静的小胶囊。

</div>

---

## 预览

<div align="center">

**桌面悬浮小胶囊（头像环形粉色进度条 + 无缝滚动歌名）**

<img src="docs/preview-pill.png" alt="BiliPill Floating Pill" />

<br/><br/>

**点击头像展开的控制面板（Windows 桌面版）**

<img src="docs/preview-panel.png" width="360" alt="BiliPill Menu Panel" />

<br/><br/>

**Android 手机版实机效果（暗色过渡主题 + 环形进度条 + 自由攒歌单）**

<img src="docs/preview-android.png" width="280" alt="BiliPill Android Preview" />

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
前往本仓库右侧的 **[Releases](https://github.com/yoocoos/BiliPill/releases)** 页面下载对应平台的成品：
- **Windows 桌面版**：下载 `BiliPill.exe`（需已安装 [.NET 9.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0)），双击即用。
- **Android 手机版**：下载 `BiliPill-Android.apk`，直接安装到 Android 8.0+ 手机即可使用。

#### Android 手机版专属特性 (`android/`)
- **三套黑红极简护眼主题**：暗色过渡（柔和暗绯炭灰径向微光）、纯色暗色、亮色主题一键切换；
- **一键跳转 B 站 App 确认登录**：原生授权页直接拉起已登录的 B 站 App 确认登录（免输手机号/验证码），亦支持保存二维码扫码与桌面网页登录；
- **熄屏后台播放 + 通知栏 / 锁屏 / 蓝牙耳机切歌**：基于 Android 官方 Media3 ExoPlayer + `MediaSessionService`；
- **独立搜索与自由攒歌单**：搜歌不覆盖当前播放队列，点 `+` 加入播放列表、长按插播下一首，跨搜索混搭歌单自动本地持久化保存；
- **可选局域网 `22333` AI 控制接口**：在设置中一键开启并复制手机局域网地址，兼容电脑版全套 AI 点歌 / 混排接口。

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

## AI 小助手接入指南（让 AI 帮你点歌 / 切歌）

BiliPill 启动后会自动在 **仅限本机** 的 `http://127.0.0.1:22333` 开启轻量 HTTP JSON 控制接口（可在 `%LocalAppData%\BiliPill\config.json` 中通过 `ApiEnabled` / `ApiPort` 开关或修改端口），提供 **3 种零门槛接入方式**：

### 方式 A：直接调用本地 HTTP API（适合任意语言 / 前端桌宠 / Function Calling）
```bash
# 推荐 AI 精准选歌流程：先搜候选（返回标题/UP/分区/时长/播放量，且已智能音乐重排）再播选中的 BV
curl "http://127.0.0.1:22333/api/search?query=缘之空%20纯音乐&limit=6"
curl -X POST http://127.0.0.1:22333/api/play -H "Content-Type: application/json" -d "{\"bvid\":\"BV1Pi4y187i7\"}"

# 或直接一键智能搜索并点歌（内置音乐分区加权 + 自动降权解说/拆解/鬼畜/教学视频）
curl -X POST http://127.0.0.1:22333/api/search-play -H "Content-Type: application/json" -d "{\"query\":\"缘之空 纯音乐\"}"

# 查看当前正在听什么
curl http://127.0.0.1:22333/api/status

# 切到我的“音乐”收藏夹
curl -X POST http://127.0.0.1:22333/api/folder -H "Content-Type: application/json" -d "{\"name\":\"音乐\"}"

# 向当前列表追加一首或多首不同的歌（支持歌名关键词、BV号、B站链接混排，自动去重）
curl -X POST http://127.0.0.1:22333/api/queue/add -H "Content-Type: application/json" -d "{\"items\":[\"周杰伦 晴天\",\"缘之空 纯音乐\",\"BV1LLwseoEYr\"],\"position\":\"end\"}"

# 插播为下一首 / 清空并新建一个 AI 推荐歌单立即开播
curl -X POST http://127.0.0.1:22333/api/queue/add -H "Content-Type: application/json" -d "{\"items\":[\"起风了 买辣椒也用券\"],\"position\":\"next\"}"
curl -X POST http://127.0.0.1:22333/api/queue/add -H "Content-Type: application/json" -d "{\"items\":[\"夜的钢琴曲五\",\"千与千寻 总是多次\",\"夏天 久石让\"],\"replace\":true,\"playNow\":true,\"playlistTitle\":\"柚柚的深夜纯音乐\"}"

# 移除某首歌 / 清空列表
curl -X POST http://127.0.0.1:22333/api/queue/remove -H "Content-Type: application/json" -d "{\"keyword\":\"晴天\"}"
curl -X POST http://127.0.0.1:22333/api/queue/clear

# 下一首 / 暂停 / 调音量 / 隐藏药丸 / 显示药丸 / 关闭软件
curl -X POST http://127.0.0.1:22333/api/next
curl -X POST http://127.0.0.1:22333/api/pause
curl -X POST http://127.0.0.1:22333/api/volume -H "Content-Type: application/json" -d "{\"percent\":40}"
curl -X POST http://127.0.0.1:22333/api/hide
curl -X POST http://127.0.0.1:22333/api/show
curl -X POST http://127.0.0.1:22333/api/quit

# 获取标准 OpenAI Function Calling Tools JSON Schema
curl http://127.0.0.1:22333/api/schema
```

仓库 `integrations/` 目录已附带现成工具包（零第三方依赖）：
- `integrations/openai_tools.json`：直接传给 OpenAI / Gemini / DeepSeek 等大模型的 `tools` 参数；
- `integrations/bilipill_client.py`：Python 客户端与 `dispatch_tool_call(name, arguments)` 调度函数（支持配置 `exe_path` 或将 `BiliPill.exe` 放在同目录，检测到未启动时**自动拉起 `BiliPill.exe` 再点歌**）。

### 方式 B：MCP Server 接入（适合支持 MCP 的 AI 桌面助手）
仓库已内置纯 Python 标准库 MCP 桥接脚本 `integrations/mcp_server.py`（无需 `pip install` 任何依赖）：
```json
{
  "mcpServers": {
    "bilipill": {
      "command": "python",
      "args": ["<你的路径>/BiliPill/integrations/mcp_server.py"]
    }
  }
}
```

### 方式 C：CLI 命令行直控（适合仅支持执行命令的 Agent）
```bash
BiliPill.exe --cmd search-play "晴天 周杰伦"
BiliPill.exe --cmd folder "音乐"
BiliPill.exe --cmd next
BiliPill.exe --cmd queue-add "周杰伦 晴天"
BiliPill.exe --cmd queue-next "起风了"
BiliPill.exe --cmd volume 50
BiliPill.exe --cmd hide
BiliPill.exe --cmd show
BiliPill.exe --cmd quit
BiliPill.exe --cmd status
```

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
