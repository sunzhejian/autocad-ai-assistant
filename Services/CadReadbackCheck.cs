using System;
using System.Collections.Generic;
using System.Globalization;

namespace AutoCAD.AI.Assistant.Services
{
    // 读回比对纯逻辑：从计划命令推导期望几何，并与提交后读回的实际值做容差比对。
    // 数值/坐标/缺省语义与 CadDrawingExecutor 的 ToNumber/Text/Boolean/ToPoint 保持一致，
    // 不引用 AutoCAD 程序集，便于离线回归。仅借鉴"保存后读回核验"思想，不复制第三方代码。
    internal static class CadReadbackCheck
    {
        // 推导期望几何；不支持或无法安全推导的类型返回 null（交由原生校核或跳过）。
        internal static Dictionary<string, object> ExpectedGeometry(Dictionary<string, object> command)
        {
            var type = Text(command, "type").ToLowerInvariant();
            switch (type)
            {
                case "line":
                {
                    var points = PointList(command, "points");
                    if (points == null || points.Count < 2) return null;
                    var step = Boolean(command, "pairs") ? 2 : 1;
                    var segments = new object[step == 2 ? points.Count / 2 : points.Count - 1];
                    for (var i = 0; i + 1 < points.Count; i += step)
                        segments[i / step] = new[] { points[i][0], points[i][1], points[i + 1][0], points[i + 1][1] };
                    return new Dictionary<string, object> { { "segments", segments } };
                }
                case "polyline":
                {
                    var points = PointList(command, "points");
                    if (points == null || points.Count < 2) return null;
                    var bulges = command.ContainsKey("bulges") ? command["bulges"] as object[] : null;
                    if (bulges != null && bulges.Length < points.Count) return null;
                    // 执行器以 Point2d 建二维多段线，z 不参与，读回只比对 XY。
                    var flat = new List<double[]>(points.Count);
                    foreach (var point in points) flat.Add(new[] { point[0], point[1] });
                    return PolylineExpected(flat, Boolean(command, "closed"), Number(command, "width", 0), bulges);
                }
                case "rect":
                case "rectangle":
                {
                    var p1 = ToPoint(command.ContainsKey("p1") ? command["p1"] : null);
                    var p2 = ToPoint(command.ContainsKey("p2") ? command["p2"] : null);
                    if (p1 == null || p2 == null) return null;
                    var points = new List<double[]> {
                        new[] { p1[0], p1[1] }, new[] { p2[0], p1[1] }, new[] { p2[0], p2[1] }, new[] { p1[0], p2[1] } };
                    return PolylineExpected(points, true, 0, null);
                }
                case "ngon":
                case "polygon":
                {
                    var center = ToPoint(command.ContainsKey("center") ? command["center"] : null);
                    var sides = (int)Number(command, "sides", 6);
                    var radius = Number(command, "radius", 0);
                    if (center == null || sides < 3 || radius <= 0) return null;
                    var rotation = Number(command, "rotation", 90) * Math.PI / 180.0;
                    var points = new List<double[]>();
                    for (var i = 0; i < sides; i++)
                    {
                        var angle = rotation + 2 * Math.PI * i / sides;
                        points.Add(new[] { center[0] + radius * Math.Cos(angle), center[1] + radius * Math.Sin(angle) });
                    }
                    return PolylineExpected(points, true, 0, null);
                }
                case "donut":
                {
                    var center = ToPoint(command.ContainsKey("center") ? command["center"] : null);
                    if (center == null) return null;
                    var inner = Number(command, "innerDiameter", 0);
                    var outer = Number(command, "outerDiameter", 0);
                    var radius = (inner + outer) / 4;
                    var width = (outer - inner) / 2;
                    var points = new List<double[]> {
                        new[] { center[0] - radius, center[1] }, new[] { center[0] + radius, center[1] } };
                    return PolylineExpected(points, true, width, new object[] { 1.0, 1.0 });
                }
                case "circle":
                {
                    var center = ToPoint(command.ContainsKey("center") ? command["center"] : null);
                    var radius = Number(command, "radius", 0);
                    if (center == null || radius <= 0) return null;
                    return new Dictionary<string, object> {
                        { "center", new[] { center[0], center[1] } }, { "radius", radius } };
                }
                case "ellipse":
                {
                    var center = ToPoint(command.ContainsKey("center") ? command["center"] : null);
                    if (center == null) return null;
                    var major = Number(command, "major", 0);
                    var rotation = Number(command, "rotation", 0) * Math.PI / 180;
                    return new Dictionary<string, object> {
                        { "center", new[] { center[0], center[1] } },
                        { "major_axis", new[] { major * Math.Cos(rotation), major * Math.Sin(rotation) } },
                        { "ratio", Number(command, "ratio", 0.6) },
                        { "start_deg", Number(command, "startParam", 0) },
                        { "sweep", Number(command, "endParam", 360) - Number(command, "startParam", 0) } };
                }
                case "arc":
                {
                    var center = ToPoint(command.ContainsKey("center") ? command["center"] : null);
                    var radius = Number(command, "radius", 0);
                    if (center == null || radius <= 0) return null;
                    return new Dictionary<string, object> {
                        { "center", new[] { center[0], center[1] } }, { "radius", radius },
                        { "start_deg", NormalizeDegrees(Number(command, "start", 0)) },
                        { "end_deg", NormalizeDegrees(Number(command, "end", 90)) } };
                }
                case "text":
                {
                    var position = ToPoint(command.ContainsKey("position") ? command["position"] : null);
                    if (position == null) return null;
                    return new Dictionary<string, object> {
                        { "content", Text(command, "content") },
                        { "position", new[] { position[0], position[1] } },
                        { "height", Math.Max(Number(command, "height", 3.5), 0.1) },
                        { "rotation_deg", NormalizeDegrees(Number(command, "rotation", 0)) } };
                }
                case "mtext":
                {
                    var position = ToPoint(command.ContainsKey("position") ? command["position"] : null);
                    if (position == null) return null;
                    var content = Text(command, "content").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\P");
                    return new Dictionary<string, object> {
                        { "content", content },
                        { "position", new[] { position[0], position[1] } },
                        { "height", Math.Max(Number(command, "height", 3.5), 0.1) },
                        { "width", Math.Max(Number(command, "width", 0), 0) },
                        { "rotation_deg", NormalizeDegrees(Number(command, "rotation", 0)) } };
                }
                case "point":
                {
                    var position = ToPoint(command.ContainsKey("position") ? command["position"] : null);
                    if (position == null) return null;
                    return new Dictionary<string, object> { { "position", position } };
                }
                default:
                    return null;
            }
        }

