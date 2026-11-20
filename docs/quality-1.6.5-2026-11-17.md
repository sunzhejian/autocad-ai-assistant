# v1.6.5：块内线型因子修复与执行前纯逻辑离线覆盖

本批针对项目分析中的测试缺口项。先核对事实：`tools/Test.ps1` 早已是不依赖 CAD 的控制台断言运行器（csc 链接纯逻辑源文件编译 `artifacts\RegressionTests.exe`），基线 342 项通过；“无离线单测”的分析表述不准确。真实缺口是 `CadDrawingExecutor` 内的执行前纯逻辑未纳入离线回归。

## 抽离范围

新增 `Services/CadExecutionPrep.cs`（不引用 AutoCAD 程序集），原样迁移：

- `FrameScale`/`ClampScale`：出图比例字符串解析（1:100、1∶100、纯倍数），钳制 0.2–2000，非法回退 1.0。
- `PrepareDimensionUnits`：尺寸指令 `_dimensionFactor` 标记，角度恒 1，块内递归。
- `PrepareLinetypes`：几何指令 `_linetypeFactor` 标记。

执行器仅替换三处调用点，行为不变。`ExtractPlan`/`RemovePlan` 经核对只是 `CadPlanText` 的包装，后者已有离线覆盖，不重复建设。

## 真实缺陷：线型因子不进块

旧 `PrepareLinetypes` 不递归 block，而 `PrepareDimensionUnits` 递归；块内几何在 `ApplyProperties` 中读不到 `_linetypeFactor`，启用自动线型比例时块内中心线保持默认比例 1，与顶层同类实体不一致。

按先红后绿验证：新增 22 项检查后，旧逻辑在 `block-local geometry receives the linetype factor` 处失败（其余 360 项通过，含 18 项新检查）；为 `PrepareLinetypes` 增加与尺寸侧一致的块内递归后全部通过。修复只影响启用自动线型比例且含块几何的计划；不改变模型请求、协议或面板。

## 验证结果

- 离线回归：342 → **364 项全部通过**（`tools/Test.ps1`，Release 构建同步通过；MSB3644 为已知 Targeting Pack 缺失警告，沿用 GAC 引用）。
- 原生 CAD：版本戳更新为 1.6.5 后重建，`tools/Test-Cad.ps1` **71 项全部通过**（accoreconsole 临时图形，不触碰用户图纸）。
- 本批未改 Python 评测器与 PDF worker，29+2 项沿用 v1.6.4 结果，未重复运行。

## 明确未完成

- 块内线型因子的原生端到端专项检查未新增（71 项计数未变）；其消费路径 `ApplyProperties` 与顶层实体一致且已有原生覆盖，残余风险低，后续可补一项块内实段量测。
- 五视图全图安全合并/布局、受限补丁接入面板、局部截图全页上下文、字号/tick/纹理视觉核对仍未交付，列为下一轮候选。
- 运行中的旧版插件需保存图纸并重启 CAD 后加载 1.6.5；本批未执行安装与安装包哈希验证。
