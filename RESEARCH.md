# FastFlowLM GUI — 接口调研与需求结论

调研对象：`ROCm/FastFlowLM`，本地已装版本 **v1.0.14**（`C:\Program Files\flm\flm.exe`）。
所有结论均来自源码与实测，不是文档推测。

---

## 一、核心结论：GUI 必须「混合驱动」

FLM 不是一个完整的可编程平台，它的能力分成三层，**GUI 必须按层选择不同的驱动方式**：

| 层 | 能力 | GUI 的做法 |
|---|---|---|
| **HTTP（运行时）** | 推理、转写、模型列表、NPU 状态、版本探活 | 直接 HTTP 调用，实时、结构化 |
| **CLI（管理）** | 下载、删除、校验、更新 | `Process` 子进程 + 解析 stdout |
| **环境变量（配置）** | 模型目录、端口、日志级别 | 启动子进程时注入 |

**关键发现：`POST /api/pull` 是空壳**（`rest_handler.cpp:1874` 直接返回
`"Pull operation not implemented"`）。所以下载**只能**走 `flm pull` 子进程，
进度必须从 stdout 解析。这决定了 GUI 架构。

---

## 二、HTTP 接口清单（实测 + 源码核对）

默认 `127.0.0.1:52625`，**无鉴权**。Base path `/v1`。

### 推理类

| 方法 | 路径 | 说明 |
|---|---|---|
| POST | `/v1/chat/completions` | OpenAI Chat，支持 SSE 流式 |
| POST | `/v1/completions` | 传统补全 |
| POST | `/v1/responses` | OpenAI Responses API |
| POST | `/v1/messages` | Anthropic Messages 协议 |
| POST | `/v1/embeddings` | 向量嵌入 |
| POST | `/v1/audio/transcriptions` | **ASR 转写**（详见第三节） |
| POST | `/v1/systemone` | 决策模型（d3） |

### 管理与状态类

| 方法 | 路径 | 返回 |
|---|---|---|
| GET | `/v1/version` | `{version}`；**v1.0.14 的探活端点** |
| GET | `/v1/models` | 目录全量 + `capabilities` / `context_length` |
| GET | `/v1/models/{id}` | 单个条目 |
| GET | `/api/npu/status` | `{npu_available, active_requests, message}` |
| GET | `/api/ps` | 当前驻留的对话模型（ASR sidecar 不列出） |
| GET | `/api/tags` | Ollama 风格模型列表 |
| POST | `/api/show` | 单个模型详情 |
| POST | `/api/pull` | ⚠️ **未实现，恒返回错误** |

**更正（2026-12-07，实测 v1.0.14）：**

- `/health` **不存在**，返回 404。文档和本文件早先的记录都是错的。
- `/v1/flm/devices` **也不存在**：`server.cpp` 只注册了 `/api/npu/status`，
  二进制里没有 `flm/devices` 字符串。因此 v1.0.14 **拿不到 NPU/GPU 利用率**，
  只能拿到 NPU 是否可用和当前活动请求数。GUI 已降级为显示状态，不再伪造 0%。
- `GET /v1/models?installed=true` **没有实现**：它忽略参数，返回全量，
  响应里也没有 `installed` 字段。安装状态只能从 `flm list --json` 取。
  这是「模型库」页以 CLI 目录为主数据源、HTTP 目录只用于补充元数据的原因。
- 流式对话需要在请求里带 `stream_options: {include_usage: true}`，
  否则最后一帧没有 `usage`，UI 只能显示首字延迟和总耗时。

`/api/npu/status` 返回结构：

```json
{"npu_available": true, "active_requests": 0, "message": "NPU is available"}
```

当前项目对设备读数的处理：先试 `/v1/flm/devices`（为将来的版本保留），
404 时回退到 `/api/npu/status`；利用率未知就显示未知，不用 0% 填充。

---

## 三、对话采样参数（已核实）

`/v1/chat/completions` 支持的字段（全部实测文档核对）：

