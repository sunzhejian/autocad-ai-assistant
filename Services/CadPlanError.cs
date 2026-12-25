using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>
    /// 借鉴 OpenCADStudio（仅思想，不抄代码）：符号错误码 + 指令路径 + 可重试分类。
    /// Message 保留既有文案，结构化字段用于回执与模型修正。
    /// </summary>
    internal sealed class CadPlanError
    {
        private static readonly Regex PrecheckPrefix = new Regex(@"^第 ([0-9]+(?:\.[0-9]+)*) 条(?:（[^）]*）)?：([\s\S]*)$");
        private static readonly Regex PatchPrefix = new Regex(@"^([0-9]+(?:\.[0-9]+)*)\.([A-Za-z][A-Za-z0-9_]*)");
        private static readonly Regex PathInMessage = new Regex(@"第 ([0-9]+(?:\.[0-9]+)*) 条");
        private static readonly Regex PathAtStart = new Regex(@"^([0-9]+(?:\.[0-9]+)*)\.[A-Za-z]");
        private static readonly Regex LeadingFieldRegex = new Regex(@"^([A-Za-z][A-Za-z0-9_]*)");
        private static readonly Regex ForbiddenStyleField = new Regex(@"修改 [A-Za-z]+\.([A-Za-z][A-Za-z0-9_]*)");

        public string Code { get; private set; }
        public string Path { get; private set; }
        public string Field { get; private set; }
        public string Message { get; private set; }
        public string Stage { get; private set; }
        public string ExecutionState { get; private set; }
        /// <summary>只有 committed（已提交且校核通过）不可重试；未执行/已回滚/未知状态均允许修正后重试。</summary>
        public bool Retryable { get { return ExecutionState != "committed"; } }

        internal CadPlanError(string code, string path, string field, string message, string stage, string executionState)
        {
            Code = code; Path = path; Field = field; Message = message; Stage = stage; ExecutionState = executionState;
        }

        internal static CadPlanError Image(string code, string path, string field, string message)
        {
            return new CadPlanError(code, path, field, message, "precheck", "not_executed");
        }

        internal static string JoinMessages(List<CadPlanError> errors)
        {
            return errors.Count == 0 ? null : string.Join("\n", errors.ConvertAll(error => error.Message).ToArray());
        }

        internal string RepairLine()
        {
            return "[code=" + Code + " path=" + (Path.Length == 0 ? "root" : Path)
                + (Field.Length == 0 ? "" : " field=" + Field) + "] " + Message;
        }

        /// <summary>把预检错误文案投影为结构化错误；文案不改一字，仅提取路径并分类。</summary>
        public static CadPlanError FromPrecheckMessage(string message)
        {
            var detail = message ?? "";
            var path = "";
            var match = PrecheckPrefix.Match(detail);
            if (match.Success) { path = match.Groups[1].Value; detail = match.Groups[2].Value; }
            string code, field;
            ClassifyPrecheck(detail, out code, out field);
            return new CadPlanError(code, path, field, message, "precheck", "not_executed");
        }

        private static void ClassifyPrecheck(string detail, out string code, out string field)
        {
            var leading = LeadingFieldRegex.Match(detail);
            var head = leading.Success ? leading.Groups[1].Value : "";
            if (detail.StartsWith("绘图指令不是合法 JSON", StringComparison.Ordinal) || detail == "绘图指令必须是 JSON 对象。")
            { code = "invalid_json"; field = ""; }
            else if (detail == "缺少 commands 数组。" || detail == "commands 为空。")
            { code = "missing_commands"; field = "commands"; }
            else if (detail.Contains("超过"))
            { code = "budget_exceeded"; field = head; }
            else if (detail == "指令必须是 JSON 对象。")
            { code = "invalid_command"; field = ""; }
            else if (detail.StartsWith("缺少或未知 type", StringComparison.Ordinal))
            { code = "unknown_type"; field = "type"; }
            else if (detail.StartsWith("缺少 ", StringComparison.Ordinal))
            { code = "missing_field"; field = MissingFieldToken(detail); }
            else if (detail == "缺少文字样式名。")
            { code = "missing_field"; field = "name"; }
            else if (detail.Contains("必须指定 targetLayer"))
            { code = "missing_field"; field = "targetLayer"; }
            else if (detail == "源单位坐标需声明 sourceUnit。")
            { code = "missing_field"; field = "sourceUnit"; }
            else if (detail.StartsWith("value=", StringComparison.Ordinal) && detail.Contains("实际测得"))
            { code = "dimension_mismatch"; field = "value"; }
            else if (detail.StartsWith("半径或直径的圆心", StringComparison.Ordinal)
                || detail.StartsWith("直径 reference", StringComparison.Ordinal))
            { code = "invalid_geometry"; field = "reference"; }
            else if (head == "autoDimensionText")
            { code = "invalid_type"; field = head; }
            else if ((head == "p1" || head == "p2") && (detail.Contains("不在 reference") || detail.Contains("不是XY平面点")))
            { code = "invalid_geometry"; field = head; }
            else if (detail.Contains("引线缺少 content"))
            { code = "missing_field"; field = "content"; }
            else if (detail.Contains("坐标格式应为") || detail.Contains("个点格式错误"))
            { code = "invalid_points"; field = head; }
            else if (detail.Contains("须与 points 等长"))
            { code = "invalid_points"; field = "bulges"; }
            else if (detail.Contains("至少需要") || detail.Contains("实心区域需要"))
            { code = "invalid_points"; field = "points"; }
            else if (detail.Contains("必须是正数") || detail.Contains("必须是数字") || detail.Contains("必须是有限数字"))
            { code = "invalid_number"; field = head; }
            else if (detail.Contains("必须大于 0") || detail.Contains("不得小于 0") || detail.Contains("不得大于 1") || detail.Contains("超出")
                || detail.Contains("应为 3–128") || detail.Contains("需为 0–8") || detail.Contains("仅支持 0/1") || detail.Contains("须为 -10 到 10"))
            { code = "out_of_range"; field = head; }
            else if (detail.StartsWith("未知填充材料", StringComparison.Ordinal) || detail.Contains("material 未知"))
            { code = "unknown_material"; field = "material"; }
            else if (detail.StartsWith("不支持的绘图变量", StringComparison.Ordinal))
            { code = "unknown_variable"; field = "name"; }
            else if (detail.Contains("材料与 pattern 不一致") || detail.Contains("不能与spacing或scale混用")
                || detail.StartsWith("point 与 radius/angle", StringComparison.Ordinal)
                || detail.StartsWith("borderOnly 自绘", StringComparison.Ordinal))
            { code = "conflicting_fields"; field = head; }
            else if (head == "pairs" || head == "bulges" || head == "startParam" || head == "endParam"
                || head == "angle" || head == "radius" || head == "borderOnly")
            { code = "unsupported_value"; field = head; }
            else if (detail.Contains("仅用于") || detail.Contains("仅支持") || detail.Contains("目前只支持")
                || detail.Contains("最多支持") || detail.Contains("必须为最多") || detail.Contains("仅核对"))
            { code = "unsupported_value"; field = head; }
            else if (detail.Contains("不能重合") || detail.Contains("不得退化") || detail.Contains("非零、不共线") || detail.Contains("圆环要求")
                || detail.Contains("重复顶点") || detail.Contains("零长度边") || detail.Contains("长度为零"))
            { code = "degenerate_geometry"; field = head; }
            else if (detail.Contains("尚未定义"))
            { code = "unknown_block"; field = "name"; }
            else if (detail.StartsWith("重复定义块", StringComparison.Ordinal))
            { code = "duplicate_block"; field = "name"; }
            else if (detail == "closed 必须为布尔值。")
            { code = "invalid_type"; field = "closed"; }
            else if (detail.Contains("position 必须位于"))
            { code = "invalid_geometry"; field = "position"; }
            else if (detail.Contains("最后一个 bulge 必须为 0"))
            { code = "invalid_geometry"; field = "bulges"; }
            else if (detail.Contains("箭头未落在"))
            { code = "invalid_geometry"; field = "points[0]"; }
            else
            { code = "plan_invalid"; field = ""; }
        }

        private static string MissingFieldToken(string detail)
        {
            var rest = detail.Substring(3); // 跳过“缺少 ”
            var end = rest.Length;
            foreach (var stop in new[] { ' ', '（', '。', '：' })
            {
                var index = rest.IndexOf(stop);
                if (index >= 0 && index < end) end = index;
            }
            return rest.Substring(0, end);
        }

        /// <summary>把补丁拒绝文案投影为结构化错误；文案不改一字。</summary>
        public static CadPlanError FromPatchMessage(string message)
        {
            var text = message ?? "";
            var path = ""; var field = "";
            var match = PatchPrefix.Match(text);
            if (match.Success) { path = match.Groups[1].Value; field = match.Groups[2].Value; }
            string code;
            if (text.Contains("原计划哈希已改变")) code = "patch_base_mismatch";
            else if (text.Contains("期望") && text.Contains("拒绝应用过期补丁")) code = "patch_expected_mismatch";
            else if (text.Contains("样式补丁不允许修改"))
            {
                code = "patch_field_not_allowed";
                var forbidden = ForbiddenStyleField.Match(text);
                if (forbidden.Success) field = forbidden.Groups[1].Value;
            }
            else if (text.Contains("command路径")) code = "patch_path_not_found";
            else if (text.StartsWith("补丁包含未支持的字段：", StringComparison.Ordinal))
            { code = "patch_unsupported_field"; field = AfterColon(text); }
            else if (text.Contains("expected只能核验"))
            { code = "patch_expected_mismatch"; field = AfterColon(text); }
            else if (text.Contains("不允许的样式变量"))
            { code = "patch_unsupported_field"; field = AfterColon(text); }
            else code = "patch_invalid";
            return new CadPlanError(code, path, field, message, "patch", "not_executed");
        }

        private static string AfterColon(string text)
        {
            var index = text.IndexOf('：');
            return index >= 0 && index + 1 < text.Length ? text.Substring(index + 1) : "";
        }

        /// <summary>把执行期异常文案投影为结构化错误；原生校核失败与一般执行失败分开。</summary>
        public static CadPlanError FromExecutionMessage(string message)
        {
            var text = message ?? "";
            var code = text.StartsWith("原生", StringComparison.Ordinal) ? "native_check_failed" : "execution_error";
            return new CadPlanError(code, ExtractPath(text), "", message, "execution", "not_executed");
        }

        /// <summary>从“第 N(.M)* 条”或补丁“N.field”开头提取指令路径；提不到返回空串。</summary>
        internal static string ExtractPath(string message)
        {
            if (message == null) return "";
            var match = PathInMessage.Match(message);
            if (match.Success) return match.Groups[1].Value;
            match = PathAtStart.Match(message);
            return match.Success ? match.Groups[1].Value : "";
        }

        /// <summary>本地预检能够保证的范围（结构/静态层），写入回执 precheck_scope.guarantees。</summary>
        public static string[] PrecheckGuarantees()
        {
            return new[] {
                "JSON 结构合法、type 已知且必填字段齐全",
                "坐标与数值有限、点数与点格式合法",
                "指令数、块嵌套深度、图元顶点与文字预算不超限",
                "几何引用与标注锚点在同作用域可解析，读数与单位一致",
                "填充边界合法、材料预设一致、材料引线落位有效",
                "计划规范化与毫米换算完成"
            };
        }

        /// <summary>只能由原生执行与提交后读回核验的范围，预检不作承诺。</summary>
        public static string[] PrecheckRuntimeOnly()
        {
            return new[] {
                "原生标注测量值与格式长度",
                "原生填充面积、内孔数量与点填充面积等效点距",
                "线型最长实段与线型比例的实际效果",
                "提交后读回比对图元几何与图层",
                "图层/线型/文字样式等资源在目标图纸的实际可用性",
                "源图尺寸准确性需人工复核（source_accuracy_verified=false）"
            };
        }
    }

    /// <summary>Local validation rejected the plan before it ever reached AutoCAD.</summary>
    internal sealed class CadPlanRejectedException : InvalidOperationException
    {
        internal CadPlanRejectedException(string message) : base(message) { }
    }
}
