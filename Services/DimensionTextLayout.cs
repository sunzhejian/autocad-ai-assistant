using System;
using System.Collections.Generic;

namespace AutoCAD.AI.Assistant.Services
{
    // All coordinates are in model mm. A locked label can block a slot but can never move.
    internal static class DimensionTextLayout
    {
        internal struct Box
        {
            internal double X, Y, W, H;
            internal Box(double x, double y, double width, double height)
            { X = x; Y = y; W = width; H = height; }

            internal bool Overlaps(Box b, double gap)
            {
                return 2 * Math.Abs(X - b.X) < W + b.W + 2 * gap
                    && 2 * Math.Abs(Y - b.Y) < H + b.H + 2 * gap;
            }

            internal bool Contains(Box b)
            { return 2 * Math.Abs(X-b.X) + b.W <= W && 2 * Math.Abs(Y-b.Y) + b.H <= H; }
        }

        // Separating axes for a finite segment and an axis-aligned text rectangle:
        // world X/Y clip the ends, the segment normal rejects empty diagonal corners.
        internal struct Segment
        {
            private readonly double _x, _y, _dx, _dy, _ax, _ay;
            internal readonly string Path;
            internal Segment(double x1, double y1, double x2, double y2, string path)
            {
                _x = (x1+x2)*.5; _y = (y1+y2)*.5;
                _dx = (x2-x1)*.5; _dy = (y2-y1)*.5;
                _ax = Math.Abs(_dx); _ay = Math.Abs(_dy);
                Path = path;
            }
            internal bool Crosses(Box box, double gap)
            {
                var w = box.W*.5+gap; var h = box.H*.5+gap;
                var x = box.X-_x; var y = box.Y-_y;
                return w > 0 && h > 0 && Math.Abs(x) < w+_ax && Math.Abs(y) < h+_ay
                    && Math.Abs(x*_dy-y*_dx) < w*_ay+h*_ax;
            }
        }

        internal sealed class Label
        {
            internal string Path;
            internal Box Bounds;
            internal bool Movable, Vertical, PlainText, Linear;
            // Measured span midpoint projected onto the dimension line.
            internal double AnchorX, AnchorY;
            internal double Offset
            {
                get { return !Movable ? 0 : Vertical ? Math.Abs(AnchorY-Bounds.Y) / Bounds.W
                    : Math.Abs(AnchorX-Bounds.X) / Bounds.H; }
            }
        }

        internal static int Count(List<Label> labels, List<string[]> examples = null)
        {
            int count = 0;
            for (int i = 0; i < labels.Count; i++)
                for (int j = i + 1; j < labels.Count; j++)
                {
                    if (labels[i].PlainText && labels[j].PlainText) continue;
                    if (!labels[i].Bounds.Overlaps(labels[j].Bounds, 0)) continue;
                    count++;
                    if (examples != null && examples.Count < 16) examples.Add(new[] { labels[i].Path, labels[j].Path });
                }
            return count;
        }

        internal static bool Collides(Label label, Box b, List<Label> labels, double gap)
        {
            foreach (var other in labels)
                if (other != label && b.Overlaps(other.Bounds, gap)) return true;
            return false;
        }

        // Null paths are auxiliary strokes from a dimension block. Use these when
        // ranking slots, but do not flag intentional strokes as model crossings.
        internal static string Crossing(Box box, List<Segment> lines)
        {
            var inset = -.08 * Math.Min(box.W, box.H);
            foreach (var line in lines)
                if (line.Path != null && line.Crosses(box, inset)) return line.Path;
            return null;
        }

        internal static int CountCrossings(List<Label> labels, List<Segment> lines, List<string[]> examples = null)
        {
            var count = 0;
            foreach (var label in labels)
            {
                if (!label.Linear) continue;
                var path = Crossing(label.Bounds, lines);
                if (path == null) continue;
                count++;
                if (examples != null && examples.Count < 16) examples.Add(new[] { label.Path, path });
            }
            return count;
        }

        private static readonly double[] Shifts = { 0, -.5, .5, -1, 1, -1.5, 1.5, -2, 2, -2.5, 2.5 };
        private static readonly int[] Sides = { 1, -1 };

        // Limit moves to the measured span's neighbourhood. Never trade one label
        // collision for another. Prefer the original side and keep clear of filled areas.
        internal static Box? Find(Label label, List<Label> labels, List<Segment> lines, List<Box> fills, Box? frame)
        {
            var b = label.Bounds;
            if (!label.Movable) return null;
            var overlaps = Collides(label, b, labels, 0);
            if (!overlaps && Crossing(b, lines) == null) return null;
            var vertical = label.Vertical;
            double height = vertical ? b.W : b.H;
            double width = vertical ? b.H : b.W;
            var offset = vertical ? b.X - label.AnchorX : b.Y - label.AnchorY;
            var sign = offset < 0 || (offset == 0 && vertical) ? -1 : 1;
            var pitch = height * 1.4;
            Box? best = null;
            double bestCost = overlaps ? Double.MaxValue : 6;
            // Candidate centers lie within 6.5 text heights from the anchor on either
            // axis. Prune distant segments once per conflicting label, not per slot.
            var area = new Box(label.AnchorX, label.AnchorY, b.W+14*height, b.H+14*height);
            var nearby = new List<Segment>();
            foreach (var line in lines) if (line.Crosses(area, 0)) nearby.Add(line);
            for (var row = -2; row < 5; row++)
                foreach (int side in Sides)
                    foreach (var shift in Shifts)
                    {
                        // A simple nudge along the existing line can clear an extension
                        // without moving the text to a new lane.
                        if (row == -2 && (overlaps || side < 0)) continue;
                        if (row == -1 && (side < 0 || Math.Abs(offset) < .6*height || Math.Abs(offset) > 2*height)) continue;
                        var across = row == -2 ? sign * height : row == -1 ? offset
                            : sign * side * (height * (row == 0 ? 1.23 : .87) + pitch * row);
                        var along = shift * Math.Min(width * .6, height * 1.6);
                        var x = label.AnchorX + (vertical ? across : along);
                        var y = label.AnchorY + (vertical ? along : across);
                        var candidate = new Box(x, y, b.W, b.H);
                        var travel = Math.Sqrt((x-b.X)*(x-b.X)+(y-b.Y)*(y-b.Y)) / height;
                        if (!overlaps && travel > 3) continue;
                        var cost = (row < 0 ? .25 : row) + 1.35 * Math.Abs(shift) + (side == 1 ? 0 : 1.4) + .32 * travel;
                        if (cost >= bestCost || (frame.HasValue && !frame.Value.Contains(candidate))
                            || Collides(label, candidate, labels, (overlaps ? .27 : .12) * height)
                            || fills.Exists(fill => candidate.Overlaps(fill,.12 * height))) continue;
                        // Do not put a dimension on the far side of a filled component.
                        var route = new Box((x+label.AnchorX)/2,(y+label.AnchorY)/2,Math.Abs(x-label.AnchorX),Math.Abs(y-label.AnchorY));
                        if (fills.Exists(fill => route.Overlaps(fill,0) && !fill.Contains(new Box(label.AnchorX,label.AnchorY,0,0)))) cost += 5;
                        foreach (var line in nearby)
                        {
                            if (!line.Crosses(candidate, .04 * height)) continue;
                            if (line.Path != null) { cost = Double.MaxValue; break; }
                            cost += 4;
                            if (cost >= bestCost) break;
                        }
                        if (cost < bestCost) { best = candidate; bestCost = cost; }
                    }
            return best;
        }
    }
}
