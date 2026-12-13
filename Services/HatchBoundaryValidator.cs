using System;
using System.Collections.Generic;
using System.Globalization;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>Planar hatch topology, including signed circular segments on the outer loop.</summary>
    internal static class HatchBoundaryValidator
    {
        internal static bool IsCircular(Dictionary<string, object> command)
        {
            return command.ContainsKey("center") || command.ContainsKey("radius") || command.ContainsKey("innerRadius");
        }

        internal static int ExpectedLoops(Dictionary<string, object> command)
        {
            return 1 + (IsCircular(command) ? (command.ContainsKey("innerRadius") ? 1 : 0)
                : command.ContainsKey("holes") ? ((object[])command["holes"]).Length : 0);
        }

        internal static double ExpectedArea(Dictionary<string, object> command, bool subtractHoles)
        {
            if (IsCircular(command))
            {
                var radius = CadPlanQuality.Number(command["radius"]);
                var inner = subtractHoles && command.ContainsKey("innerRadius") ? CadPlanQuality.Number(command["innerRadius"]) : 0;
                return Math.PI * (radius - inner) * (radius + inner);
            }
            var points = Points((object[])command["points"]);
            var area = Area(points, Arcs(command, points));
            if (subtractHoles && command.ContainsKey("holes"))
                foreach (object[] hole in (object[])command["holes"]) area -= Area(Points(hole));
            return area;
        }

        private static double Area(List<double[]> points, HatchArc[] arcs = null)
        {
            var sum = 0d;
            for (var i = 1; i < points.Count - 1; i++) sum += Cross(points[0], points[i], points[i + 1]);
            var area = sum / 2;
            if (arcs != null)
                foreach (var arc in arcs) if (arc != null) area += arc.SegmentArea;
            return Math.Abs(area);
        }

        private static HatchArc[] Arcs(Dictionary<string, object> command, List<double[]> points)
        {
            if (!command.ContainsKey("bulges")) return null;
            var values = (object[])command["bulges"];
            var arcs = new HatchArc[points.Count];
            for (var i = 0; i < arcs.Length; i++)
            {
                var bulge = CadPlanQuality.Number(values[i]);
                if (bulge != 0) arcs[i] = new HatchArc(points[i], points[(i + 1) % points.Count], bulge);
            }
            return arcs;
        }

        public static string Check(Dictionary<string, object> command)
        {
            var rings = new List<List<double[]>> { Points((object[])command["points"]) };
            if (command.ContainsKey("holes")) foreach (object[] hole in (object[])command["holes"]) rings.Add(Points(hole));
            var count = 0; var span = 0.0;
            foreach (var ring in rings)
            {
                count += ring.Count;
                foreach (var p in ring) span = Math.Max(span, Math.Max(Math.Abs(p[0] - ring[0][0]), Math.Abs(p[1] - ring[0][1])));
            }
            if (count > 2048) return "填充全部边界合计不得超过 2048 个顶点，请简化边界。";
            var tolerance = Math.Max(1e-9, span * 1e-10);
            if (command.ContainsKey("bulges"))
            {
                var values = command["bulges"] as object[];
                if (values == null || values.Length != rings[0].Count || values.Length != ((object[])command["points"]).Length)
                    return "bulges 须与 points 等长，填充外环自动闭合，请勿重复首点。";
                foreach (var value in values)
                {
                    if (!CadPlanValidator.IsNumber(value)) return "bulges 必须是有限数字。";
                    var b = Math.Abs(CadPlanQuality.Number(value));
                    if (b > 1 || (b != 0 && b < 0.0001))
                        return "bulges 非零绝对值须在 0.0001 至 1 之间，超过半圆请拆分。";
                }
            }
            var outerArcs = Arcs(command, rings[0]);
            for (var r = 0; r < rings.Count; r++)
            {
                var ring = rings[r];
                var arcs = r == 0 ? outerArcs : null;
                var label = r == 0 ? "外环" : "内环 " + r;
                if (ring.Count < 3) return label + "至少需要 3 个不同顶点。";
                for (var i = 0; i < ring.Count; i++)
                    if (Distance(ring[i], ring[(i + 1) % ring.Count]) <= tolerance) return label + "含重复顶点或零长度边。";
                for (var i = 0; i < ring.Count; i++)
                {
                    var a = ring[i]; var b = ring[(i + 1) % ring.Count]; var c = ring[(i + 2) % ring.Count];
                    if ((arcs == null || (arcs[i] == null && arcs[(i + 1) % ring.Count] == null))
                        && Orientation(a, b, c, tolerance) == 0 && (b[0] - a[0]) * (c[0] - b[0]) + (b[1] - a[1]) * (c[1] - b[1]) < 0)
                        return label + "存在回折尖刺，请按边界顺序输出顶点。";
                    for (var j = i + 1; j < ring.Count; j++)
                    {
                        var shared = j == i + 1 ? b : i == 0 && j == ring.Count - 1 ? a : null;
                        if (Touches(ring, i, arcs, ring, j, arcs, shared, tolerance))
                            return label + "自交（边 " + (i + 1) + " 与 " + (j + 1) + "），请修正边界，勿用固定面积掩盖。";
                    }
                }
                if (Area(ring, arcs) <= tolerance * tolerance / 2) return label + "面积为零。";
                if (r == 0) continue;
                for (var other = 0; other < r; other++)
                {
                    var prior = rings[other];
                    for (var i = 0; i < ring.Count; i++) for (var j = 0; j < prior.Count; j++)
                        if (Touches(ring, i, null, prior, j, other == 0 ? outerArcs : null, null, tolerance))
                            return "内孔与外边界或其他内孔相交/接触：内环 " + r + " 的边 " + Segment(ring, i)
                                + " 与" + (other == 0 ? "外环" : "内环 " + other) + "的边 " + Segment(prior, j)
                                + "。若源图是敞口、槽口或U形截面，应把缺口并入凹多边形外环，不得用贴住外环的 holes；"
                                + "若是封闭孔，按源尺寸分离边界，不得删除孔洞或缩改尺寸来通过校验。";
                    if (other > 0 && (Inside(ring[0], rings[other]) || Inside(rings[other][0], ring))) return "内孔不得重叠或嵌套。";
                }
                if (!Inside(ring[0], rings[0], outerArcs)) return "内孔越出填充外边界。";
            }
            return null;
        }
        internal static bool ContainsMaterial(Dictionary<string, object> command, double[] point)
        {
            if (IsCircular(command))
            {
                var distance = Distance(CadPlanQuality.ReadPoint(command["center"]), point);
                var outerRadius = CadPlanQuality.Number(command["radius"]);
                return distance < outerRadius &&
                    (!command.ContainsKey("innerRadius") || distance > CadPlanQuality.Number(command["innerRadius"]));
            }
            var outer = Points((object[])command["points"]);
            if (!Inside(point, outer, Arcs(command, outer))) return false;
            if (command.ContainsKey("holes"))
                foreach (object[] hole in (object[])command["holes"])
                    if (Inside(point, Points(hole), null, true)) return false;
            return true;
        }

        private static List<double[]> Points(object[] values)
        {
            var points = new List<double[]>(); foreach (var value in values) points.Add(CadPlanQuality.ReadPoint(value));
            if (points.Count > 1 && Distance(points[0], points[points.Count - 1]) < 1e-9) points.RemoveAt(points.Count - 1);
            return points;
        }
        private static bool Touches(List<double[]> first, int i, HatchArc[] arcs, List<double[]> second, int j,
            HatchArc[] others, double[] shared, double tolerance)
        {
            var a = arcs == null ? null : arcs[i];
            var b = others == null ? null : others[j];
            if (a != null && b != null) return a.Intersects(b, shared, tolerance);
            if (a != null) return a.Intersects(second[j], second[(j + 1) % second.Count], shared, tolerance);
            if (b != null) return b.Intersects(first[i], first[(i + 1) % first.Count], shared, tolerance);
            return shared == null && Intersects(first[i], first[(i + 1) % first.Count], second[j], second[(j + 1) % second.Count], tolerance);
        }
        private static string Segment(List<double[]> ring, int index)
        { return Segment(new[] { ring[index], ring[(index + 1) % ring.Count] }); }
        private static string Segment(double[][] edge)
        { return "[" + edge[0][0].ToString("G10", CultureInfo.InvariantCulture) + "," + edge[0][1].ToString("G10", CultureInfo.InvariantCulture)
            + "]-[" + edge[1][0].ToString("G10", CultureInfo.InvariantCulture) + "," + edge[1][1].ToString("G10", CultureInfo.InvariantCulture) + "]"; }
        private static double Distance(double[] a, double[] b) { var x = b[0] - a[0]; var y = b[1] - a[1]; return Math.Sqrt(x * x + y * y); }
        private static double Cross(double[] a, double[] b, double[] c) { return (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]); }
        private static int Orientation(double[] a, double[] b, double[] c, double tolerance)
        { var value = Cross(a, b, c); var error = tolerance * (Distance(a, b) + Distance(a, c)); return Math.Abs(value) <= error ? 0 : value > 0 ? 1 : -1; }
        private static bool OnSegment(double[] a, double[] b, double[] p, double tolerance)
        { return p[0] >= Math.Min(a[0], b[0]) - tolerance && p[0] <= Math.Max(a[0], b[0]) + tolerance && p[1] >= Math.Min(a[1], b[1]) - tolerance && p[1] <= Math.Max(a[1], b[1]) + tolerance; }
        private static bool Intersects(double[] a, double[] b, double[] c, double[] d, double tolerance)
        {
            var x = Orientation(a, b, c, tolerance); var y = Orientation(a, b, d, tolerance);
            var z = Orientation(c, d, a, tolerance); var w = Orientation(c, d, b, tolerance);
            return (x * y < 0 && z * w < 0) || (x == 0 && OnSegment(a, b, c, tolerance)) || (y == 0 && OnSegment(a, b, d, tolerance))
                || (z == 0 && OnSegment(c, d, a, tolerance)) || (w == 0 && OnSegment(c, d, b, tolerance));
        }
        private static bool Inside(double[] p, List<double[]> ring, HatchArc[] arcs = null, bool includeBoundary = false)
        {
            var inside = false;
            for (var i = 0; i < ring.Count; i++)
            {
                var a = ring[i]; var b = ring[(i + 1) % ring.Count];
                var arc = arcs == null ? null : arcs[i];
                var cross = Cross(a, b, p);
                if (arc == null)
                {
                    if (Orientation(a, b, p, 1e-9) == 0 && OnSegment(a, b, p, 1e-9)) return includeBoundary;
                }
                else
                {
                    if (arc.OnArc(p, 1e-9)) return includeBoundary;
                    // Replacing a chord by its arc toggles parity inside the circular segment.
                    if (arc.InSegment(p, cross)) inside = !inside;
                }
                if ((a[1] > p[1]) != (b[1] > p[1]) && (b[1] > a[1] ? cross > 0 : cross < 0)) inside = !inside;
            }
            return inside;
        }
    }
}