| 字段 | 范围 | 说明 |
|---|---|---|
| `temperature` | 0–2 | 0 = 贪心 |
| `top_p` | 0–1 | 核采样 |
| `top_k` | ≥ −1 | **FLM 扩展**；0/−1 = 关闭，1 = 贪心 |
| `min_p` | 0–1 | **FLM 扩展** |
| `presence_penalty` | −2–2 | |
| `frequency_penalty` | −2–2 | |
| `repetition_penalty` | > 0 | **FLM 扩展** |
| `repeat_last_n` | ≥ −1 | **FLM 扩展**，惩罚窗口 |
| `seed` | 任意整数 | 可复现 |
| `max_tokens` / `max_completion_tokens` | 正整数 | 两者都设时 `max_tokens` 优先；缺省 4096 |
| `min_tokens` | ≥ 0 | vLLM 风格 |
| `ignore_eos` | bool | 基准测试用 |
| `reasoning_effort` | 7 档 | `none/low/medium/high/xhigh/max` + `no_think` |

**不支持的字段**（服务端静默忽略，注意拼写不会报错）：
- `stop` — **序列不生效**
- `logit_bias`、`user`
- Ollama 风格 `options` 对象

→ GUI 因此**不提供** `stop` 和 `logit_bias`，避免用户以为设了有效。
`reasoning_effort: none` 对 gpt-oss 会返回 HTTP 400（无法关闭推理）。

采样顺序：penalties → 语法约束 → `top_k` → `top_p`/`min_p` → `temperature` → 采样。

---

## 四、ASR：流式到底支不支持？

**结论：支持，但只对 R2T2；Whisper 只能整文件。**

这是调研中最容易搞错的一点，因为两个来源给出了矛盾信号：

- `model_list.json` 里 **Whisper** 带 `"realtime-transcription"` 标签；
- 但 `server/rest_handler.cpp:3348` 的条件是
  `if (self_asr && stream)`，而 `self_asr` 来自
  `dynamic_cast<Qwen3_ASR*>(...)` —— **只有 R2T2 是 Qwen3_ASR 子类**。

所以以源码为准：**Whisper 收到 `stream=true` 不会流式返回**。

### 请求格式

`POST /v1/audio/transcriptions`，`multipart/form-data`：

| 字段 | 说明 |
|---|---|
| `file` | 音频文件（wav/flac/mp3/ogg，任意采样率与声道） |
| `model` | 模型 tag |
| `response_format` | `json` / `text` / `verbose_json` / `srt` / `vtt` |
| `language` | 语言名或 ISO 639-1；留空自动检测 |
| `prompt` | 上下文 / 热词 |
| `stream` | `true` 开启 SSE（**仅 R2T2 生效**） |
| `chunk_size_ms` | 80–2000，默认 1000（仅 R2T2） |
| `unfixed_token_num` | 末尾保留几个可变 token，默认 1 |

### 音频格式：只认 FLM 自带解码器

FLM v1.0.14 起不再用 FFmpeg：`src/common/audio/audio_decoder.cpp` 只用
dr_wav/dr_flac/dr_mp3（public domain / MIT-0）和 libvorbis/libopus（BSD-3），
并**明确拒绝 AAC**——嗅到 MP4 的 `ftyp` 或 ADTS 就返回
`"AAC/M4A/MP4 audio is not supported"`。上游 PR #809 的表格同样写着
`AAC (.m4a/.mp4/ADTS) | rejected`。它按文件内容嗅探，改后缀没用。

| 能直读 | 不能读 |
|---|---|
| WAV/RF64/W64/AIFF、FLAC、MP3、Ogg（Vorbis/Opus/FLAC）、WebM/Matroska（仅 Opus） | M4A/MP4/MOV/3GP（AAC）、裸 AAC(ADTS)、WMA、AMR、CAF、APE、WavPack |

GUI 因此在转写前把不支持的文件转成 **16 kHz 单声道 WAV**（FLM 反正要转成
这个格式）：`Core/Audio/AudioContainerSniffer` 按魔数判定容器，
`App/Services/AudioPreprocessor` 用 Windows Media Foundation（经 NAudio，MIT）
解码、降混、重采样。不打包 ffmpeg：官方 LGPL 构建会让发布包 +78–171 MB。

