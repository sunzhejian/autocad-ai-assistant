<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/wordmark-dark.svg">
    <img src="docs/assets/wordmark.svg" width="548" alt="AutoCAD AI Assistant">
  </picture>
</p>

<h3 align="center">把草图转成可编辑的 CAD 图元</h3>
<p align="center">Draft cross sections, import PDFs and check dimensions in AutoCAD.</p>

<p align="center">
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/releases/latest"><img src="docs/assets/icons/download.svg" width="15" height="15" align="absmiddle" alt="">下载</a>&thinsp;
  <a href="#安装"><img src="docs/assets/icons/book.svg" width="15" height="15" align="absmiddle" alt="">安装</a>&thinsp;
  <a href="#双孔箱涵示例"><img src="docs/assets/icons/draft.svg" width="15" height="15" align="absmiddle" alt="">示例</a>&thinsp;
  <a href="#常用命令"><img src="docs/assets/icons/terminal.svg" width="15" height="15" align="absmiddle" alt="">命令</a>&thinsp;
  <a href="CHANGELOG.md"><img src="docs/assets/icons/changes.svg" width="15" height="15" align="absmiddle" alt="">更新</a>&thinsp;
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/issues/new/choose"><img src="docs/assets/icons/chat.svg" width="15" height="15" align="absmiddle" alt="">反馈</a>
</p>

<p align="center">
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/releases/latest"><img src="https://img.shields.io/github/v/release/sunzhejian/autocad-ai-assistant?label=Release&amp;logo=github&amp;logoColor=white&amp;color=1467dd" alt="Latest release" height="20"></a>
  <a href="docs/precision-1.6.15.md"><img src="docs/assets/badges/source.svg" alt="Source 1.6.15" height="20"></a>
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/actions/workflows/regression.yml"><img src="https://img.shields.io/github/actions/workflow/status/sunzhejian/autocad-ai-assistant/regression.yml?branch=main&amp;label=CI&amp;logo=githubactions&amp;logoColor=white" alt="GitHub Actions" height="20"></a>
  <a href="docs/INSTALL.md"><img src="docs/assets/badges/autocad.svg" alt="AutoCAD 2024" height="20"></a>
  <a href="docs/INSTALL.md"><img src="docs/assets/badges/windows.svg" alt="Windows x64" height="20"></a>
  <a href="CONTRIBUTING.md"><img src="docs/assets/badges/dotnet.svg" alt="C# · .NET Framework 4.8" height="20"></a>
</p>

<p align="center">
  <a href="README.en.md"><img src="docs/assets/icons/globe.svg" width="16" height="16" align="absmiddle" alt="Switch to English"></a>
  <strong>简体中文</strong> &nbsp;·&nbsp; <a href="README.en.md" lang="en">English</a>
</p>

**AutoCAD AI 助手** 是面向水利与土木制图的 AutoCAD 2024 插件。用文字或截图起稿，插件先检查单位和几何关系，画完再核对尺寸和填充面积。每个图元都能单独编辑，按 `U` 可撤销整批绘制。

## 双孔箱涵示例

不用模型密钥就能试画。箱涵外框为 600 × 300&nbsp;cm，每孔净空为 240 × 220&nbsp;cm。

<a href="examples/twin-box-culvert.json">
  <picture>
    <source media="(max-width: 640px)" srcset="docs/assets/culvert-compact.svg">
    <img src="docs/assets/culvert.svg" width="920" alt="双孔箱涵示意图。3 条闭合多段线、1 个带双孔的填充和 4 个标注，单位为厘米。">
  </picture>
</a>

