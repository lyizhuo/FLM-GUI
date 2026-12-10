FLM Console @VERSION@
=====================

FastFlowLM 的 Windows 图形界面。模型下载、服务启动、对话、语音转写都在
一个窗口里完成；FLM 本身仍然是那个命令行运行时，本应用只是它的前端。

运行要求
--------
- Windows 11（x64）
- 支持 Ryzen AI 的 AMD 处理器（aie2 / aie2p NPU）
- 已安装 FastFlowLM 1.0.14 或更新版本，且 `flm` 可在 PATH 中找到
  （默认安装位置：C:\Program Files\flm\flm.exe）
- 若使用自定义模型目录，设置 FLM_MODEL_PATH；FLM 会在该目录下读写
  `models` 子目录

启动
----
双击 FlmConsole.exe。不需要安装 .NET 运行时：这个包是自包含的。

首次使用
--------
1. 打开「模型库」，下载至少一个模型。
2. 回到「总览」，选择模型并点击「启动服务」。
3. 在「对话」或「语音转写」页使用；服务与端口配置在「服务与 API」。

数据位置
--------
- 应用设置：%LOCALAPPDATA%\FlmConsole\settings.json
- 模型：由 FLM 决定，通常是 %USERPROFILE%\.flm\models

说明
----
- 本包未签名，Windows 可能在首次运行时显示 SmartScreen 提示。
- 关闭窗口默认最小化到托盘；托盘菜单的「退出」才会结束进程。
- NPU / iGPU 负载由 Windows 性能计数器读取；FLM Core 只补充可用状态和
  活动请求数，读不到利用率时不会显示编造的百分比。
