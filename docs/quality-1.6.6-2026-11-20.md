# v1.6.6：提交后读回比对式回执核验（借鉴 OpenCADStudio 思想）

借鉴来源：`https://github.com/HakanSeven12/OpenCADStudio`（GPL）。仅借鉴其"执行保存后读回实际对象与期望值比对核验"（save_verified）的思想，不复制任何第三方代码；全部实现按本项目执行器语义独立编写。本批为借鉴计划第一项，不扩及其他借鉴项。

## 实现范围

- 新增 `Services/CadReadbackCheck.cs`（不引用 AutoCAD 程序集的纯逻辑）：
  - `ExpectedGeometry` 按命令类型推导期望几何：line 逐段；polyline/rect/ngon/donut 的 vertices+closed+bulges+widths（donut 内径 0 退化为实心圆语义、内径≥外径返回 null）；circle/arc（角度归一化 [0,360)）；text/mtext（字高 clamp 0.1、`\n`/`\r\n`→`\P`）；point 含 z。数值/缺省语义与执行器 `ToNumber/Text/Boolean/ToPoint` 一致。
  - `Compare` 递归容差比对：普通数值 `max(1e-6, |期望|*1e-6)`；`_deg` 后缀键双方归一化后严格 1e-6，含 0/360 跨界回绕；布尔/字符串严格相等；数组长度一致。
- `CadExecutionReceipt.Readback(Transaction)`：提交后新读事务按 path 分组、Handle 排序；仅比对模型空间顶层非匿名实体；line 逐段对应，其余类型恰 1 实体；dim* 用原生 `Measurement`（角度弧度→度），容差 `max(.01, 期望*1e-5)`；hatch 比 `Area`（扣内孔）与环数；图层 OrdinalIgnoreCase。块定义/匿名块内图元与不支持类型按路径计入 skipped。每条记录注记 `readback=passed/mismatch/skipped`。
- `CadDrawingExecutor.ExecutePrepared`：Commit 后新文档锁+读事务执行读回；读回异常按失配处理。失配>0 时 `EraseCreated` 仅擦除本批模型空间顶层新增图元，恢复 Insunits 与绘图变量，保存失败回执并返回失败消息（前 3 项失配+总数，提示块定义/图层等设置残留可输入 U 继续撤销）。
- 回执 `Save` 增补 `readback_checks_passed`、`readback_scope="post_commit_entity_reread_vs_plan"`、`readback_compared`、`readback_skipped`、`readback_mismatches`。

## 边界

- 读回是"提交后实体重读 vs 计划"，与事务内原生尺寸/填充校核互补，不互相替代；`source_accuracy_verified=false` 语义不变，读回通过不代表源图准确。
- 块内几何不在读回范围（块内标注/填充已由原生校核覆盖）；insert/leader/solid/block/setvar/standard 等按 skipped 计。
- 补偿撤销只擦模型空间顶层新增实体；块定义、图层等设置残留如实提示，不宣称完全无残留。

## 验证结果

- 离线回归：364 → **385 项全部通过**（新增 21 项读回纯逻辑检查；`tools/Test.ps1 -BuildPlugin` Release 构建同步通过，MSB3644 为已知警告）。
- 原生 CAD：版本戳 1.6.6 重建后 `tools/Test-Cad.ps1` **72 项全部通过**（71→72，新增 cm 计划读回断言：standard skipped、rect+dimlinear compared=2、mismatches 空）。
- 本批未改 Python 评测器与 PDF worker，沿用上一批结果，未重复运行。

## 原生验证中发现并修复的三处真实语义差异

1. 测试断言把 `Deserialize<Dictionary<string,object>>` 的数组结果强转 `object[]` 抛异常（该 API 返回 ArrayList）；改按 `ICollection.Count` 断言。
2. 块内标注（嵌套块测试 path 1.1）被读回误报"缺少可核对的标注图元"；修正为路径记录图元全部位于块定义内时按 skipped 计，与文档化范围一致。
3. polyline 期望顶点含 z（3 元素），而执行器以 `Point2d` 建二维多段线、实际读回为 XY；期望统一为 XY，并在离线回归补顶点维度断言（不增项数）。

三处均为语义对齐，未放宽容差。

## 明确未完成

- 读回不覆盖块内几何与不支持类型；后续可按需扩展，但须保持 skipped 如实统计。
- 借鉴计划其余项未启动；五视图安全合并/布局、受限补丁接入面板、局部截图全页上下文、字号/tick/纹理视觉核对仍为候选。
- 本批未执行安装与安装包哈希验证；运行中的旧版插件需保存图纸并重启 CAD 后加载 1.6.6。