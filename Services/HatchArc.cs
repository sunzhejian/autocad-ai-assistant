using System;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>Exact minor arc (up to a semicircle). The chord half-plane selects the sweep.</summary>
    internal sealed class HatchArc
    {
        private readonly double[] _a, _b, _center;
        private readonly double _chord, _radius, _sign;
        internal readonly double SegmentArea;
        internal double[] Center { get { return _center; } }

        internal double DistanceTo(double[] point)
        {
            var length = Distance(point, _center);
            if (length == 0) return _radius;
            var x = _center[0] + (point[0] - _center[0]) * _radius / length;
            var y = _center[1] + (point[1] - _center[1]) * _radius / length;
            var cross = (_b[0]-_a[0]) * (y-_a[1]) - (_b[1]-_a[1]) * (x-_a[0]);
            return cross * _sign <= 0 ? Math.Abs(length - _radius)
                : Math.Min(Distance(point, _a), Distance(point, _b));
        }

        internal HatchArc(double[] a, double[] b, double bulge)
        {
            _a = a; _b = b;
            _sign = Math.Sign(bulge);
            _chord = Distance(a, b);
            var offset = (1 - bulge * bulge) / (4 * bulge);
            _center = new[] { (a[0] + b[0]) / 2 - (b[1] - a[1]) * offset,
                              (a[1] + b[1]) / 2 + (b[0] - a[0]) * offset };
            _radius = _chord * (1 + bulge * bulge) / (4 * Math.Abs(bulge));
            var sweep = 4 * Math.Atan(bulge);
            SegmentArea = _radius * _radius * (sweep - Math.Sin(sweep)) / 2;
        }

        private static double Distance(double[] a, double[] b)
        {
            var x = a[0] - b[0]; var y = a[1] - b[1];
            return Math.Sqrt(x * x + y * y);
        }

        internal bool InSegment(double[] p, double cross)
        {
            // Match the +X ray's strict comparison at a virtual chord. Break horizontal ties upwards.
            if (cross == 0) cross = _a[1] != _b[1] ? _a[1] - _b[1] : _b[0] - _a[0];
            return cross * _sign < 0 && Distance(p, _center) < _radius;
        }

        internal bool OnArc(double[] p, double tolerance)
        {
            var cross = (_b[0] - _a[0]) * (p[1] - _a[1]) - (_b[1] - _a[1]) * (p[0] - _a[0]);
            return cross * _sign <= tolerance * _chord && Math.Abs(Distance(p, _center) - _radius) <= tolerance;
        }

        private bool Contact(double[] p, double[] shared, double tolerance)
        {
            return (shared == null || Distance(p, shared) > tolerance) && OnArc(p, tolerance);
        }

        internal bool Intersects(double[] a, double[] b, double[] shared, double tolerance)
        {
            var length = Distance(a, b);
            var x = (b[0] - a[0]) / length; var y = (b[1] - a[1]) / length;
            var along = (_center[0] - a[0]) * x + (_center[1] - a[1]) * y;
            var gap = Math.Abs((_center[0] - a[0]) * y - (_center[1] - a[1]) * x);
            if (gap > _radius + tolerance) return false;
            // A known endpoint is one root. Reflection across the perpendicular gives
            // the other without spurious pairs of roots at a tangent junction.
            if (shared != null)
            {
                var other = 2 * along - (shared == a ? 0 : length);
                return OnLine(a, x, y, other, length, shared, tolerance);
            }
            var delta = Math.Sqrt(Math.Max(0, (_radius - gap) * (_radius + gap)));
            return OnLine(a, x, y, along - delta, length, null, tolerance)
                || OnLine(a, x, y, along + delta, length, null, tolerance);
        }

        private bool OnLine(double[] a, double x, double y, double t, double length, double[] shared, double tolerance)
        {
            return t >= -tolerance && t <= length + tolerance
                && Contact(new[] { a[0] + t * x, a[1] + t * y }, shared, tolerance);
        }

        internal bool Intersects(HatchArc other, double[] shared, double tolerance)
        {
            var d = Distance(_center, other._center);
            var r = other._radius;
            if (d > _radius + r + tolerance || d < Math.Abs(_radius - r) - tolerance) return false;
            if (d <= tolerance)
                return Contact(other._a, shared, tolerance) || Contact(other._b, shared, tolerance)
                    || other.Contact(_a, shared, tolerance) || other.Contact(_b, shared, tolerance);
            var x = (other._center[0] - _center[0]) / d;
            var y = (other._center[1] - _center[1]) / d;
            var along = (d + (_radius - r) * (_radius + r) / d) / 2;
            var mx = _center[0] + x * along; var my = _center[1] + y * along;
            if (shared != null)
            {
                var point = new[] { 2 * mx - shared[0], 2 * my - shared[1] };
                return Contact(point, shared, tolerance) && other.OnArc(point, tolerance);
            }
            var half = Math.Sqrt(Math.Max(0, (_radius - along) * (_radius + along)));
            var left = new[] { mx - y * half, my + x * half };
            var right = new[] { mx + y * half, my - x * half };
            return (OnArc(left, tolerance) && other.OnArc(left, tolerance))
                || (OnArc(right, tolerance) && other.OnArc(right, tolerance));
        }
    }
}
