# v1.6.7：补丁 expected 旧值比对（借鉴 OpenCADStudio compare-and-set 思想）

日期：2026-11-20。借鉴计划第二项。来源：OpenCADStudio（GPL）自动化接口 `set_properties` 的 compare-and-set 语义——修改属性时声明期望旧值，不符即拒绝，防止基于过期状态盲改。仅借鉴思想，未复制任何代码。

## 实现

- `CadPlanPatch.Apply` 的 `updates` 每项新增可选 `expected` 对象（`Services/CadPlanPatch.cs`）：
  - `expected` 必须是非空对象，键必须是本项 `fields` 键的子集；
  - 值为 `null`：该字段当前必须缺省；值为数字：与当前值按 `Convert.ToDouble` 精确相等（int/double 表示形式不影响比较）；`position`：两个有限坐标逐一精确相等；
  - 任一项不符即抛错拒绝整批补丁，错误信息含 command 路径、字段、期望值与实际值；
  - 原有保护不变：`base_sha256` 仍绑定整份原计划，字段白名单、数值范围、几何/读数/正文禁改、多视图与块限制照旧。
- 价值定位：`base_sha256` 已保证计划整体未变，`expected` 进一步核验 AI 基于目标摘要（`CadPlanPatch.Context`）对"当前值"的假设，摘要误读或目标错位时在应用前被拦截。补丁仍只改计划 JSON，不直接改图。
- 本批限制：`setvars` 不支持 `expected`（全局样式变量按名定位，无旧值假设问题）；面板未接入；`expected` 为可选，旧补丁行为完全不变。

## 验证（先红后绿）

- 红：新增 16 项离线用例后先运行，旧实现报 `补丁包含未支持的字段：expected`，确认用例真实覆盖新行为。
- 绿：实现后 `tools/Test.ps1 -BuildPlugin` 离线回归 **385→401 项全部通过**，覆盖数值/位置匹配与失配、null 缺省语义、键子集约束、空对象/裸值/字符串/非法位置拒绝、多项批处理原子性、块内路径、错误信息内容。
- 原生 CAD：版本戳 1.6.7.0 重建后 `tools/Test-Cad.ps1` **72→74 项全部通过**（accoreconsole 临时图形）。新增两条反射断言：匹配旧值的 compare-and-set 补丁在原生宿主可应用；失配旧值整批拒绝且图元数不变。
- 构建仍含已知 MSB3644（.NET 4.8 Targeting Pack 缺失，GAC 引用）基线警告，未新增。

## OpenCADStudio 官方示例运行

- 已在 `E:\system_cache\OpenCADStudio` 克隆并以 `cargo build --release --example step_eval` 构建官方 STEP 评测示例（Rust 1.94 + VS BuildTools 2022）。截至本记录撰写时仍在编译全量依赖（日志 `E:\system_cache\ocs-build.log`），运行结果在会话中另行如实报告；该示例属于对方仓库验证，不构成本插件的验收项。

## 范围与后续

- 不改模型请求、协议或面板；未执行安装与安装包哈希验证；运行中的旧版插件需保存图纸并重启 CAD 后加载 1.6.7。
- 下一批候选：借鉴计划其余项评估、受限补丁接入面板、五视图安全合并/布局、局部截图保留全页单位/比例上下文。