using System;
using System.Collections.Generic;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>
    /// 借鉴 OpenCADStudio run 回执“多输入的字段要报告而不是静默丢弃”的思想：
    /// 按类型白名单收集绘图计划中未被消费的字段，仅警告、不阻断执行。
    /// 纯数据逻辑，不依赖 CAD，可离线测试。
    /// </summary>
    internal static class CadPlanUnconsumed
    {
        private static readonly HashSet<string> RootFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "commands", "sourceUnit", "coordinateUnit", "views", "autoDimensionText"
        };

        // 设置类指令不走图元公共属性，图层/颜色等由各自专属字段表达。
        private static readonly HashSet<string> SettingTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "layer", "textstyle", "setvar", "standard", "frame", "block"
        };

        // 各类型专属消费字段，与执行器/预检/回执的实际读取一一对应；
        // 图元另加公共 type/layer/color/lineweight/id（回执 geometry_id）。
        private static readonly Dictionary<string, string[]> TypeFields = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "layer", new[] { "name", "color", "linetype", "lineweight" } },
            { "textstyle", new[] { "name", "font", "bigfont" } },
            { "setvar", new[] { "name", "value" } },
            { "standard", new string[0] },
            { "frame", new[] { "size", "origin", "title", "company", "date", "scale", "number", "borderOnly" } },
            { "block", new[] { "name", "commands" } },
            { "insert", new[] { "name", "position", "rotation", "scale" } },
            { "line", new[] { "points", "dashLength", "pairs" } },
            { "polyline", new[] { "points", "width", "bulges", "closed", "dashLength" } },
            { "rect", new[] { "p1", "p2", "points", "rotation" } },
            { "rectangle", new[] { "p1", "p2", "points", "rotation" } },
            { "ngon", new[] { "center", "sides", "radius", "rotation" } },
            { "polygon", new[] { "center", "sides", "radius", "rotation" } },
            { "circle", new[] { "center", "radius" } },
            { "arc", new[] { "center", "radius", "start", "end" } },
            { "ellipse", new[] { "center", "major", "ratio", "rotation", "startParam", "endParam" } },
            { "spline", new[] { "points" } },
            { "point", new[] { "position" } },
            { "text", new[] { "content", "position", "height", "rotation", "style" } },
            { "mtext", new[] { "content", "position", "height", "width", "rotation", "style" } },
            { "hatch", new[] { "points", "bulges", "pattern", "material", "scale", "pointSpacing", "spacing", "holes", "angle", "center", "radius", "innerRadius" } },
            { "donut", new[] { "center", "innerDiameter", "outerDiameter" } },
            { "solid", new[] { "points" } },
            { "leader", new[] { "height", "points", "arrowSize", "content", "position", "material", "targetLayer" } },
            { "dimlinear", new[] { "p1", "p2", "position", "rotation", "text", "value", "confidence", "reference", "side", "textPosition" } },
            { "dim", new[] { "p1", "p2", "position", "rotation", "text", "value", "confidence", "reference", "side", "textPosition" } },
            { "dimaligned", new[] { "p1", "p2", "position", "text", "value", "confidence", "reference", "side", "textPosition" } },
            { "dimradius", new[] { "center", "point", "radius", "angle", "textPosition", "leader", "text", "value", "confidence", "reference" } },
            { "dimdiameter", new[] { "center", "point", "radius", "angle", "textPosition", "leader", "text", "value", "confidence", "reference" } },
            { "dimangular", new[] { "center", "p1", "p2", "position", "text", "value", "confidence" } }
        };

        /// <summary>收集未消费字段警告；空列表表示计划字段全部被消费。不修改计划。</summary>
        public static List<string> Collect(Dictionary<string, object> root)
        {
            var warnings = new List<string>();
            if (root == null) return warnings;
            foreach (var pair in root)
            {
                // 下划线前缀是本地注入键（单位/线型/标注尺寸），不是模型输入。
                if (pair.Key.StartsWith("_", StringComparison.Ordinal) || RootFields.Contains(pair.Key)) continue;
                warnings.Add("根级：未消费字段 " + pair.Key);
            }
            var commands = root.ContainsKey("commands") ? root["commands"] as object[] : null;
            if (commands != null) CollectCommands(commands, "", warnings);
            return warnings;
        }

        private static void CollectCommands(object[] commands, string prefix, List<string> warnings)
        {
            for (var index = 0; index < commands.Length; index++)
            {
                var command = commands[index] as Dictionary<string, object>;
                if (command == null) continue;
                var path = prefix + (index + 1);
                var type = command.ContainsKey("type") ? Convert.ToString(command["type"]).ToLowerInvariant() : "";
                string[] fields;
                // 未知 type 由预检拒绝，这里不重复报告。
                if (!TypeFields.TryGetValue(type, out fields)) continue;
                var known = new HashSet<string>(fields, StringComparer.Ordinal);
                known.Add("type");
                if (!SettingTypes.Contains(type))
                {
                    known.Add("layer"); known.Add("color"); known.Add("lineweight"); known.Add("id");
                }
                foreach (var pair in command)
                {
                    if (pair.Key.StartsWith("_", StringComparison.Ordinal) || known.Contains(pair.Key)) continue;
                    warnings.Add("第 " + path + " 条（" + type + "）：未消费字段 " + pair.Key);
                }
                if (type == "block")
                {
                    var body = command.ContainsKey("commands") ? command["commands"] as object[] : null;
                    if (body != null) CollectCommands(body, path + ".", warnings);
                }
            }
        }
    }
}
