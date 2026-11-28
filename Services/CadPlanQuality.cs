using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>Checks stated dimensions against actual geometry, without inventing missing measurements.</summary>
    internal static class CadPlanQuality
    {
        public static bool IsUnit(string unit) { return unit == "mm" || unit == "cm" || unit == "m"; }
        public static double UnitFactor(string unit) { return unit == "cm" ? 10 : unit == "m" ? 1000 : 1; }

        public static double SuggestDimensionScale(Dictionary<string, object> root)
        { return SuggestDisplayScale(root, false); }

        public static double SuggestLinetypeScale(Dictionary<string, object> root)
        { return SuggestDisplayScale(root, true); }

        private static double SuggestDisplayScale(Dictionary<string, object> root, bool linetype)
        {
            if (!root.ContainsKey("views")) return 0;
            var minX = double.MaxValue; var minY = double.MaxValue;
            var maxX = double.MinValue; var maxY = double.MinValue;
            foreach (Dictionary<string, object> c in (object[])root["commands"])
            {
                var type = Convert.ToString(c["type"]).ToLowerInvariant();
                if (type == "frame" || type == "block" || type == "insert") return 0;
                if (type == "setvar")
                {
                    var name = Convert.ToString(c["name"]);
                    if (linetype ? name.Equals("LTSCALE", StringComparison.OrdinalIgnoreCase)
                        : name.Equals("DIMSCALE", StringComparison.OrdinalIgnoreCase) || name.Equals("DIMTXT", StringComparison.OrdinalIgnoreCase)) return 0;
                }
                if (type.StartsWith("dim", StringComparison.Ordinal) || type == "text" || type == "mtext") continue;
                var points = new List<object>();
                foreach (var field in new[] { "p1", "p2", "center", "position" }) if (c.ContainsKey(field)) points.Add(c[field]);
                if (c.ContainsKey("points")) points.AddRange((object[])c["points"]);
                var radius = c.ContainsKey("radius") ? Number(c["radius"]) : type == "donut" ? Number(c["outerDiameter"]) / 2 : 0;
                foreach (var point in points)
                {
                    var p = ReadPoint(point);
                    minX = Math.Min(minX, p[0] - radius); maxX = Math.Max(maxX, p[0] + radius);
                    minY = Math.Min(minY, p[1] - radius); maxY = Math.Max(maxY, p[1] + radius);
                }
            }
            if (minX == double.MaxValue) return 0;
            var target = Math.Max(maxX - minX, maxY - minY) / 150;
            foreach (var scale in new[] { 1.0, 2, 5, 10, 20, 25, 50, 100, 200, 500, 1000, 2000 })
                if (scale >= target) return scale;
            return 2000;
        }

        public static List<string> DimensionErrors(Dictionary<string, object> root)
        {
            var errors = new List<string>();
            var unit = root.ContainsKey("sourceUnit") ? Convert.ToString(root["sourceUnit"]) : "mm";
            var factor = root.ContainsKey("coordinateUnit") && Convert.ToString(root["coordinateUnit"]) == "source" ? 1 : UnitFactor(unit);
            CheckDimensions((object[])root["commands"], factor, errors, "");
            return errors;
        }

        private static void CheckDimensions(object[] commands, double factor, List<string> errors, string prefix)
        {
            for (var i = 0; i < commands.Length && errors.Count < 12; i++)
            {
                var c = (Dictionary<string, object>)commands[i];
                var type = Convert.ToString(c["type"]).ToLowerInvariant();
                var position = prefix + (i + 1);
                if (type == "block") { CheckDimensions((object[])c["commands"], factor, errors, position + "."); continue; }
                if (!type.StartsWith("dim", StringComparison.Ordinal)) continue;
                var angular = type == "dimangular";
                var a = ReadPoint(c[type == "dimradius" || type == "dimdiameter" ? "center" : "p1"]);
                var b = ReadPoint(c[type == "dimradius" || type == "dimdiameter" ? "point" : "p2"]);
                var dx = b[0] - a[0]; var dy = b[1] - a[1];
                var length = Math.Sqrt(dx * dx + dy * dy);
                if (angular) length = AngularDegrees(c);
                if (type == "dimdiameter") length *= 2;
                if (type == "dimlinear" || type == "dim")
                {
                    var angle = c.ContainsKey("rotation") ? Number(c["rotation"]) * Math.PI / 180 : 0;
                    length = Math.Abs(dx * Math.Cos(angle) + dy * Math.Sin(angle));
                }
                if (length < 1e-7) { errors.Add("第 " + position + " 条：标注测量长度为零。"); continue; }
                if (c.ContainsKey("value"))
                {
                    var expected = Number(c["value"]) * (angular ? 1 : factor);
                    if (expected <= 0 || Math.Abs(length - expected) > Math.Max(0.01, expected * 0.00001))
                        errors.Add("第 " + position + " 条：value=" + c["value"] + "，当前坐标单位下应测得 "
                            + expected.ToString("0.###", CultureInfo.InvariantCulture) + "，实际测得 "
                            + length.ToString("0.###", CultureInfo.InvariantCulture) + "；单位系数=" + factor
                            + "。请核对 sourceUnit/coordinateUnit 和坐标，勿覆盖标注文字或改动原图读数。");
                }
                if (c.ContainsKey("text"))
                {
                    var text = Convert.ToString(c["text"]).Trim();
                    if (text.Length > 0 && !text.Contains("<>"))
                        errors.Add("第 " + position + " 条：标注 text 必须保留 <> 实际测量占位符，不能用固定文字伪装尺寸。");
                }
                if (c.ContainsKey("confidence"))
                {
                    var confidence = Convert.ToString(c["confidence"]);
                    if (confidence != "read" && confidence != "inferred" && confidence != "unknown")
                        errors.Add("第 " + position + " 条：confidence 仅支持 read/inferred/unknown。");
                }
            }
        }

        internal static List<string> MaterialLeaderErrors(object[] commands)
        {
            var errors = new List<string>();
            CheckMaterialLeaders(commands, "", errors);
            return errors;
        }

        private static void CheckMaterialLeaders(object[] commands, string prefix, List<string> errors)
        {
            for (var i = 0; i < commands.Length && errors.Count < 12; i++)
            {
                var c = (Dictionary<string, object>)commands[i];
                var type = Convert.ToString(c["type"]).ToLowerInvariant();
                var path = prefix + (i + 1);
                if (type == "block") { CheckMaterialLeaders((object[])c["commands"], path + ".", errors); continue; }
                if (type != "leader" || !c.ContainsKey("material")) continue;
                string expected; double paper;
                if (!HatchMaterialPolicy.TryResolve(Convert.ToString(c["material"]), out expected, out paper))
                { errors.Add("第 " + path + " 条：材料引线的 material 未知。"); continue; }
                var target = c.ContainsKey("targetLayer") ? Convert.ToString(c["targetLayer"]) : "";
                if (String.IsNullOrWhiteSpace(target))
                { errors.Add("第 " + path + " 条：材料引线必须指定 targetLayer，指向实际材料填充。"); continue; }
                var tip = ReadPoint(((object[])c["points"])[0]);
                var patterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Dictionary<string, object> h in commands)
                {
                    if (!Convert.ToString(h["type"]).Equals("hatch", StringComparison.OrdinalIgnoreCase)
                        || !h.ContainsKey("layer") || !Convert.ToString(h["layer"]).Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!HatchBoundaryValidator.ContainsMaterial(h, tip)) continue;
                    var pattern = h.ContainsKey("pattern") ? Convert.ToString(h["pattern"]) : "ANSI31";
                    if (h.ContainsKey("material")) { string resolved; double size; if (HatchMaterialPolicy.TryResolve(Convert.ToString(h["material"]), out resolved, out size)) pattern = resolved; }
                    patterns.Add(pattern);
                }
                var matches = patterns.Contains(expected) || (expected == "AR-CONC" && patterns.Contains("ANSI31")
                    && (patterns.Contains("DOTS") || patterns.Contains("AR-SAND")));
                if (!matches) errors.Add("第 " + path + " 条：材料引线箭头未落在 targetLayer 的对应材料填充内（不能落空、指向内孔或用黑块代替材料纹理）。");
            }
        }

        internal static double Number(object value) { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
        internal static double AngularDegrees(Dictionary<string, object> c)
        {
            var o = ReadPoint(c["center"]); var a = ReadPoint(c["p1"]); var b = ReadPoint(c["p2"]);
            var ax = a[0] - o[0]; var ay = a[1] - o[1]; var bx = b[0] - o[0]; var by = b[1] - o[1];
            if (ax * ax + ay * ay < 1e-16 || bx * bx + by * by < 1e-16) return Double.NaN;
            return Math.Abs(Math.Atan2(ax * by - ay * bx, ax * bx + ay * by)) * 180 / Math.PI;
        }
        internal static bool IsInsideAngularSector(Dictionary<string, object> c)
        {
            var o = ReadPoint(c["center"]); var a = ReadPoint(c["p1"]); var b = ReadPoint(c["p2"]); var p = ReadPoint(c["position"]);
            if (Math.Abs(p[0] - o[0]) + Math.Abs(p[1] - o[1]) < 1e-8) return false;
            var start = Math.Atan2(a[1] - o[1], a[0] - o[0]); var end = Math.Atan2(b[1] - o[1], b[0] - o[0]);
            var span = (end - start + 2 * Math.PI) % (2 * Math.PI);
            if (span > Math.PI) { start = end; span = 2 * Math.PI - span; }
            var offset = (Math.Atan2(p[1] - o[1], p[0] - o[0]) - start + 2 * Math.PI) % (2 * Math.PI);
            return offset > 1e-8 && offset < span - 1e-8;
        }
        internal static double[] ReadPoint(object value)
        {
            var a = value as object[];
            if (a != null) return new[] { Number(a[0]), Number(a[1]) };
            var d = (Dictionary<string, object>)value;
            return new[] { Number(d["x"]), Number(d["y"]) };
        }

        public static string ImageContractError(string json)
        {
            var root = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.DeserializeObject(json);
            return CadPlanError.JoinMessages(ImageContractErrors(root));
        }

        internal static List<CadPlanError> ImageContractErrors(Dictionary<string, object> root)
        {
            var errors = new List<CadPlanError>();
            var hasUnit = root.ContainsKey("sourceUnit");
            if (!hasUnit || !IsUnit(Convert.ToString(root["sourceUnit"])))
                errors.Add(CadPlanError.Image(hasUnit ? "unsupported_value" : "missing_field", "", "sourceUnit",
                    "图片复刻必须声明 sourceUnit（mm/cm/m）；源图单位不明时请说明，停止绘图。"));
            var views = root.ContainsKey("views") ? root["views"] as object[] : null;
            if (views == null || views.Length == 0)
                errors.Add(CadPlanError.Image("missing_field", "", "views",
                    "图片复刻必须列出实际可见 views 名称，不补画题面要求但未给出的视图。"));
            object commands;
            var remaining = 400;
            if (root.TryGetValue("commands", out commands))
                CheckImageCommands(commands as object[], "", 0, ref remaining, errors);
            return errors;
        }

        // Metadata is independent of geometry. Traverse defensively even when geometry precheck failed.
        private static void CheckImageCommands(object[] commands, string prefix, int depth, ref int remaining, List<CadPlanError> errors)
        {
            if (commands == null || depth > 8) return;
            for (var i = 0; i < commands.Length && remaining > 0 && errors.Count < 12; i++)
            {
                remaining--;
                var c = commands[i] as Dictionary<string, object>;
                object rawType;
                if (c == null || !c.TryGetValue("type", out rawType)) continue;
                var type = rawType as string;
                if (type == null) continue;
                var path = prefix + (i + 1);
                object nested;
                if (type.Equals("block", StringComparison.OrdinalIgnoreCase) && c.TryGetValue("commands", out nested))
                    CheckImageCommands(nested as object[], path + ".", depth + 1, ref remaining, errors);
                if (!type.StartsWith("dim", StringComparison.OrdinalIgnoreCase)) continue;
                var hasValue = c.ContainsKey("value");
                var hasConfidence = c.ContainsKey("confidence");
                if (!hasValue || !hasConfidence)
                    errors.Add(CadPlanError.Image("missing_field", path,
                        !hasValue && !hasConfidence ? "value/confidence" : hasValue ? "confidence" : "value",
                        "第 " + path + " 条：图片中的每条尺寸标注需附 value（源图单位）与 confidence（read/inferred/unknown）。"));
            }
        }

        public static string Describe(string json)
        {
            var root = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.DeserializeObject(json);
            var read = 0; var estimated = 0;
            Count((object[])root["commands"], ref read, ref estimated);
            return "尺寸：读数 " + read + "，推断/未核实 " + estimated + "（几何一致性通过不代表源图识别正确）。";
        }

        private static void Count(object[] commands, ref int read, ref int estimated)
        {
            foreach (Dictionary<string, object> c in commands)
            {
                var type = Convert.ToString(c["type"]).ToLowerInvariant();
                if (type == "block") Count((object[])c["commands"], ref read, ref estimated);
                else if (type.StartsWith("dim", StringComparison.Ordinal))
                { if (c.ContainsKey("confidence") && Convert.ToString(c["confidence"]) == "read") read++; else estimated++; }
            }
        }
    }
}