### 流式返回（SSE）

```
data: {"type":"transcript.text.delta","delta":"之前有顾客"}
data: {"type":"transcript.text.delta","delta":"自己带酒水，"}
data: {"type":"transcript.text.done","text":"之前有顾客自己带酒水，也没加收钱或者不让喝。"}
data: [DONE]
```

**重要语义：已发出的文本永不改写。** 所以 UI 可以安全地"只追加"渲染，
不需要处理回改/重排。这对 GUI 是极大的简化。

### 麦克风实时录音

**FLM 不提供麦克风接口。** R2T2 的 "real-time" 指的是**处理整个文件时
边解码边输出**，不是接收实时音频流。文档明确写了
"Live microphone streaming is not exposed yet"。

→ 如果 GUI 要做"按住说话"，必须**应用侧缓冲音频**，松开后整段提交。
这在原型里已如实标注为规划能力。

速度参考（RTF，越低越快）：160ms 块 0.88、480ms 块 0.37。160ms 以上即可跟上实时语速。

---

### 转写页与负载（GUI 侧实现，v0.1.9 起）

- **自动启动服务**：转写页在服务停止时按选中的 ASR 模型执行
  `flm serve -a <tag>`，不需要先回总览页；服务已在运行时不重启。
- **自动保存**：输出目录非空时，转写成功即写入该目录（同名自动编号）；
  为空才走“导出”对话框。
- **进度**：转换为真实百分比；R2T2 流式为段数 + 已用时；整文件请求 FLM
  没有进度事件，只显示已用时，不伪造百分比。
- **长音频超时**：整文件转写可能跑十几分钟，转写请求使用独立的无限超时
  HttpClient；普通 10 分钟超时会把它误杀成“已取消”。用户点停止才算取消。
- **日志**：`%LOCALAPPDATA%\FlmConsole\logs\flm-console.log`（5 MB 轮换），
  记录启动、服务状态与转写异常，不记录转录正文。Whisper 运行中每分钟写一行
  `Transcription still running`，状态行附带 NPU 负载；FLM 的模型生命周期行
  （`Transforming audio to text`、`Length of audio`、错误）会落盘，
  `/api/npu/status` 轮询不落盘且转写期间暂停。
- **转换临时文件**：默认 `%TEMP%\FlmConsole\audio`，请求结束即删；目录可在
  「存储与路径」页修改，可开启保留（最多 7 天，可手动清理）。
- **系统负载**：CPU 用 `GetSystemTimes`、内存用 `GlobalMemoryStatusEx`、
  NPU/iGPU 用 DXCore LUID + PDH `\GPU Engine(*)\Utilization Percentage`。
  2 秒采样，服务停止也照采；PDH 第一次采集没有基线。

---

## 五、模型目录结构

`model_list.json` 结构：`{ model_path, models: { family: { size: entry } } }`，
共 70 个 family / 99 个 tag（v1.0.14）。

单个 entry 的关键字段：

```json
{
  "name": "Qwen3.5-4B-NPU2",
  "size": 4000000000,
  "default_context_length": 32768,
  "vlm": true, "asr": false,
  "backend": "flm",
  "label": ["vision","reasoning","tool-calling"],
  "files": ["config.json","model.q4nx",...],
  "details": {"family":"qwen3.5","parameter_size":"4B","quantization_level":"Q4_K","think":true},
  "footprint": 4.2,
  "base_model": "nemotron3.5-bolt:e4b",   // 部分 tag 依赖别的 tag
  "flm_min_version": "1.0.14"
}
```

模型类型判定（按优先级）：`embed` → `decision(d3)` → `asr` → `vlm` → `llm`。

**依赖关系**：少数 tag 需要基础包（`base_model`），`flm list` 会标注
`(requires ...)`。删除基础模型时 FLM 会警告还有谁在依赖。GUI 必须显示这层关系。

---

## 六、CLI 命令面

