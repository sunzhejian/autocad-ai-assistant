# AutoCAD AI 助手使用指南

[项目首页](../README.md) · [安装与排错](INSTALL.md) · [绘图指令](drawing-capabilities.md) · [构建与测试](../CONTRIBUTING.md)

本文按 `main` 分支说明。使用下载的安装包时，可以在助手面板标题查看实际加载的版本，并在[更新记录](../CHANGELOG.md)中核对功能。

## 从一张断面图开始

1. 新建空白毫米图。先用 `AIPLAN` 重放[双孔箱涵计划](../examples/twin-box-culvert.json)，熟悉模型单位和尺寸显示。保存文件后，在命令行粘贴完整路径。命令接受含空格的路径。
2. 需要从文字或图片起稿时，输入 `AI`。在面板中配置兼容 OpenAI Chat Completions 的服务地址、模型 ID 和密钥。处理图片时选择支持视觉输入的模型。
3. 点击“图/PDF”或用 `Ctrl+V` 粘贴附件。先框选一个视图，把整页的单位、比例、图例和相关说明写进要求。
4. 对照原图复查尺寸、净空、材料边界和分段位置。完成后可用 AutoCAD 命令继续编辑，用一次 `U` 可撤销本批绘制。

例如，可以在面板输入下面的要求，与本地计划的结果进行对照。

> 画双孔箱涵横断面。普通尺寸单位为厘米，外宽 600、高 300。顶板、底板、边墙和中墙均厚 40。两个孔并排且对称。标注外宽、外高、左孔净宽和右孔净高。剖面用 45° 斜线，两个孔留空。

模型每次生成的结果可能不同。上述尺寸给出每孔净宽 240 cm、净高 220 cm。对应的净填充面积为 600 × 300 − 2 × 240 × 220 = 74,400 cm²，回执中应为 7,440,000 mm²。

## 图片、缓存和请求

- 默认发送一张最长边 1,600 像素的增强图。“精细分块”同时发送整图和四张重叠细节图，适合难以辨认的局部，处理时间可能增加。
- “复用已执行计划”默认开启。相同图片、提示、模型配置、协议与分块模式可以复用七天内成功执行的计划。需要重新识别时取消勾选。
- 请求期间点击“取消”可停止任务。文本请求总预算为 120 秒，图片为 240 秒，包含重试和最多一次计划修正。预检仍失败时不会向 CAD 提交绘图。面板通过内部队列命令 `AIDRAW` 执行已准备的计划。
- 等待期间可以平移、缩放。切换或关闭图纸、修改图元和单位、切换模型空间与布局会阻止旧结果自动落图。需要时可复核后重放计划。
- 右键模型下拉框可以编辑当前配置，密钥框留空保留已有加密密钥。模型 ID 为 `auto` 时不发送 `temperature`。其他模型在服务明确拒绝该参数后才会移除它重试一次。路由服务实际使用的模型由服务方决定。

密钥在 Windows 当前用户下用 DPAPI 加密保存。配置文件、来源快照、聊天图片和执行回执可能包含项目内容，分享问题时请制作脱敏样例。发送前确认有权将文字、图像和提取的 PDF 内容提交给所选服务。

## PDF 页和局部截图

