# v1.6.8：未消费字段报告（借鉴 OpenCADStudio run 回执 unconsumed 思想）

日期：2026-11-20。借鉴计划第三项。来源：OpenCADStudio（GPL）自动化接口 run 回执的 `unconsumed` 语义（`docs/automation/README.md` L266-269）——命令行多输入的 token 按序报告而不是静默丢弃（"Over-typed input is reported instead of being dropped on the floor"）。仅借鉴思想，未复制任何代码。

## 实现

- 新增纯逻辑 `Services/CadPlanUnconsumed.cs`（不依赖 CAD，可离线测试）：`Collect(root)` 按类型白名单收集绘图计划中未被消费的字段，返回中文警告列表，不修改计划、不阻断执行。
  - 根级白名单：`commands`、`sourceUnit`、`coordinateUnit`、`views`；其余根级键（如人工复核溯源元数据 `review_status`/`source_reference`）报告"根级：未消费字段 X"。
  - 各类型专属字段与执行器/预检/回执的实际读取一一对应（如 circle 仅 center/radius，ellipse 无 minor，leader 含材料标注校验消费的 material/targetLayer，dimlinear/dim/dimaligned 含 reference/side/value/confidence）。
  - 图元公共字段 type/layer/color/lineweight/id（id 由回执 geometry_id 消费）；设置类指令（layer/textstyle/setvar/standard/frame/block）不走图元公共属性。
  - 下划线前缀键（`_dimensionFactor`、`_linetypeFactor`、`_modelDimensionSizes`、根级 `_dimensionLengthsInModelUnits` 等本地注入）一律跳过，不误报。
  - 块内递归使用与执行器一致的 `prefix.N` 路径；字段名大小写敏感（与执行器 ContainsKey 一致，`Radius` 会被报告）；未知 type 由预检拒绝，不重复报告。
- 回执接入：`CadExecutionReceipt` 新增 `UnconsumedFields`，`Save` 输出 `unconsumed_fields` 数组（干净计划为 `[]`，失败回执同样携带）。
- 执行摘要：存在未消费字段时追加"未消费字段 N 个（不影响执行，详见回执 unconsumed_fields）：前两条"，与既有"跳过 N 条"提示并列。
- 价值定位：拼错字段（raduis）、跨类型字段（line 带 radius）此前被静默忽略，用户无从察觉 AI 多写/写错了什么；现在照常执行但如实报告，便于核对与修正提示词。预检规则不变——未知字段仍通过预检，只警告不拒绝。

## 验证（先红后绿）

- 红：新增 20 项离线用例后先运行，旧代码因 `CadPlanUnconsumed` 不存在编译失败（CS0103），确认用例真实覆盖新行为。
- 绿：实现后 `tools/Test.ps1 -BuildPlugin` 离线回归 **401→421 项全部通过**。新增覆盖：干净计划为空、拼错/跨类型字段带路径报告、块内 1.2 路径、注入下划线键跳过、图元公共字段、设置类指令不接受图元 layer 字段、frame/textstyle/setvar/standard、尺寸锚点字段、根级元数据报告、合法根级键、大小写敏感、多条警告顺序、警告不阻断预检；5 个旧计划夹具逐一核对——河北人工复核夹具恰好携带 review_status/source_reference 两个根级元数据（报告 2 条），其余 4 个夹具 0 条。
- 原生 CAD：版本戳 1.6.8.0 重建后 `tools/Test-Cad.ps1` **74→76 项全部通过**（accoreconsole 临时图形）。新增两条断言：多余字段（根级 review_status + circle raduis）照常执行且回执 unconsumed_fields 恰含两条、摘要含提示；干净计划回执 unconsumed_fields 为空。
- 首跑原生暴露一处测试断言问题：`JavaScriptSerializer.Deserialize<Dictionary<string, object>>` 的嵌套数组是 `ArrayList` 而非 `object[]`（与 1.6.6 读回断言同类），修正断言转换后通过；执行器行为首跑即正确（摘要已含两条未消费警告），未放宽任何判定。
- 构建仍含已知 MSB3644（.NET 4.8 Targeting Pack 缺失，GAC 引用）基线警告，未新增。

## OpenCADStudio 官方示例运行

- `cargo build --release --example step_eval` 已完成（日志 `E:\system_cache\ocs-build.log`）。四个官方 STEP 夹具评测全部符合预期：
  - `box.step`：1 个闭合实体，体积 6000 mm³，6 面；
  - `inch_box.step`：闭合，98322.384 mm³（英寸换算），6 面；
  - `assembly.step`：2 个闭合实体，400 + 60 mm³，各 6 面；
  - `open_box.step`：开放壳，5 面，closed=false，体积 0。
- 该示例属于对方仓库验证，不构成本插件的验收项。

## 范围与后续

- 不改模型请求、协议或面板；未执行安装与安装包哈希验证；运行中的旧版插件需保存图纸并重启 CAD 后加载 1.6.8。
- 下一批候选：借鉴计划其余项评估、受限补丁接入面板、五视图安全合并/布局、局部截图保留全页单位/比例上下文。