```
flm version [--json]      → {"version":"1.0.14"}          ✅ 实测
flm port [--json]         → {"port":52625}                 ✅ 实测
flm validate [--json]     → {ready, npu_platform, ...}     ✅ 实测
flm list [--json] [--filter all|installed|not-installed]
flm pull <tag> [--force] [--modelscope] [--dry-run]
flm remove <tag>
flm check <tag>
flm serve [tag] [flags]
flm run <tag>
flm bench <tag>
flm uninstall hipep
```

### 实测输出

```json
// flm validate --json
{"amd_device_found":true,"npu_driver_ok":true,"npu_platform":"aie2p",
 "object":"npu_stack_validation","platform":"windows","ready":true}
```

```json
// flm list --json --filter installed  （节选）
{"models":[{"name":"whisper-v3:turbo","installed":true,"asr":true,
  "size":1000000000,"default_context_length":448,
  "details":{"family":"whisper-v3","parameter_size":"1B","quantization_level":"Q4_1"},
  "label":["audio","realtime-transcription","transcription"]}]}
```

### `flm pull` 的进度输出

stdout 用 ANSI 覆写同一行，约 1Hz：

```
[FLM]  Downloading: 42.3% (1298.4MB / 3072.0MB)
[FLM]  Downloading 3/8 files
[FLM]  Checking Hash...
[FLM]  Download completed: ...\model.q4nx
[FLM]  All downloads completed successfully!
```

GUI 需要 strip ANSI 后按行缓冲解析。`--dry-run` 可先预估体积，适合在
"下载"按钮上做二次确认。

### `flm serve` 关键参数

| 参数 | 默认 | 说明 |
|---|---|---|
| `-p / --port` | 52625 | |
| `--host` | 127.0.0.1 | |
| `-c / --ctx-len` | 模型自带 | 最小 512，向上取 2 的幂 |
| `--pmode` | performance | powersaver/balanced/performance/turbo |
| `-a / --asr <tag>` | — | ASR sidecar |
| `-e / --embed <tag>` | — | 向量 sidecar |
| `--decision <tag>` | — | d3 决策模型 |
| `-q / --q-len` | 10 | 请求队列 |
| `-s / --socket` | 10 | 最大连接 |
| `--prefix-cache-mb` | 4096 | |
| `--prefix-slots` | 8 | |
| `--max-loaded-models` | 1 | 仅接受 1 或 2 |
| `--auto-model` | off | 实验性路由 |
| `--quiet` | off | 减少日志 |
| `--cors-origins` | 本机 | |

启动成功标志：`[FLM] WebServer started on port 52625 with N I/O threads`
（`server.cpp:736`）。GUI 应以此行为 ready 信号，而不是固定 sleep。

**NPU 硬件上下文限制**：每设备仅 16 个 hwctx。LLM + Whisper + Embedding
三者同时加载可能超限（`DRM_IOCTL_AMDXDNA_CREATE_HWCTX IOCTL failed`）。
→ GUI 在组合选择时应预警，或提示拆成多进程多端口。

---

## 七、环境变量

| 变量 | 作用 |
|---|---|
| `FLM_MODEL_PATH` | 模型目录（**最高优先级**） |
| `FLM_SERVE_PORT` | 默认端口 |
| `FLM_BACKEND` | flm / core / oga-hipep |
| `FLM_KV_CACHE_BITS` | 8 / 16 |
| `FLM_LOG_CONTENT` | 1 = 日志含提示词（⚠️ 隐私） |
| `FLM_LOG_RAW_OUTPUT` | 1 = 输出原文 |
| `FLM_INSECURE_DOWNLOAD` | 1 = 跳过 TLS 校验（⚠️） |
| `FLM_DISABLE_UPDATE_CHECK` | 1 = 关闭版本检查 |
| `WHISPER_CACHE_DEQUANT` | 0 = 省内存但更慢 |
| `HIPEP_PKG_ROOT` | hip-ep 包路径 |

### 模型目录解析（`utils.cpp:254`）

```
FLM_MODEL_PATH  >  %USERPROFILE%\.flm  （Windows）
```