在仓库根目录运行 `python -m pip install -r requirements-pdf.txt`。仅下载了安装包时可运行 `python -m pip install PyMuPDF==1.27.2`。多套 Python 并存时，用 `CADAI_PYTHON` 指向目标 `python.exe`。插件以本地独立进程逐页处理，文件上限为 128 MB，单次处理超时为 45 秒。切换或移除附件会取消处理。第三方依赖单独安装，参阅 [PyMuPDF 说明](https://pymupdf.readthedocs.io/en/latest/about.html)。

| 页面 | 建议操作 | 核对重点 |
| --- | --- | --- |
| 矢量整页 | 输入页码，点击“切换页”。清空文字要求，选择原生导入 | 保留纸面布局。标注通常仍是线和文字，字体替换可能影响位置 |
| 扫描或混合页 | 默认按图重建。单独检查字小、线密的区域 | 核对视觉读数和提取文字。混合页原生导入中的位图是外部参照，分享时要带上依赖 |
| 框选局部 | 按图片提交给模型，并补充比例和单位 | 仅重建选择范围。整页原生导入需要保留完整页面 |
| 空白页 | 换页 | 插件阻止提交空白页 |

原生导入默认放大倍数为 1。在纸面与模型均以毫米计、整页只有一种 1∶100 比例时，可放大 100 倍，随后量取一个已知长度。多比例页面要分别核对各视图。

## 读数和几何校核

图片计划应声明 `sourceUnit`（mm、cm 或 m）、`coordinateUnit` 和可见 `views`。设为 `coordinateUnit: source` 时，几何按源单位输入，在本地换算为毫米。未声明时沿用毫米坐标。高程与普通尺寸单位不同时，高程可作为文字保留。

尺寸中的 `value` 保存原图读数，`confidence` 使用 `read`、`inferred` 或 `unknown`。标注必须保留实际测量值。推断或不确定的尺寸用橙色和“（估）”提示。用 `reference` 指向轮廓 `id`，可以核对端点是否落在真实几何上。该校核在本批执行时进行，不创建后续编辑的持久关联。

填充支持块石、碎石、砂、土、黏土、混凝土预设，对应 `riprap`、`gravel`、`sand`、`earth`、`clay`、`concrete`。用 `spacing` 控制纹理特征尺寸，纯点图案可用 `pointSpacing` 控制面积等效点距。敞口并入外轮廓，完全封闭的孔写入 `holes`。复杂纹理请对照原生 PDF，通用 DXF 查看器可能漏绘线条。

本机回执保存在 `%LOCALAPPDATA%\AutoCAD.AI.Assistant\receipts`。可按指令号和对象句柄追踪图元、测量值、填充、内孔、未消费字段及读回状态。执行期间发生错误时事务回滚。提交后读回失配会尝试擦除本批新增图元，部分图层或块定义可能保留。此时请查看命令行提示和失败回执。即使检查通过，`source_accuracy_verified` 仍为 `false`。

## 启动界面和性能

启动整理会显示完整功能区、菜单栏、命令行、文件选项卡、状态栏和文件对话框，并添加“AI 制图”选项卡。没有打开图形时会尝试用 `acadiso.dwt` 新建毫米图。首次修改前，六项原始应用设置保存在本机的 `startup-ui-original.json`。

- 功能区意外收起时双击当前选项卡，命令行用 `Ctrl+9` 切换。切换工作空间后可用 `AIUI` 恢复。也可在 `APPLOAD` 中加载 [Restore-Cad-UI.lsp](../tools/Restore-Cad-UI.lsp)，运行 `CADAIUI`。
- `AIUIOFF` 关闭下次启动整理，保留当前偏好。`AIUIRESTORE` 恢复首次备份的六项偏好并关闭自动整理。它会保留当前图纸和功能区。
- 鼠标移动或选择时卡顿，可输入 `AIPERF` 减少悬停、命令、填充预览及提示，用 `AIPERFRESTORE` 恢复。首次备份存入 `preview-settings.json`，重复启用不会覆盖它。
- 命令使用次数统计默认关闭，可在“指令集”中开启。统计只在助手面板可见时运行。文字请求对图纸上下文进行有限抽样，图片复刻跳过旧图上下文。首张小图会自动调整视图，透视视图和布局不自动定位模型范围。

## 技术记录与复现

| 主题 | 资料 |
| --- | --- |
| 计划、模型与修正 | [早期实测](verification-2026-11-05.md) · [运行时](runtime-1.4.1-2026-11-09.md) · [推理预算](reasoning-1.5.2-2026-11-11.md) · [多错误反馈](quality-1.6.10-2026-11-28.md) |
| 几何与标注 | [原生单位与回滚](upgrade-1.2.0-2026-11-05.md) · [尺寸引用](dimension-references-design.md) · [矩形端点](accuracy-1.6.2-2026-11-11.md) · [线型比例](quality-1.6.3-2026-11-12.md) |
| 材料与填充 | [混凝土及引线](concrete-1.4.2-2026-11-09.md) · [颗粒点距](point-spacing-1.6.4-2026-11-12.md) · [圆环与内孔](contest-reproduction-2026-12-02.md) |
| 速度与工作量 | [基础性能](performance-1.2.1-2026-11-05.md) · [大图性能](performance-1.2.2-2026-11-06.md) · [执行预算](performance-1.6.1-2026-11-11.md) · [并行方案](swarm-research-2026-11-11.md) |
| 模型评测 | [auto 实测](auto-1.3.3-2026-11-09.md) · [十组绘图测试](drawing-tests-1.4.0-2026-11-09.md) · [Qwen4 与 auto 对照](qwen4-evaluation-2026-11-12.md) · [题库评测](corpus-benchmark.md) |
| 工程样例 | [土坝](hebei-earth-dam-2026-11-05.md) · [赛题拆分](large-drawing-preparation.md) · [进水口五视图](intake-1.6.13.md) · [文字避让](precision-1.6.14.md) · [压线与边界](precision-1.6.15.md) |

构建 Release 后，在仓库根目录执行以下命令，使用临时配置重放本地样例。原生测试需要 AutoCAD 2024。

```powershell
powershell -File tools\Reproduce-Cad.ps1 -Plan examples\twin-box-culvert.json -Name twin-box
powershell -File tools\Reproduce-Cad.ps1 -Plan tests\fixtures\sixth-section33.json -Name sixth-section33
powershell -File tools\Reproduce-Cad.ps1 -Plan tests\fixtures\hebei-earth-dam-reviewed.json -Name hebei-earth-dam -PlotPdf
python tools\render_reproductions.py
```

预览工具需要 `ezdxf` 与 `matplotlib`。使用自己的题库时，可用 `python tools\prepare_corpus.py '题库根目录'` 索引。原生导出脚本 `tools/Export-Drawing.ps1` 打开 DWG 副本并导出 PDF 和 DXF。模型评测工具会向已配置服务发送实际请求并消耗额度，请先查看[评测说明](corpus-benchmark.md)。
