# FLM GUI

FastFlowLM（FLM）的 Windows 图形化管理界面。FLM 是 AMD Ryzen AI NPU 上的本地推理运行时，只提供命令行；FLM GUI 把模型下载、服务启动、模型槽位、对话、语音转写和翻译集中到一个原生 WPF 窗口里。

[![CI](https://github.com/lyizhuo/FLM-GUI/actions/workflows/ci.yml/badge.svg)](https://github.com/lyizhuo/FLM-GUI/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyizhuo/FLM-GUI)](https://github.com/lyizhuo/FLM-GUI/releases)

![总览页（深色）](docs/screenshots/overview-dark.png)

## 功能

- **模型库**：浏览 FastFlowLM 模型目录，按类型/厂商分组和搜索，支持下载（HuggingFace 或 ModelScope）、校验、删除，以及按类型加载模型。
- **启动控制**：按 FLM 的 `llm` / `asr` / `embedding` / `decision` 四类槽位各选一个模型，一键启动 `flm serve`；每个槽位都支持显式「不加载」。
- **对话**：流式输出、思考内容、token 速度与用量统计，采样参数收在浮层里，只暴露 FLM 真正读取的字段。
- **语音转写**：整文件（Whisper）与流式（R2T2）转写；m4a/aac/wma/mp4 等 FLM 不能直读的格式会先用 Windows Media Foundation 转成 16 kHz 单声道 WAV；输出目录可配置并在完成后自动保存。
- **翻译**：独立的 Hy-MT2 / Hy-MT3 单轮翻译页，按模型族使用对应指令句式和完整语言表；最近翻译仅保存在内存中。
- **系统监控**：NPU / iGPU 通过 DXCore + PDH 读取，CPU 与内存走系统 API，服务未启动时也照常采样；读不到的时候显示 `—`，不编造百分比。
- **原生体验**：无边框窗口 + Windows 11 DWM 真圆角、明暗双主题、托盘图标、输入框首字符统一留白、WinUI 风格字体栈（Segoe UI Variable + Inter）。
- **FLM Core 更新**：设置页检查 GitHub Releases 并下载安装新版 FastFlowLM MSI（需要管理员授权；安装前可自动停止本地服务）。

## 系统要求

- Windows 11（x64）
- 支持 Ryzen AI 的 AMD 处理器（aie2 / aie2p NPU）
- 已安装 [FastFlowLM](https://github.com/ROCm/FastFlowLM) 1.0.14 或更新版本，且 `flm` 在 `PATH` 中（默认位置 `C:\Program Files\flm\flm.exe`）

## 下载

从 [Releases](https://github.com/lyizhuo/FLM-GUI/releases) 下载 `FLM-GUI-<version>-win-x64.zip`，解压后双击 `FlmGui.exe`。发布包是自包含单文件 exe，不需要安装 .NET 运行时。

发布包未签名，首次运行时 Windows SmartScreen 可能提示确认。

## 使用

1. 打开「模型库」，下载至少一个模型。
2. 回到「总览」，选择模型并点击「启动服务」。
3. 在「对话」「语音转写」或「翻译」页使用；服务配置与日志在「服务与 API」页。

数据位置：

- 设置：`%LOCALAPPDATA%\FlmGui\settings.json`
- 日志：`%LOCALAPPDATA%\FlmGui\logs\flm-gui.log`
- 模型目录：由 FLM 决定，默认 `%USERPROFILE%\.flm\models`；也读取用户环境变量 `FLM_MODEL_PATH`（指向父目录，FLM 会再拼 `models`）

## 从源码构建

需要 .NET 10 SDK。

```powershell
dotnet restore FlmGui.sln
dotnet build FlmGui.sln -c Release
dotnet test tests/FlmGui.Tests/FlmGui.Tests.csproj -m:1 --filter "FullyQualifiedName!~Integration"
dotnet test tests/FlmGui.UiTests/FlmGui.UiTests.csproj -m:1
```

- 测试需要串行执行（`-m:1`）；Core 的 `flm validate` 和 UI 的真实服务 E2E 会同时占用 NPU。
- E2E 用例检测不到运行中的 FLM 服务时会自动跳过；真实链路测试需要本机装有 `flm` 与对应模型。
- 离线或无 NPU 的受限环境里，Media Foundation 相关用例可能因系统访问限制失败。

### 打包

```powershell
pwsh scripts/publish.ps1
```

脚本会构建自包含单文件 `win-x64` 发布包，把 README 版本占位符替换后放进 `artifacts/FLM-GUI-<version>-win-x64/`，并生成同名 zip。

### 离屏界面快照

```powershell
src\FlmGui.App\bin\Debug\net10.0-windows\FlmGui.exe --render-snapshots <输出目录> --light
src\FlmGui.App\bin\Debug\net10.0-windows\FlmGui.exe --render-snapshots <输出目录> --dark
```

不弹出窗口即可渲染所有页面用于布局与对比度检查；强制主题只影响本次渲染，不会写入用户设置。

## 项目结构

```
FlmGui.sln
├─ src/
│  ├─ FlmGui.Core/   无 UI 依赖的核心库（CLI、HTTP/SSE、模型目录、下载、服务生命周期、更新、翻译、音频嗅探）
│  └─ FlmGui.App/    WPF 应用（ViewModels、Views、Controls、Theme、Services）
├─ tests/
│  ├─ FlmGui.Tests/    Core 单元测试与真实 flm CLI 集成测试
│  └─ FlmGui.UiTests/  ViewModel、布局、主题对比度、音频转换与真实链路 E2E
├─ scripts/publish.ps1
├─ packaging/README.txt
└─ docs/               调研文档与截图
```

设计原型保留在 `prototype` 分支。

## 技术栈

- .NET 10（LTS）+ WPF
- CommunityToolkit.Mvvm
- Hardcodet.NotifyIcon.Wpf
- NAudio（Media Foundation 音频转换）
- Vanara.PInvoke.DXCore / Pdh（系统负载读数）

## 许可

[MIT](LICENSE)

打包内嵌的 [Inter](https://rsms.me/inter/) 字体按 SIL Open Font License 1.1 分发，许可文本见发布包内 `Inter-LICENSE.txt`。

## 相关链接

- [FastFlowLM](https://github.com/ROCm/FastFlowLM)
- 接口调研与实现依据：[docs/RESEARCH.md](docs/RESEARCH.md)