注意：`model_list.json` 里的 `model_path` 是相对可执行文件的，
但实际 `main.cpp:722` 把 `get_models_directory()` 传进了 `model_list` 构造函数，
**以环境变量为准**。实测本机模型在 `C:\Users\lyizhuo\.flm\models\`。

---

## 八、更新机制

FLM 自身**没有** `flm update` 命令。它只做启动时的版本检查
（`include/update.hpp`）：拉 GitHub Releases API，比 semver，
发现新版就打印下载链接 `flm-setup.msi`。

→ **GUI 要自己实现更新**：比对 `flm version --json` 与
GitHub `releases/latest`，下载 MSI，调 `msiexec /i`。

Release 资产（v1.0.14）：

| 文件 | 大小 |
|---|---|
| `flm-setup.msi` | 29.9 MB |
| `fastflowlm_1.0.14_windows_amd64.zip` | 39.6 MB |
| 多个 `.deb` / `.tar.gz`（Linux） | 30–77 MB |

---

## 九、需求梳理

### 原始 5 条

1. 管理已下载模型 + 下载新模型 → **模型库页**，含筛选/搜索/下载队列/删除/校验
2. ASR 音频转文稿 + 流式 → **语音转写页**，按模型能力自动启用流式
3. 管理模型路径 → **存储与路径页**，写用户环境变量 + 子进程注入
4. 管理 server mode 的 API → **服务与 API 页**，参数表单 + 命令预览 + 端点清单
5. 更新 FLM core → **设置页**，版本比对 + MSI 下载 + 静默安装

### 我补充的 8 条

6. **对话页** — 既然有 `chat/completions`，没有聊天界面很浪费。同时验证服务是否正常，也是 ASR 的下游（"发送到对话"）。
7. **总览仪表盘** — 驻留模型、NPU 可用状态/活动请求、版本状态一屏可见。
   v1.0.14 没有利用率接口，GPU/内存读数暂缺（见第二节的更正）。
8. **模型详情抽屉** — 能力、量化、文件清单、依赖关系、最低版本。用户装之前要知道会下载什么。
9. **下载预演** — 用 `pull --dry-run` 先看体积再确认，避免 4GB 白下。
10. **依赖与冲突提示** — `base_model` 依赖链；16 hwctx 上限导致的组合冲突。
11. **硬件自检** — `validate --json` 做成可视化体检报告，而不是让用户看 JSON。
12. **日志面板** — `serve` 的 stdout 需要有人接住并展示，出问题时是唯一线索。
13. **隐私提醒** — `FLM_LOG_CONTENT` 会把提示词写进日志。当前设置页只显示
    这条警告，尚未暴露开关；要加就必须真正把环境变量注入 serve 子进程。

---

## 十、技术选型：C# 是否合适

**结论：合适，是当前最优解。** 具体建议：

| 项 | 建议 | 理由 |
|---|---|---|
| 框架 | **.NET 8 + WPF** 或 **WinUI 3** | Windows-only 工具，系统集成最深 |
| 备选 | Avalonia | 若未来要 Linux（FLM 有 Linux 版） |
| MVVM | CommunityToolkit.Mvvm | 源码生成，样板代码少 |
| HTTP | 内置 `HttpClient` + `System.Text.Json` | 零依赖 |
| SSE | `HttpClient` + `ReadAsStreamAsync` 手写行解析 | 不需要额外库 |
| 子进程 | `System.Diagnostics.Process` + 异步 stdout | 注意 ANSI 剥离 |
| 打包 | MSIX 或单文件 self-contained | 避免要求用户装 runtime |

**关键设计约束：**

- **不要试图用 HTTP 做管理操作**：pull/remove 没有可用 API。
- **子进程生命周期**：GUI 退出时 `serve` 要不要留？建议可配置，默认随 GUI 关闭。
- **stdout 编码**：Windows 下 flm 输出在管道里可能不是 UTF-8，需显式设置 `StandardOutputEncoding`。
- **环境变量**：写用户级变量后，本进程的 `Environment.GetEnvironmentVariable` 不会刷新，要用 `SetEnvironmentVariable(..., User)` 并重启子进程。
- **端口占用**：启动前先探测，避免 serve 失败只在日志里报错。

**为什么不是 Electron/Tauri：** 需求 5 要调 `msiexec` 静默安装、需求 3 要写注册表环境变量、
需求 6 要拉起长驻子进程并解析 ANSI 输出——全是原生系统集成。
Web 技术栈在这几件事上都要绕路。而 UI 复杂度并不高，WPF 足够。

---

## 十一、原型说明

`prototype/index.html` — 直接用浏览器打开，无需构建、无需服务端。

- **7 个页面**，侧栏切换，`1`–`7` 数字键快捷跳转
- **深色 / 浅色**主题（Magpie 同款设计令牌）
- **数据真实**：24 个模型条目全部来自 v1.0.14 的 `model_list.json`
- **可交互**：模型详情抽屉、下载进度（真会跑完）、流式转写（逐段追加）、
  加载/卸载、对话发送、serve 命令实时生成、主题切换
- 所有操作**均为模拟**，不调用真实 flm

### 已验证的交互路径

| 路径 | 结果 |
|---|---|
| 侧栏 7 页切换 | ✅ |
| 模型库 24 卡渲染 + 4 种筛选 | ✅ |
| **按功能 / 按厂商 双分组** | ✅ |
| **采样参数弹窗（12 项，默认值回填）** | ✅ |
| 详情抽屉（R2T2 显示"支持流式"） | ✅ |
| 下载模拟 0→100%，计数 5→6 | ✅ |
| 流式转写 13 段逐段追加 + 光标 | ✅ |
| 整文件模式（Whisper 路径） | ✅ |
| 切模型自动禁用流式开关 | ✅ |
| serve 命令生成 `-a ... -c ... --pmode` | ✅ |
| 对话发送 + 统计行 + 参数回显 | ✅ |
| 深色主题 | ✅ |

### 第二轮修改（按反馈）

| # | 反馈 | 处理 |
|---|---|---|
| 1 | 字体要统一 | 移除衬线体，标题/统计/区块标题全部改无衬线 |
| 2 | 总览页快速操作块无意义 | 删除 |
| 3 | 对话页加采样参数菜单 | 新增弹窗，12 项参数，带「默认 / N 项修改」徽标 |
| 4 | 模型页按厂商分类 | 新增「按功能 / 按厂商」切换，10 个厂商 chips |
| 4 | 刷新按钮别跑到第二行 | 改 icon-only，紧邻搜索框 |
| 5 | 顶部搜索框无意义 | 删除 |
| 6 | 已加载模型显示 tok/s | 行内加入 `61.4 tok/s` |
| 7 | 首页两个设置按钮无意义 | 删除 |
| 8 | 右上角检查更新移到设置页 | 移入「FLM Core 更新」卡片头部 |

### 设计取舍

- **卡片密度**：模型库用卡片而非表格——每个模型需要同时展示 6 个属性
  （类型/参数/大小/上下文/能力/状态），表格会横滚。
- **流式可视化**：R2T2 的"只追加不改写"语义值得被看见，所以转写区用
  逐段 fade-in + 光标，而不是整体刷新。
- **命令预览**：serve 配置页实时显示等价 CLI 命令。既教学又便于用户
  复制到脚本里，也让参数对应关系透明。
- **中英混排**：术语（tag、参数名、端点）保留英文，说明用中文。
  用户面对的是 `r2t2:1.7b` 这样的标识符，翻译反而增加心智负担。

---

## 十二、待确认

1. **Linux 支持**？若需要，Avalonia 比 WPF 更合适，架构应尽早定。
2. **多服务实例**？FLM 支持多端口分工（LLM/ASR/Embed 各一进程）。原型目前
   只画了单实例，是否要支持"服务组"管理？
3. **麦克风录音**：需要应用侧缓冲，是否值得做？依赖额外的音频采集层。
4. **`bench` 集成**：`flm bench` 能出 CSV，是否要做成可视化性能图表？
5. **模型扩展（`--model-extension`）**：支持自定义目录加载模型，是否纳入？