        // 与执行器一致：图层名 Trim，空白落到 "0"。
        internal static string ExpectedLayer(Dictionary<string, object> command)
        {
            var layer = Text(command, "layer");
            return layer.Length == 0 ? "0" : layer;
        }

        // 递归比对期望/实际：数值按容差，_deg 键按严格 1e-6 绝对角度容差，字符串/布尔精确。
        internal static List<string> Compare(Dictionary<string, object> expected, Dictionary<string, object> actual)
        {
            var issues = new List<string>();
            CompareValue(expected, actual, "", issues);
            return issues;
        }

        private static Dictionary<string, object> PolylineExpected(List<double[]> points, bool closed, double width, object[] bulges)
        {
            var vertices = new object[points.Count];
            var widths = new object[points.Count];
            var vertexBulges = new object[points.Count];
            for (var i = 0; i < points.Count; i++)
            {
                vertices[i] = points[i];
                widths[i] = width;
                vertexBulges[i] = bulges == null ? 0.0 : ToNumber(bulges[i]);
            }
            return new Dictionary<string, object> {
                { "vertices", vertices }, { "closed", closed }, { "bulges", vertexBulges }, { "widths", widths } };
        }

        private static void CompareValue(object expected, object actual, string path, List<string> issues)
        {
            var label = path.Length == 0 ? "根" : path;
            if (expected == null)
            {
                if (actual != null) issues.Add(label + " 期望为空，实际非空");
                return;
            }
            var expectedMap = expected as Dictionary<string, object>;
            if (expectedMap != null)
            {
                var actualMap = actual as Dictionary<string, object>;
                if (actualMap == null) { issues.Add(label + " 类型不一致：期望对象，实际 " + TypeName(actual)); return; }
                foreach (var pair in expectedMap)
                {
                    var childPath = path.Length == 0 ? pair.Key : path + "." + pair.Key;
                    if (!actualMap.ContainsKey(pair.Key)) { issues.Add(childPath + " 缺少键"); continue; }
                    CompareValue(pair.Value, actualMap[pair.Key], childPath, issues);
                }
                return;
            }
            var expectedArray = expected as Array;
            if (expectedArray != null)
            {
                var actualArray = actual as Array;
                if (actualArray == null) { issues.Add(label + " 类型不一致：期望数组，实际 " + TypeName(actual)); return; }
                if (expectedArray.Length != actualArray.Length)
                {
                    issues.Add(label + " 数组长度不一致：期望 " + expectedArray.Length + "，实际 " + actualArray.Length);
                    return;
                }
                for (var i = 0; i < expectedArray.Length; i++)
                    CompareValue(expectedArray.GetValue(i), actualArray.GetValue(i), path + "[" + i + "]", issues);
                return;
            }
            if (IsNumber(expected))
            {
                if (!IsNumber(actual)) { issues.Add(label + " 类型不一致：期望数值，实际 " + TypeName(actual)); return; }
                var e = Convert.ToDouble(expected);
                var a = Convert.ToDouble(actual);
                if (path.EndsWith("_deg", StringComparison.Ordinal))
                {
                    e = NormalizeDegrees(e);
                    a = NormalizeDegrees(a);
                    var diff = Math.Abs(e - a);
                    if (diff > 180) diff = 360 - diff;
                    if (diff > 1e-6) issues.Add(label + " 期望=" + e + "，实际=" + a + "（超出角度容差）");
                    return;
                }
                var tolerance = Math.Max(1e-6, Math.Abs(e) * 1e-6);
                if (Double.IsNaN(a) || Double.IsInfinity(a) || Math.Abs(e - a) > tolerance)
                    issues.Add(label + " 期望=" + e + "，实际=" + a + "（超出容差）");
                return;
            }
            if (expected is bool)
            {
                if (!(actual is bool) || (bool)expected != (bool)actual)
                    issues.Add(label + " 期望=" + expected + "，实际=" + Convert.ToString(actual));
                return;
            }
            var expectedText = expected as string;
            if (expectedText != null)
            {
                var actualText = actual as string;
                if (actualText == null || !String.Equals(expectedText, actualText, StringComparison.Ordinal))
                    issues.Add(label + " 期望=\"" + expectedText + "\"，实际=\"" + Convert.ToString(actual) + "\"");
                return;
            }
            issues.Add(label + " 不支持的期望类型 " + expected.GetType().Name);
        }

