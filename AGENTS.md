# FLM Console — 项目说明

> 给接手开发的 agent 看的完整上下文。读完这份就能继续干活，不必重读历史对话。

---

## 一、项目是什么

**FastFlowLM（FLM）的图形化管理界面。** FLM 是 AMD 的本地推理运行时，跑在 Ryzen AI 的 NPU 上，只有 CLI，没有 GUI。这个项目补上 GUI。

- 上游：[ROCm/FastFlowLM](https://github.com/ROCm/FastFlowLM)
- 本机已验证版本：**v1.0.14**
- 平台：Windows 11（aie2p NPU）
- 当前状态：**原型已定稿，WPF 代码约完成 85%，未发布**

---

## 二、硬约束（先读这段，否则会白干）

### 2.1 FLM 的接口真相

这些是我逐个实测/读源码确认的，**不要相信官方文档**——文档好几处和实现不一致。

| 事实 | 依据 |
|---|---|
| **`POST /api/pull` 是空壳**，恒返回错误 | `rest_handler.cpp:1874` |
| 下载**只能**通过 `flm pull` 子进程 | 同上，无 HTTP 替代 |
| **v1.0.14 没有 `/health` 端点**（文档写了，实际 404） | 实测 curl |
| 探活要用 **`/v1/version`** | 实测，所有版本都有 |
| **`?installed=true` 和 `installed` 字段都不实现** | 实测，返回全量且无该字段 |
| 安装状态**只能**从 `flm list --json` 取 | 唯一可靠来源 |
| 流式转写**只对 R2T2 生效** | `rest_handler.cpp:3348` 的 `dynamic_cast<Qwen3_ASR*>` |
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

### 2.4 技术栈约束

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
│  └─ catalog.gen.js     ← 24 条真实模型数据
│
├─ src/
│  ├─ FlmConsole.Core/   ← 无 UI 依赖，可单测
│  │  ├─ Cli/            定位 flm.exe、子进程封装、ANSI 解析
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
│     ├─ Services/       主题、通知、设置持久化、**共享模型目录**
│     ├─ Theme/          双主题调色板 + 全部控件样式
│     └─ Rendering/      离屏快照渲染器
│
└─ tests/
   ├─ FlmConsole.Tests/   62 个（含真实 flm.exe 集成测试）
   └─ FlmConsole.UiTests/ 26 个（ViewModel 行为 + 真实转写 E2E）
```

---

## 四、七个页面与设计决定

### 总览
- **启动控制面板在首位**：按类型列槽位，选完一键启动（可操作性优先于展示）
- 监控卡：NPU/iGPU/内存三视图切换，带 sparkline
- 侧栏底部只放紧凑 chip（`Strix Halo · NPU x%`），不放完整监控 —— 232px 太窄画不了曲线

### 模型库
- 卡片宽度**自适应**（`AutoFillPanel`，CSS `repeat(auto-fill, minmax(288px,1fr))` 语义）
- **所有类型按钮统一**：未装 → `下载` + `详情`；已装 → `加载` + `详情`。不要给某类型特殊按钮
- 分组可切：按功能 / 按厂商

### 语音转写
- **不要加顶部说明横幅**（用户明确要求删掉，页面自己能表达清楚）
- 流式开关在模型不支持时禁用，旁边用 `StreamHint` 说明原因

### 对话
- 采样参数收在 popover，徽标显示"默认 / N 项修改"
- 只暴露 FLM **真正读取**的字段；`stop`/`logit_bias` 不出现

### 服务与 API
- 生成命令实时预览
- 端点列表 GET 用蓝色、POST 用绿色

### 存储与路径
- 显示 `FLM_MODEL_PATH` + **实际模型目录**（`<path>\models`）
- 路径不对时给出具体修复建议

### 设置
- **两个组件的更新要能分清**：FLM Console（本应用，尚无发布源）/ FLM Core（GitHub Releases）
- 开关类选项**左对齐纵排**，不要左右分散
- 不要写"两者可以各自升级"这种废话提示

---

## 五、UI/UX 规则（用户明确表达过的偏好）

1. **字体统一**，用 Inter
2. **无系统标题栏**，自绘，四角真圆角
3. **不要没信息量的装饰文字**。以下都被用户点名删过：
   - 首页"启动后可直接在首页对话…无需再进服务页"
   - 设置页"两者可以各自升级"
   - 语音转写页顶部 API 说明横幅
   - 侧栏"Strix Halo / aie2p · NPU 可用"（改成了实时 NPU 值）
4. **卡片不要大片空白**，内容要和卡片高度匹配
5. **布局要主次分明**，像上面用户给的监控卡参考图：大数字 + 次要对比 + 曲线
6. **不要给用户假选项**。比如"预发布通道"——查了 FLM 最近 5 个 release 全是稳定版，所以删掉了

---

## 六、性能约束（用户第一要义：稳定、低占用、流畅）

**已修的最大问题**：每个页面首次打开都各自跑一次 `flm list`（2-5 秒子进程），导致切页面卡。

**现在的做法**：`IModelCatalog` 单例缓存，一次加载全员复用，只有"刷新目录"按钮传 `forceReload: true`。

**新页面绝对不要**自己在 `OnFirstActivateAsync` 里调 `flm list`——必须走 `IModelCatalog`。

---

## 七、验证方式

### 7.1 离屏快照（主要手段）

```bash
src/FlmConsole.App/bin/Debug/net10.0-windows/FlmConsole.exe --render-snapshots /tmp/snaps
```

渲染 7 页 × 2 宽度 = 14 张 PNG，**不弹窗口、不抢焦点**，跑完自动退出。

> ⚠️ **不要试图扩展它渲染整个 shell（含侧栏/标题栏）**。试过，失败：`Window` 在 `Show()` 前不构建视觉树，把 `Content` 摘下来会切断 NameScope 和 DataContext 继承，所有绑定解析为空，PNG 显示错误状态。这个尝试已经回滚，别再重来。

### 7.2 测试

```bash
dotnet test                                    # 全部 88 个
dotnet test tests/FlmConsole.Tests             # 62 个，含真实 flm.exe
dotnet test tests/FlmConsole.UiTests           # 26 个，含真实转写 E2E
```

**xUnit 必须串行**：`xunit.runner.json` 里 `maxParallelThreads: 1`。并行会让 NPU 请求互相干扰，表现为"测试宿主崩溃"。

**E2E 测试会跳过**：检测不到服务就 return。想跑真实转写要先启动服务并加载一个 ASR 模型（`flm serve -a <asr-tag>`，tag 取 `flm list` 里的 ASR 条目）。

### 7.3 不要用的方式

- ❌ **FlaUI / UIA3**：试过，拿不到稳定窗口句柄，13 个测试全超时。已删除。
- ❌ **截图抢前台**：用户明确反对（"不要占我前台，突然弹个窗影响我工作"）。只能用离屏渲染。

---

## 八、已完成 / 未完成

### 已完成
- Core 层全部（CLI、HTTP、SSE、目录、下载、服务生命周期、路径、更新）
- 7 个页面 VM + View
- 无边框窗口 + DWM 圆角
- 响应式卡片面板
- 折叠侧栏 + 托盘
- Inter 字体内嵌
- 88 个测试

### 未完成
1. **模型库页的自适应面板还没在实机视觉验收**（逻辑测过，像素没看过）
2. **对话链路未测**（本机只有 whisper，没有对话模型。候选：`hy-mt3-flash:1.8b`，1.8 GB）
3. **流式转写未真实跑过**（代码按源码实现对，需 R2T2，3.9 GB）
4. **折叠侧栏的视觉未验收**（原因见 7.1 的警告）
5. **FLM Console 自更新未实现**（缺发布源）
6. **Release 构建/打包未做**（目前只有 Debug）

### 未提交的改动

工作区有一批未提交修改（字体、圆角、共享目录、原型迭代）。`git status` 会看到。**先跑一遍 `dotnet build` + `dotnet test` 确认通过再提交。**

---

## 九、协作约定

- 用户会先审原型（`prototype/`），原型过了才动代码。**不要跳过这一步直接改 WPF。**
- 用户对"废话文字"零容忍。加任何说明性文案前想一想：用户不知道这个会怎样？
- 改动涉及 FLM 行为时，**去 `src/` 和 `docs/` 里查证**，不要凭记忆或官方文档。
- 提交信息用英文写清"为什么"，不用罗列改了哪些文件。
- 提交前必须 `dotnet test` 全绿。

---

## 十、关键文件索引

| 想改什么 | 看哪个文件 |
|---|---|
| FLM 输出解析 | `Core/Cli/AnsiLineSplitter.cs`（pull 进度靠它） |
| 音频上传 | `Core/Http/FlmServerClient.cs` 的 `TranscribeAsync`（手写 multipart，别动） |
| 模型类型判定 | `Core/Catalog/FlmModelParser.cs` |
| serve 参数 | `Core/Server/FlmServerHost.cs` 的 `ServeSettings.ToArguments()` |
| 页面卡顿 | `App/Services/ModelCatalog.cs` |
| 窗口外观 | `App/Controls/ChromeHelper.cs` + `DwmCorners.cs` |
| 所有控件样式 | `App/Theme/Styles.xaml` |
| 配色 | `App/Theme/Palette.Light.xaml` / `Palette.Dark.xaml` |
| 卡片自适应 | `App/Controls/AutoFillPanel.cs` |
| 原型设计依据 | `RESEARCH.md`（完整接口调研） |