1. [安装插件](#安装)后，打开[示例计划](examples/twin-box-culvert.json)，点击 **Download raw file** 保存 JSON。
2. 在 AutoCAD 中新建空白毫米图，输入 `AIPLAN`，粘贴 JSON 文件的完整路径并回车。
3. 用 `DIST` 量取外框的宽度。模型空间实长为 **6,000 mm**，尺寸标注按源单位显示 **600**。选中剖面线，可核对两个孔是否都留空。

> 示例使用演示尺寸。配图按示例几何绘制，便于对照。已在公开安装包 v1.6.4 和当前源码 v1.6.15 中分别验证。

<details>
<summary>想用 AI 画同一张图？展开查看示例提示词</summary>

配置模型后，在 `AI` 面板发送下面的要求，再用示例计划的尺寸复核结果。

> 画一个双孔箱涵横断面，单位为厘米。外宽 600，高 300。顶板、底板、两侧墙和中墙均厚 40。两个孔并排、等宽。标注外宽、外高、左孔净宽和右孔净高。用 45° 斜线填充混凝土，孔内留空。

</details>

## 安装

适用于 **Windows x64 · AutoCAD 2024 · .NET Framework 4.8**。插件界面为中文。

1. 到 [GitHub Releases](https://github.com/sunzhejian/autocad-ai-assistant/releases/latest) 下载 `win64.zip` 和对应的 `.sha256` 校验文件。
2. [核对校验值](docs/INSTALL.md)后完整解压，双击 `Install.cmd`。
3. 保存图纸，重启 AutoCAD。打开 **AI 制图** 选项卡，或在命令行输入 `AI`。

**版本选择**　公开安装包目前为 [v1.6.4](https://github.com/sunzhejian/autocad-ai-assistant/releases/tag/v1.6.4)。如需测点 CSV 导入、自动标注避让和填充边界读回，请按[构建说明](CONTRIBUTING.md)安装 `main` 分支的 v1.6.15。

## 按手头的资料选择画法

| 手头的资料 | 在 CAD 里怎么做 | 需要的配置 |
| --- | --- | --- |
| 文字或草图 | 输入 `AI`，描述形状和尺寸，或粘贴截图并框选视图 | 兼容 OpenAI Chat Completions 的服务。图片需视觉模型 |
| 矢量 PDF | 选择“图/PDF”，切到目标页，清空输入框后选原生导入 | 本机 Python 和 [PyMuPDF](requirements-pdf.txt)，无需模型 |
| 扫描件或 PDF 局部 | 选页或框选后，让模型重建轮廓。补充原图单位、比例和图例 | PDF 依赖和视觉模型 |
| 本地 JSON 计划 | 输入 `AIPLAN`，粘贴文件路径 | 无需模型或 Python |
| 渠道测点 CSV | 输入 `AICANALSECTION`，按米输入水位，直接回车可只画断面 | v1.6.12 起支持，使用本机 Python 3 标准库 |

处理 PDF 前执行 `python -m pip install -r requirements-pdf.txt`，也可单独安装 `PyMuPDF==1.27.2`。多个解释器并存时，用 `CADAI_PYTHON` 指定 `python.exe` 的完整路径。

**交给模型前**，请确认图纸允许发送给你配置的服务。密钥由当前 Windows 用户的 DPAPI 加密保存在本机。矢量 PDF 原生导入、本地计划和测点转换均可在本机完成。

## 常用命令

| 命令 | 用途 |
| --- | --- |
| `AI` | 打开助手，配置服务、模型和密钥，发送文字、图片或 PDF 任务 |
| `AIPLAN` | 执行保存的绘图计划，适合复用标准断面 |
| `AICANALSECTION` | [从测点绘制渠道横断面及分段水线](docs/canal-section-plan.md) |
| `AIPERF` / `AIPERFRESTORE` | 减少实时预览开销，或恢复原来的预览设置 |
| `AIUI` / `AIUIOFF` | 整理界面并启用启动整理，或关闭下次启动整理 |
| `AIUIRESTORE` | 恢复首次备份的六项启动偏好，并关闭自动整理 |

## 如何检查结果

- **比例和读数**　矢量 PDF 原生导入保留纸面布局。多比例图先核对各视图的已知尺寸。图片重建时，橙色“（估）”标注需要优先复查。
- **尺寸和填充**　当前源码会复核尺寸定义点、填充边界和内孔。自动避让保留手动指定的文字位置。[查看压线示例与实测](docs/precision-1.6.15.md)
- **执行回执**　到 `%LOCALAPPDATA%\AutoCAD.AI.Assistant\receipts` 查看计划执行记录。回执验证 CAD 图元是否符合计划。原图上的小字、折断段和跨视图关系仍要对图核读。

## 文档与开发

[安装与排错](docs/INSTALL.md) · [详细使用指南](docs/guide.md) · [绘图指令](docs/drawing-capabilities.md) · [构建与测试](CONTRIBUTING.md) · [开发路线](docs/ROADMAP.md) · [更新记录](CHANGELOG.md)

欢迎[报告问题或提出需求](https://github.com/sunzhejian/autocad-ai-assistant/issues/new/choose)。请附上插件版本、复现步骤和可公开的最小示例。请勿上传密钥、`models.json` 或未经授权的图纸。