        private static bool IsNumber(object value)
        {
            return value is double || value is int || value is decimal || value is long || value is float;
        }

        private static string TypeName(object value)
        {
            return value == null ? "null" : value.GetType().Name;
        }

        private static double NormalizeDegrees(double value)
        {
            return ((value % 360) + 360) % 360;
        }

        private static List<double[]> PointList(Dictionary<string, object> command, string key)
        {
            var raw = command.ContainsKey(key) ? command[key] as object[] : null;
            if (raw == null) return null;
            var points = new List<double[]>();
            foreach (var item in raw)
            {
                var point = ToPoint(item);
                if (point == null) return null;
                points.Add(point);
            }
            return points;
        }

        // 以下四个助手与 CadDrawingExecutor 的私有语义逐字对应，改动执行器时须同步。
        private static double[] ToPoint(object value)
        {
            var array = value as object[];
            if (array != null && array.Length >= 2)
                return new[] { ToNumber(array[0]), ToNumber(array[1]), array.Length > 2 ? ToNumber(array[2]) : 0 };
            var map = value as Dictionary<string, object>;
            if (map != null) return new[] { Number(map, "x", 0), Number(map, "y", 0), Number(map, "z", 0) };
            return null;
        }

        private static string Text(Dictionary<string, object> command, string key)
        {
            if (!command.ContainsKey(key) || command[key] == null) return string.Empty;
            return Convert.ToString(command[key]).Trim();
        }

        private static double Number(Dictionary<string, object> command, string key, double fallback)
        {
            return command.ContainsKey(key) ? ToNumber(command[key]) : fallback;
        }

        private static double ToNumber(object value)
        {
            if (value == null) return 0;
            if (value is double) return (double)value;
            if (value is int) return (int)value;
            if (value is decimal) return (double)(decimal)value;
            if (value is long) return (long)value;
            double result;
            return double.TryParse(Convert.ToString(value), NumberStyles.Float, CultureInfo.InvariantCulture, out result) ? result : 0;
        }

        private static bool Boolean(Dictionary<string, object> command, string key)
        {
            if (!command.ContainsKey(key)) return false;
            var value = command[key];
            if (value is bool) return (bool)value;
            return string.Equals(Convert.ToString(value), "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
