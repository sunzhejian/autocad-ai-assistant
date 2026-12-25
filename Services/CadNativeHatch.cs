using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutoCAD.AI.Assistant.Services
{
    internal static class CadNativeHatch
    {
        // All executor-created hatches use polyline loops. Keep AutoCAD's own
        // pre-commit Area check. On readback inspect the vertices actually stored,
        // including each outgoing bulge, then integrate those loops independently.
        private sealed class Ring
        {
            internal readonly List<Point2d> Points = new List<Point2d>();
            internal readonly List<double> Bulges = new List<double>();

            internal void Add(Point2d p, double b)
            {
                if (!Finite(p.X) || !Finite(p.Y) || !Finite(b)) throw new InvalidOperationException("填充边界含非有限值。");
                Points.Add(p);
                Bulges.Add(b);
            }

            internal void Close()
            {
                var last = Points.Count - 1;
                if (last > 0 && Points[0].GetDistanceTo(Points[last]) < 1e-9)
                {
                    Points.RemoveAt(last);
                    Bulges.RemoveAt(last);
                }
            }

            internal bool Matches(Ring expected)
            {
                var n = Points.Count;
                if (n < 3 || n != expected.Points.Count) return false;
                // Polyline loops can have a different first vertex or winding.
                // On reversal, the incoming bulge becomes the negated outgoing one.
                for (var start = 0; start < n; start++)
                {
                    if (Points[0].GetDistanceTo(expected.Points[start]) > 1e-6) continue;
                    var forward = true; var reverse = true;
                    for (var i = 0; i < n && (forward || reverse); i++)
                    {
                        var f = (start+i)%n; var r = (start+n-i)%n;
                        forward = forward && Points[i].GetDistanceTo(expected.Points[f]) <= 1e-6
                            && Math.Abs(Bulges[i]-expected.Bulges[f]) <= 1e-10;
                        reverse = reverse && Points[i].GetDistanceTo(expected.Points[r]) <= 1e-6
                            && Math.Abs(Bulges[i]+expected.Bulges[(r+n-1)%n]) <= 1e-10;
                    }
                    if (forward || reverse) return true;
                }
                return false;
            }

            internal double Area()
            {
                double area = 0;
                var origin = Points[0];
                for (var i=0; i<Points.Count; i++)
                {
                    var a = Points[i]; var b = Points[(i+1)%Points.Count];
                    area += ((a.X-origin.X)*(b.Y-origin.Y)-(a.Y-origin.Y)*(b.X-origin.X))*.5;
                    var bulge = Bulges[i];
                    if (bulge == 0) continue;
                    var radius = a.GetDistanceTo(b)*(1+bulge*bulge)/(4*Math.Abs(bulge));
                    var sweep = 4*Math.Atan(bulge);
                    area += radius*radius*(sweep-Math.Sin(sweep))*.5;
                }
                return Math.Abs(area);
            }
        }

        private static bool Finite(double value)
        { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

        private static Ring ExpectedRing(Dictionary<string,object> command, int index)
        {
            var result = new Ring();
            if (HatchBoundaryValidator.IsCircular(command))
            {
                var center = CadPlanQuality.ReadPoint(command["center"]);
                var r = CadPlanQuality.Number(command[index==0 ? "radius" : "innerRadius"]);
                var bulge = Math.Tan(Math.PI/8);
                result.Add(new Point2d(center[0]+r,center[1]),bulge);
                result.Add(new Point2d(center[0],center[1]+r),bulge);
                result.Add(new Point2d(center[0]-r,center[1]),bulge);
                result.Add(new Point2d(center[0],center[1]-r),bulge);
                return result;
            }
            var points = index == 0 ? (object[])command["points"] : (object[])((object[])command["holes"])[index-1];
            var bulges = index == 0 && command.ContainsKey("bulges") ? (object[])command["bulges"] : null;
            for (var i = 0; i < points.Length; i++)
            {
                var point = CadPlanQuality.ReadPoint(points[i]);
                result.Add(new Point2d(point[0],point[1]),bulges == null ? 0 : CadPlanQuality.Number(bulges[i]));
            }
            result.Close();
            return result;
        }

        internal static string CheckGeometry(Hatch hatch, Dictionary<string,object> command)
        {
            var count = HatchBoundaryValidator.ExpectedLoops(command);
            if (count != hatch.NumberOfLoops || (count>1 && hatch.HatchStyle != HatchStyle.Normal))
                return "填充的内孔数量或孤岛处理不符。";
            if (Math.Abs(hatch.Elevation)>1e-6 || !hatch.Normal.IsEqualTo(Vector3d.ZAxis))
                return "填充偏离 XY 平面。";
            double net = 0;
            for (var i = 0; i < count; i++)
            {
                var loop = hatch.GetLoopAt(i);
                if (!loop.IsPolyline) return "填充边界编码与计划不符。";
                var ring = new Ring();
                foreach (BulgeVertex v in loop.Polyline) ring.Add(v.Vertex, v.Bulge);
                ring.Close();
                if (!ring.Matches(ExpectedRing(command,i)))
                    return "填充第 " + (i+1) + " 环的坐标或弧段与计划不符。";
                net += (i == 0 ? 1 : -1)*ring.Area();
            }
            var expected = HatchBoundaryValidator.ExpectedArea(command,true);
            if (!Finite(net) || !Finite(expected) || net <= 0 || expected <= 0
                || Math.Abs(net-expected) > Math.Max(.001,expected*.00001))
                return "填充读回净面积不符，期望=" + expected + "，实际=" + net;
            return null;
        }

        internal static double PointDensity(Hatch hatch)
        {
            if (!String.Equals(hatch.PatternName, "DOTS", StringComparison.OrdinalIgnoreCase)
                && !String.Equals(hatch.PatternName, "AR-SAND", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("pointSpacing目前只支持DOTS或AR-SAND纯点图案。");
            var density = 0.0;
            for (var i = 0; i < hatch.NumberOfPatternDefinitions; i++)
            {
                var definition = hatch.GetPatternDefinitionAt(i);
                var dashes = new List<double>();
                foreach (double dash in definition.GetDashes()) dashes.Add(dash);
                density += HatchMaterialPolicy.PointFamilyDensity(definition.Angle,
                    definition.OffsetX, definition.OffsetY, dashes);
            }
            if (density <= 0 || Double.IsInfinity(density) || Double.IsNaN(density))
                throw new InvalidOperationException("无法量测原生点图案密度。");
            return density;
        }
    }
}
