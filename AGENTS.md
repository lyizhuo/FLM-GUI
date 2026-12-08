# FLM Console — 项目说明

> 给接手开发的 agent 看的完整上下文。读完这份就能继续干活，不必重读历史对话。

---

## 一、项目是什么

**FastFlowLM（FLM）的图形化管理界面。** FLM 是 AMD 的本地推理运行时，跑在 Ryzen AI 的 NPU 上，只有 CLI，没有 GUI。这个项目补上 GUI。

- 上游：[ROCm/FastFlowLM](https://github.com/ROCm/FastFlowLM)
- 本机已验证版本：**v1.0.14**
- 平台：Windows 11（aie2p NPU）
- 当前状态：**功能完成，已出 Release 包（0.1.14），尚未配置应用自更新源**

---

## 二、硬约束（先读这段，否则会白干）

### 2.1 FLM 的接口真相

这些是我逐个实测/读源码确认的，**不要相信官方文档**——文档好几处和实现不一致。

| 事实 | 依据 |
|---|---|
| **`POST /api/pull` 是空壳**，恒返回错误 | `rest_handler.cpp:1391` |
| 下载**只能**通过 `flm pull` 子进程 | 同上，无 HTTP 替代 |
| **v1.0.14 没有 `/health` 端点**（文档写了，实际 404） | 实测 curl |
| 探活要用 **`/v1/version`** | 实测，所有版本都有；客户端已改 |
| **v1.0.14 没有 `/v1/flm/devices`**（利用率接口是假事实） | 实测 404 + 二进制里无此路径 |
| 设备读数只有 **`GET /api/npu/status`**：`npu_available` + `active_requests`，**没有利用率** | 实测 + `server.cpp:1122` |
| 流式对话要带 **`stream_options.include_usage=true`**，否则最后一帧无 usage | 实测 |
| **`?installed=true` 和 `installed` 字段都不实现** | 实测，返回全量且无该字段 |
| 安装状态**只能**从 `flm list --json` 取 | 唯一可靠来源 |
| 流式转写**只对 R2T2 生效** | `rest_handler.cpp` 的 `dynamic_cast<Qwen3_ASR*>` |
| Whisper 带 `realtime-transcription` 标签但**不支持流式** | 目录标签骗人，以源码为准 |
| `stop` 和 `logit_bias` 被**静默忽略** | `request_parameters.md:256` |
| `FLM_MODEL_PATH` 指**父目录**，FLM 自己拼 `models` | 实测：指 `.flm` 能找到模型，指 `.flm\models` 找不到 |
| 每类型只能驻留**一个**模型，类型可并发 | `server/index.md` |
| NPU 只有 **16 个硬件上下文**，LLM+ASR+Embedding 三者齐上可能超限 | 同上 |

### 2.2 模型类型与并发

FLM 的类型是 `llm` / `asr` / `embedding` / `decision`，**每类型各驻留一个**。

- 翻译模型（Hy-MT）属于 `llm` 类型 → **和对话模型互斥**
- 所以 UI 不能做"对话模型 + 语音模型"这种二分，必须按类型列槽位
- 对应 CLI：LLM/VLM 是位置参数，ASR 用 `-a`，Embedding 用 `-e`，Decision 用 `--decision`

### 2.3 音频上传的坑（踩过，别再踩）

`System.Net.Http.MultipartFormDataContent` 上传音频会得到 `"Could not decode audio data"`。原因：它写的是**不带引号**的 `name=file`，且把 `Content-Type` 排在 `Content-Disposition` 之前；FLM 的解析器只认 curl 那种格式。

**已解决**：`FlmServerClient.TranscribeAsync` 手写 multipart，格式照抄 curl：
- `Content-Disposition: form-data; name="file"; filename="x.mp3"`（带引号）
- `Content-Type: application/octet-stream`（**不能**改成 `audio/mpeg`，会解析失败）
- 先文件部分，后文本字段

不要"优化"这段代码。

### 2.4 音频格式：只认 FLM 自带解码器

FLM v1.0.14 起不再用 FFmpeg：`audio_decoder.cpp` 只用 dr_wav/dr_flac/dr_mp3 +
libvorbis/libopus（宽松许可），并**明确拒绝 AAC**。它按文件内容嗅探，改后缀没用。

| 能直读 | 不能读（要先转换） |
|---|---|
| WAV/RF64/W64/AIFF、FLAC、MP3、Ogg（Vorbis/Opus/FLAC）、WebM/Matroska（仅 Opus） | M4A/MP4/MOV/3GP（AAC）、裸 AAC(ADTS)、WMA、AMR、CAF、APE、WavPack |

GUI 在转写前把不支持的文件转成 16 kHz 单声道 WAV：`Core/Audio/AudioContainerSniffer`
判定容器，`App/Services/AudioPreprocessor` 用 Windows Media Foundation（经 NAudio）解码。
这是系统自带能力，不要换成打包 ffmpeg（发布包会 +78–171 MB，还带来 LGPL 义务）。
不要把 m4a 直接交给 FLM，也不要只按扩展名判断格式。

### 2.5 系统负载读数（不依赖 FLM）

FLM v1.0.14 没有负载接口（v1.0.15 才加 `/v1/flm/devices`），所以 GUI 直接读 Windows：

| 指标 | 接口 |
|---|---|
| NPU / iGPU | DXCore 枚举硬件适配器拿 LUID（NPU 用 `DXCORE_HARDWARE_TYPE_ATTRIBUTE_NPU`）+ PDH `\GPU Engine(*)\Utilization Percentage`；每个引擎按进程求和，再取该适配器最忙的引擎 —— 与任务管理器同源 |
| CPU | `GetSystemTimes` 两次采样求差值 |
| 内存 | `GlobalMemoryStatusEx` |

实测 qwen3:0.6b 推理时 NPU 引擎读数约 85%。采样在后台线程每 2 秒一次，**服务停着也照采**；
PDH 第一次采集没有基线，要等第二次才有百分比。依赖 Vanara.PInvoke.DXCore / Pdh（MIT）。

### 2.6 技术栈约束

| 项 | 决定 | 原因 |
|---|---|---|
| 框架 | **.NET 10 LTS + WPF** | Windows-only 工具，需系统集成（msiexec、注册表、长驻子进程） |
| 目标框架 | `net10.0-windows` / `net10.0` | .NET 11 是刚发布的非 LTS，生产不该绑 |
| MVVM | `CommunityToolkit.Mvvm` 8.4.0 | 微软维护，source generator 减少样板 |
| 托盘 | `Hardcodet.NotifyIcon.Wpf` 2.0.1 | WPF 托盘事实标准 |
| 字体 | **Inter**（内嵌 4 个权重） | 与 Magpie 一致；中文回退微软雅黑 |
| 窗口 | `WindowChrome` + **DWM 圆角 API** | 不能自绘圆角，会在不透明窗口上露出直角 |

**构建环境**：本机 .NET 10 SDK 由 scoop 安装，路径特殊：

```bash
export DOTNET_ROOT="/c/Users/lyizhuo/scoop/apps/dotnet-sdk-lts/current"
export PATH="/c/Users/lyizhuo/scoop/apps/dotnet-sdk-lts/current:$PATH"
# 系统 PATH 里的 dotnet 只有运行时没有 SDK，必须用上面这个
```

---

## 三、目录结构

```
FLM-GUI/
├─ prototype/            ← HTML 原型（设计稿，交互可玩）
│  ├─ index.html
│  ├─ app.css
│  ├─ app.js
│  └─ catalog.gen.js     ← 78 条真实模型数据
│
├─ src/
│  ├─ FlmConsole.Core/   ← 无 UI 依赖，可单测
│  │  ├─ Cli/            定位 flm.exe、子进程封装、ANSI 解析
│  │  ├─ Audio/          音频容器嗅探（判断 FLM 能否直读）
│  │  ├─ Catalog/        模型目录解析、下载服务、厂商映射
│  │  ├─ Http/           HTTP 客户端、SSE 解析、请求/响应契约
│  │  ├─ Server/         serve 进程生命周期
│  │  ├─ Hosting/        模型路径（环境变量 + 注册表）
│  │  ├─ Update/         FLM Core 的 GitHub 更新
│  │  └─ Models/         FlmModel 领域模型
│  │
│  └─ FlmConsole.App/    ← WPF
│     ├─ ViewModels/     MainViewModel + 7 个页面 VM
│     ├─ Views/Pages/    7 个页面
│     ├─ Controls/       无边框、DWM 圆角、自适应面板、托盘图标
│     ├─ Services/       主题、通知、设置持久化、**共享模型目录**、音频格式转换
│     ├─ Theme/          双主题调色板 + 全部控件样式
│     └─ Rendering/      离屏快照渲染器
│
├─ scripts/publish.ps1   ← Release 自包含单文件发布 + zip
├─ packaging/README.txt  ← 发布包内说明（@VERSION@ 由脚本替换）
│
└─ tests/
   ├─ FlmConsole.Tests/   93 个（含真实 flm.exe 集成测试、音频容器嗅探）
   └─ FlmConsole.UiTests/ 74 个（VM 行为、窗口尺寸、托盘菜单、配色对比度、负载读数、音频转换 + 真实对话/转写 E2E）
```

---

## 四、七个页面与设计决定

### 总览
- **启动控制面板在首位**：按类型列槽位，选完一键启动（可操作性优先于展示）
- 每个槽位都有显式「不加载」，默认就是它；至少选一个模型才能启动，
  不要默认给每种已安装类型都选中
- 监控卡：CPU / iGPU / 内存 / NPU 四项都读 Windows（见 2.5），侧栏卡片
  点击循环 NPU → iGPU → CPU → 内存；服务停着也照常显示
- FLM 服务只补充「活动请求 / 队列」这类只有它知道的信息，不要用假 0% 顶替
  缺失读数；拿不到就显示「—」或「可用」
- 顶栏**不放 NPU chip**。右上角是实时任务通知：左边转写卡（琥珀色），右边下载卡
  （蓝色）；完成后变绿并在 6–8 秒后消失，失败变红；空闲时两个卡都 Collapsed，
  只剩主题按钮。点卡片跳到对应页面。
- 转写卡：`正在转写`（模型 + 段数/整文件 + 已用时）、`转写完成`（段数 · 字符 · 用时）、
  `转写失败`（详情见日志）；不在这里显示 NPU 百分比。
- 下载卡：单模型显示 tag + 已下载/总字节 + 百分比；多个下载合并为
  `下载 N 个模型` 并显示总进度。完成/失败/取消都有独立状态。
- 任务成功 toast 不再弹（顶栏卡已经表达）；错误 toast 保留。
- 总览不再显示「已加载到 NPU」卡片，也不再请求 `/api/ps` 来填它；
  「最近活动」记录真实事件（应用启动、服务状态、模型加载、转写开始/完成/失败、
  下载完成/失败/取消），不要再放每秒轮询
- 侧栏性能卡的曲线：`PerfHistory` 是 `ObservableCollection`，MultiBinding 不会
  因集合项变化重算，必须靠 `PerfRevision` 标量每次更新触发；不要再写死固定曲线

### 模型库
- 卡片宽度**自适应**（`AutoFillPanel`，CSS `repeat(auto-fill, minmax(288px,1fr))` 语义）
- **所有类型按钮统一**：未装 → `下载` + `详情`；已装 → `加载` + `详情`。不要给某类型特殊按钮
- 分组可切：按功能 / 按厂商
- 详情抽屉打开时，底层工具栏/筛选/卡片区加 `BlurEffect`（2.5px），抽屉与 scrim 本身不模糊

### 语音转写
- **不要加顶部说明横幅**（用户明确要求删掉，页面自己能表达清楚）
- 流式开关在模型不支持时禁用，旁边用 `StreamHint` 说明原因
- 服务没启动时也能点「开始转写」：页面按选中的 ASR 模型自己拉起 `flm serve -a <tag>`，
  不要再要求用户先回首页
- 输出目录非空时，转写完成**自动写盘**（同名自动编号）；目录留空才走「导出」对话框
- 进度只用真实数据：转换为百分比；R2T2 流式为段数 + 已用时；整文件没有服务端进度，
  只显示已用时（不要编造百分比）
- **整文件转写没有超时**：`FlmServerClient` 给转写单独用无限超时的 HttpClient
  （1 小时 50 分的 Whisper 任务会跑十几分钟，普通 10 分钟超时会把任务杀掉并误报「已取消」）。
  只有用户点停止才是「已取消」；请求自行中断显示「失败」并写日志
- 应用日志：`%LOCALAPPDATA%\FlmConsole\logs\flm-console.log`（5 MB 轮换），
  设置页「打开日志」可打开；记录启动、服务状态、转写开始/结束/异常，不记录转录正文
- Whisper 没有进度事件：运行中每秒刷新「已用时 + NPU 负载」，每分钟向日志写一行
  `Transcription still running`；FLM 的 `Transforming audio to text`、`Length of audio`
  与错误行也会落盘，`/api/npu/status` 轮询不写日志，转写期间暂停该轮询
- 结果框内部滚动（`MaxHeight=540`），长文本不能把窗口顶高
- 「分块大小」在模型支持流式时**始终占位**、仅用 `IsEnabled` 跟随开关，
  否则开关切换会改变卡片高度、连带页面滚动条与宽度抖动
- 转换临时文件默认请求结束即删除；目录、保留开关、占用和手动清理在「存储与路径」页

### 对话
- 采样参数收在 popover，徽标显示"默认 / N 项修改"
- 只暴露 FLM **真正读取**的字段；`stop`/`logit_bias` 不出现

### 服务与 API
- 生成命令实时预览
- 端点列表 GET 用蓝色、POST 用绿色
- 服务日志过滤 `/api/npu/status` 轮询行，否则转写时满屏都是 status，看不到模型输出

### 存储与路径
- 显示 `FLM_MODEL_PATH` + **实际模型目录**（`<path>\models`）
- 路径不对时给出具体修复建议

### 设置
- **两个组件的更新要能分清**：FLM Console（本应用，尚无发布源）/ FLM Core（GitHub Releases）
- 开关类选项**左对齐纵排**，不要左右分散
- 不要写"两者可以各自升级"这种废话提示
- 诊断卡不要黄色 FLM_LOG_CONTENT 提示条；底部一行「应用日志 + 路径 + 打开日志」即可

---

## 五、UI/UX 规则（用户明确表达过的偏好）

1. **字体统一**，用 Inter
2. **无系统标题栏**，自绘，四角真圆角
3. **窗口尺寸不能写死超过屏幕**。默认 1100×720 DIP，按当前工作区收缩；
   记住上次正常大小，但恢复时若放不下就退回默认。参考 Magpie 的
   `MainWindow::_CreateWindow`：默认 980×690，超出工作区就按 80% 等比缩。
4. **文字对比度按 Magpie/WinUI 来**：主文字接近纯黑/纯白，次级文字必须
   ≥ 4.5:1（WCAG AA）。不要再回到淡灰提示（旧 faint 在浅色只有 2.1:1、
   深色只有 3.5:1）。实心主按钮的 `on-accent` 也必须 ≥ 4.5:1。
5. **不要没信息量的装饰文字**。以下都被用户点名删过：
   - 首页"启动后可直接在首页对话…无需再进服务页"
   - 设置页"两者可以各自升级"
   - 语音转写页顶部 API 说明横幅
   - 侧栏"Strix Halo / aie2p · NPU 可用"（改成了实时 NPU 值）
6. **卡片不要大片空白**，内容要和卡片高度匹配
7. **布局要主次分明**，像上面用户给的监控卡参考图：大数字 + 次要对比 + 曲线
8. **不要给用户假选项**。比如"预发布通道"——查了 FLM 最近 5 个 release 全是稳定版，所以删掉了

---

## 六、性能约束（用户第一要义：稳定、低占用、流畅）

**已修的最大问题**：每个页面首次打开都各自跑一次 `flm list`（2-5 秒子进程），导致切页面卡。

**现在的做法**：`IModelCatalog` 单例缓存，一次加载全员复用，只有"刷新目录"按钮传 `forceReload: true`。

**新页面绝对不要**自己在 `OnFirstActivateAsync` 里调 `flm list`——必须走 `IModelCatalog`。

**页面视图缓存**：`PageHost` 为每个 `PageViewModel` 保留一份视图实例。切页只换
`Content`，不再重新实例化 7 个页面；模型库 78 张卡片的视觉树不会在每次切回
时重建，滚动位置也保留。实测离屏导航：首次模型库 2.45s（分 6 张一批逐步
显示），切走再切回 **27ms**。

**模型库加载**：`flm list` 仍只跑一次；`ModelsViewModel` 以 6 张一批往
`VisibleModels` 追加，每批让出 `DispatcherPriority.Background` 给渲染/输入。
首批卡片出现前显示整页 loading，占位期间显示“正在载入 N/总数”。不要把
`ApplyFilters` 改回一次性添加全部卡片。

**线程规则**：`FlmServerHost.StateChanged`、`LogReceived`、`ModelDownloadService.ProgressChanged`
都可能来自后台线程。任何 `ObservableCollection` / 绑定属性更新都必须先
marshall 回 Dispatcher（`MainViewModel` 与 `ServerViewModel` 已做）。否则
启动服务时会抛 `CollectionView 不支持从调度程序线程以外的线程对其 SourceCollection
进行的更改`，整个进程直接崩。

**HTTP 客户端**：`FlmServerClient` 的请求必须用**绝对 URI**（`Endpoint(...)`）。
`HttpClient.BaseAddress` / `Timeout` 首次请求后不可再改；`Reconfigure(port)`
只能改 `_options`。曾经在启动服务时改 `BaseAddress`，导致
`This instance has already started one or more requests`，服务直接启动失败。

---

## 七、验证方式

### 7.1 离屏快照（主要手段）

```bash
src/FlmConsole.App/bin/Debug/net10.0-windows/FlmConsole.exe --render-snapshots /tmp/snaps --light
src/FlmConsole.App/bin/Debug/net10.0-windows/FlmConsole.exe --render-snapshots /tmp/snaps-dark --dark
```

渲染 7 页 × 2 宽度 = 14 张 PNG，**不弹窗口、不抢焦点**，跑完自动退出。
`--light` / `--dark` 可以强制某一套调色板，不修改用户保存的主题设置；
改配色时两套都要各渲染一遍看对比度。

> ⚠️ **不要试图扩展它渲染整个 shell（含侧栏/标题栏）**。试过，失败：`Window` 在 `Show()` 前不构建视觉树，把 `Content` 摘下来会切断 NameScope 和 DataContext 继承，所有绑定解析为空，PNG 显示错误状态。这个尝试已经回滚，别再重来。

### 7.2 测试

```bash
dotnet test FlmConsole.sln -m:1                 # 全部 167 个（93 Core + 74 UI）
dotnet test tests/FlmConsole.Tests              # 93 个，含真实 flm.exe
dotnet test tests/FlmConsole.UiTests            # 74 个，含真实对话/转写 E2E
```

**必须串行，而且要跨项目串行**：
- `xunit.runner.json` 的 `maxParallelThreads: 1` 只管单个项目内部。
- `dotnet test` 默认并行跑两个测试项目；Core 的 `flm validate` 和 UI 的
  live-server 请求会同时碰 NPU，实测会把服务里的流式转写卡死。
- 所以用 **`-m:1`**（或先跑 Core、再跑 UI）。

**E2E 测试会跳过**：检测不到服务就 return。想跑真实链路：

```bash
flm serve qwen3:0.6b -a r2t2:1.7b --port 52625 --quiet
dotnet test tests/FlmConsole.UiTests
```

- 语音样本：`%TEMP%\FLM-src\.github\script\npu_test\assets\asr_eval\en-long-0.mp3`
- 本机已装测试模型：`qwen3:0.6b`（对话）、`r2t2:1.7b`（流式 ASR）、
  `whisper-v3:turbo`（非流式 ASR）
- 测试期间**不要**同时跑别的 NPU 工具（`flm validate`、另一个 serve）。

### 7.3 不要用的方式

- ❌ **FlaUI / UIA3**：试过，拿不到稳定窗口句柄，13 个测试全超时。已删除。
- ❌ **截图抢前台**：用户明确反对（"不要占我前台，突然弹个窗影响我工作"）。只能用离屏渲染。

---

## 八、已完成 / 未完成

### 已完成
- Core 层全部（CLI、HTTP、SSE、目录、下载、服务生命周期、路径、更新）
- 7 个页面 VM + View
- 无边框窗口 + DWM 圆角
- 响应式卡片面板（1440/1100 离屏快照已看过：4 列 / 3 列都正常）
- 折叠侧栏 + 托盘
- Inter 字体内嵌 + 应用图标
- 真实对话链路 E2E（qwen3:0.6b，流式 + usage 统计）
- 真实 R2T2 流式转写 E2E（增量追加到最终文本）
- 设备接口降级（`/api/npu/status`：可用状态 + 活动请求）
- 设置项不再是假开关：主题、ModelScope、启动检查更新、更新前停服务
- Release 自包含包 `artifacts/FLM-Console-0.1.14-win-x64.zip`（74.7 MB exe）
- 167 个测试全绿（含真实对话/流式转写 E2E、m4a→WAV 转换、Windows 负载采样）
- 默认窗口 1100×720 DIP，按工作区收缩并记住上次大小
- 语音转写可设置输出目录：导出直接写盘、重名自动编号；路径持久化
- 模型库切页缓存 + 分批加载；loading/empty 占位；切回实测 27ms
- 托盘右键菜单改为在任务栏上方右对齐，不再弹到屏幕右下角
- 明暗两套文字调色重做（Magpie/WinUI 风格），所有可读文字 ≥ 4.5:1；
  主按钮/用户气泡的 on-accent 文字也按主题选黑或白；原型同步
- 深色控件层重做：输入框/按钮/边框与卡片分离；开关关闭态有独立轨道和
  浅色滑钮；托盘菜单、ToolTip、ProgressBar 使用主题色，不落回系统浅色
- 首页启动槽位显式提供「不加载」选项，默认不预选；至少选一个模型才能启动
- 修复启动服务闪退：后台状态事件统一 marshal 回 UI；HttpClient 改用绝对 URI，
  端口重配不再改 BaseAddress；真实启动 qwen3:0.6b → 停止全流程已跑通
- 语音转写支持 m4a/aac/wma/mp4 等 FLM 不认识的格式：本地转 16 kHz WAV 后再上传，
  带转换进度、临时文件清理和可读的错误提示（NAudio + Media Foundation）
- 转写页服务未运行时自动按选中 ASR 模型启动 `flm serve`；输出目录非空时完成即自动保存
- 长音频转写不再被 10 分钟 HTTP 超时误杀；用户取消与请求中断分开显示
- 长任务可观测：状态带 NPU 负载，日志每分钟一行进度、模型生命周期行落盘，
  转写期间不再刷 `/api/npu/status`
- 顶栏 NPU chip 删除，改为转写/下载实时任务卡；下载进度支持多任务合并；
  任务成功 toast 去重
- 总览移除已加载模型卡及对应 `/api/ps` 请求；最近活动接真实事件；
  服务日志过滤设备轮询
- 侧栏性能曲线修复：`PerfRevision` 触发原先不会响应集合项变化的 MultiBinding
- 模型详情抽屉打开时，底层页面应用 BlurEffect
- 负载读数接入 Windows：DXCore + PDH 读 NPU/iGPU，`GetSystemTimes` 读 CPU，
  `GlobalMemoryStatusEx` 读内存；2 秒后台采样，不依赖 FLM 版本
- 转换临时文件可配置目录、可开启保留；存储页显示占用并支持立即清理

### 未完成
1. **折叠侧栏的视觉未验收**（原因见 7.1 的警告；需要别的截图手段）
2. **FLM Console 自更新未实现**（缺发布源；设置页明确写「仅本地构建」）
3. 发布包未签名（SmartScreen 会提示）

### 工作区状态

本次修改已在分支 `lyizhuo/harlequin` 提交。**接手时先跑**
`dotnet build` + `dotnet test FlmConsole.sln -m:1`。

---

## 九、协作约定

- 用户会先审原型（`prototype/`），原型过了才动代码。**不要跳过这一步直接改 WPF。**
- 用户对"废话文字"零容忍。加任何说明性文案前想一想：用户不知道这个会怎样？
- 改动涉及 FLM 行为时，**去 `src/` 和 `docs/` 里查证**，不要凭记忆或官方文档。
- 提交信息用英文写清"为什么"，不用罗列改了哪些文件。
- 提交前必须 `dotnet test FlmConsole.sln -m:1` 全绿（理由见 7.2）。

---

## 十、关键文件索引

| 想改什么 | 看哪个文件 |
|---|---|
| FLM 输出解析 | `Core/Cli/AnsiLineSplitter.cs`（pull 进度靠它） |
| 音频上传 | `Core/Http/FlmServerClient.cs` 的 `TranscribeAsync`（手写 multipart，别动） |
| 音频格式判定 / 本地转换 | `Core/Audio/AudioContainerSniffer.cs` + `App/Services/AudioPreprocessor.cs`（Media Foundation，别换成 ffmpeg） |
| 转换目录 / 保留 / 清理 | `App/Services/AudioConversionFiles.cs` + `StorageViewModel`（存储与路径页） |
| 系统负载读数 | `App/Services/SystemMetricsSampler.cs`（DXCore + PDH，别用假 0%） |
| 应用日志 | `App/Services/AppLog.cs`（`%LOCALAPPDATA%\FlmConsole\logs`，5 MB 轮换） |
| HTTP 端口重配 | `Core/Http/FlmServerClient.cs` 的 `Endpoint()` / `Reconfigure()`（绝对 URI） |
| 后台事件 marshal | `App/ViewModels/MainViewModel.cs` 的 `_dispatcher` 分发 |
| 模型类型判定 | `Core/Catalog/FlmModelParser.cs` |
| serve 参数 | `Core/Server/FlmServerHost.cs` 的 `ServeSettings.ToArguments()` |
| 页面卡顿 | `App/Services/ModelCatalog.cs` |
| 切页视图缓存 | `App/Controls/PageHost.cs` |
| 模型库分批加载 | `App/ViewModels/Pages/ModelsViewModel.cs` 的 `ApplyFiltersAsync` |
| 托盘菜单位置 | `App/Controls/TrayMenuPositioner.cs` |
| 首页槽位不加载 | `App/ViewModels/Pages/LaunchSlot.cs` 的 `LaunchSlotChoice` |
| 窗口外观 | `App/Controls/ChromeHelper.cs` + `DwmCorners.cs` |
| 默认窗口尺寸 | `App/Controls/WindowSizing.cs`（工作区收缩 + 记忆大小） |
| 所有控件样式 | `App/Theme/Styles.xaml` |
| 配色 | `App/Theme/Palette.Light.xaml` / `Palette.Dark.xaml` |
| 对比度回归 | `tests/FlmConsole.UiTests/PaletteContrastTests.cs`（≥4.5:1） |
| 卡片自适应 | `App/Controls/AutoFillPanel.cs` |
| 原型设计依据 | `RESEARCH.md`（完整接口调研） |












