# v1.6.9：结构化错误码、指令路径与可重试分类（借鉴 OpenCADStudio 结构化错误思想）

日期：2026-11-20。借鉴计划第四项。来源：OpenCADStudio（GPL）自动化接口的结构化错误语义——失败不只给一段人读文案，还携带机器可消费的符号错误码、指令定位与是否可重试的分类，并如实声明预检的能力边界。仅借鉴思想，未复制任何代码。

## 实现

- 新增纯逻辑 `Services/CadPlanError.cs`（不依赖 CAD，可离线测试）：把既有失败文案**逐字保留**为 `Message`，仅附加结构化字段 `Code`/`Path`/`Field`/`Stage`/`ExecutionState`/`Retryable`。
  - `FromPrecheckMessage`：解析"第 N(.M)* 条（type）："前缀提取指令路径，按文案分类约 20 个符号码（invalid_json、missing_commands、budget_exceeded、unknown_type、missing_field、invalid_points、invalid_number、out_of_range、unknown_material、unknown_variable、conflicting_fields、unsupported_value、degenerate_geometry、unknown_block、duplicate_block、invalid_type、invalid_geometry 等），无法识别的明细回落 `plan_invalid`，不臆造分类。
  - `FromPatchMessage`：补丁拒绝分类为 patch_base_mismatch、patch_expected_mismatch、patch_field_not_allowed、patch_path_not_found、patch_unsupported_field，回落 `patch_invalid`；路径/字段取自补丁"N.field"前缀。
  - `FromExecutionMessage`：以"原生"开头的校核失败记 `native_check_failed`，其余执行失败记 `execution_error`；`ExtractPath` 从"第 N 条"或"N.field"提取路径，提不到返回空串。
  - 可重试分类：只有 `committed`（已提交且校核通过）不可重试；`not_executed`/`rolled_back` 均允许修正后重试。
  - `PrecheckGuarantees()`/`PrecheckRuntimeOnly()`：如实声明本地预检能保证的结构/静态范围（JSON 结构、必填字段、数值有限、预算、引用可解析、填充边界、单位换算），与只能由原生执行和提交后读回核验的范围（原生测量值、填充面积/内孔、线型实际效果、读回比对、资源可用性、源图准确性需人工复核）。
- 结构化出口，旧接口不变：`CadPlanValidator.ValidateDetailed` 逐条投影 `ValidateAll`（文案一字不改）；`CadPlanPatch.TryApply(original, patchJson, out result, out error)` 成功结果与 `Apply` 完全一致，失败额外给出结构化错误。
- 回执接入：`CadExecutionReceipt` 新增 `MarkFailure(stage, code, path, state)`，`Save` 输出 `execution_state`/`error_stage`/`error_code`/`error_path`/`retryable` 与 `precheck_scope`（guarantees/runtime_only）。执行中止记 `not_executed`（native_checks_passed=false）；读回失配记 `rolled_back` 且 `native_checks_passed` 保持 true——原生校核本身已通过，失败的是提交后读回，两者不混淆。
- 执行器接入：`CadDrawingExecutor` 中止分支经 `FromExecutionMessage` 投影后 `MarkFailure("execution", …, "not_executed")`；读回失配分支 `MarkFailure("readback", "readback_mismatch", 首条失配路径, "rolled_back")`。既有用户可见文案（"整批绘图已回滚：…"/"读回比对不一致，已撤销本批新增图元…"）逐字未动。
- 价值定位：此前失败回执只有布尔标志与人读文案，面板/AI 修正循环无法机器区分"预检拒绝/执行中止/读回回滚"、定位出错指令或判断能否重试；现在回执携带完整结构化字段，为下一批接入面板与修正循环做好准备。

## 验证（先红后绿）

- 红：新增 32 项离线用例（`TestPlanErrors`）先行，在旧代码上因 `CadPlanError` 不存在编译失败，确认用例真实覆盖新行为。
- 绿：实现后 `tools/Test.ps1 -BuildPlugin` 离线回归 **421→453 项全部通过**。新增覆盖：预检文案逐字保留与码/路径/字段、根级错误空路径、各分类（含回落 plan_invalid/patch_invalid）、ValidateDetailed 与 ValidateAll 逐字一致、补丁 expected/base/禁改字段/路径/未支持字段分类、原生校核失败带路径与其他执行失败不带路径、两种路径格式提取、仅 committed 不可重试、预检边界声明非空且结构/原生范围分离、TryApply 成功与 Apply 完全一致/失败结构化且文案逐字。
- 原生 CAD：版本戳 1.6.9.0 重建后 `tools/Test-Cad.ps1` **76→79 项全部通过**（accoreconsole 临时图形）。新增三条断言：干净计划回执 execution_state=committed、retryable=false、错误字段为空、precheck_scope 两数组非空；默认 Continuous 层带 dashLength 的 line 在创建期被拒绝，回执 execution_state=not_executed、error_stage=execution、error_code=execution_error、error_path=1、retryable=true、native_checks_passed=false 且图元数不变；反射构造回执模拟读回失配，execution_state=rolled_back、error_stage=readback、error_code=readback_mismatch、error_path=1、retryable=true、native_checks_passed=true、readback_checks_passed=false。
- 首跑原生暴露一处测试断言问题：执行器创建期异常会包装"第 N 条（type）："前缀，`ExtractPath` 正确提取路径，error_path 应为 "1" 而非空串；修正断言后通过。执行器行为首跑即正确，未放宽任何判定。
- 构建仍含已知 MSB3644（.NET 4.8 Targeting Pack 缺失，GAC 引用）基线警告，未新增。

## 范围与后续

- 不改模型请求、协议或面板；**面板与 AI 修正循环本批尚未消费结构化错误**，如实声明留下一批（仿 1.6.7 补丁未接入面板的先例）。未执行安装与安装包哈希验证；运行中的旧版插件需保存图纸并重启 CAD 后加载 1.6.9。
- 下一批候选：结构化错误接入面板/AI 修正循环、借鉴计划其余项评估、五视图安全合并/布局、局部截图保留全页单位/比例上下文。