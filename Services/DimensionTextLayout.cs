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

        internal sealed class Label
        {
            internal string Path;
            internal Box Bounds;
            internal bool Movable, Vertical, PlainText;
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

        // Limit moves to the measured span's neighbourhood. Never trade one label
        // collision for another. Prefer the original side and keep clear of filled areas.
        internal static Box? Find(Label label, List<Label> labels, List<Box> lines, List<Box> fills, Box? frame)
        {
            var b = label.Bounds;
            if (!label.Movable) return null;
            var overlaps = Collides(label, b, labels, 0);
            if (!overlaps && !lines.Exists(line => b.Overlaps(line, -.08 * Math.Min(b.W,b.H)))) return null;
            var vertical = label.Vertical;
            double height = vertical ? b.W : b.H;
            double width = vertical ? b.H : b.W;
            var offset = vertical ? b.X - label.AnchorX : b.Y - label.AnchorY;
            var sign = offset < 0 || (offset == 0 && vertical) ? -1 : 1;
            var pitch = height * 1.4;
            Box? best = null;
            double bestCost = overlaps ? Double.MaxValue : 6;
            for (var row = -1; row < 5; row++)
                foreach (int side in new[] { 1, -1 })
                    foreach (var shift in new[] { 0.0, -.5, .5, -1.0, 1.0, -1.5, 1.5, -2.0, 2.0, -2.5, 2.5 })
                    {
                        // A simple nudge along the existing line can clear an extension
                        // without moving the text to a new lane.
                        if (row < 0 && (side < 0 || Math.Abs(offset) < .6*height || Math.Abs(offset) > 2*height)) continue;
                        var across = row < 0 ? offset : sign * side * (height * (row == 0 ? 1.23 : .87) + pitch * row);
                        var along = shift * Math.Min(width * .6, height * 1.6);
                        var x = label.AnchorX + (vertical ? across : along);
                        var y = label.AnchorY + (vertical ? along : across);
                        var candidate = new Box(x, y, b.W, b.H);
                        var travel = Math.Sqrt((x-b.X)*(x-b.X)+(y-b.Y)*(y-b.Y)) / height;
                        if (!overlaps && travel > 3) continue;
                        var cost = (row < 0 ? .25 : row) + 1.35 * Math.Abs(shift) + (side == 1 ? 0 : 1.4) + .32 * travel;
                        if (cost >= bestCost || (frame.HasValue && !frame.Value.Contains(candidate))
                            || Collides(label, candidate, labels, .27 * height)
                            || fills.Exists(fill => candidate.Overlaps(fill,.12 * height))) continue;
                        // Do not put a dimension on the far side of a filled component.
                        var route = new Box((x+label.AnchorX)/2,(y+label.AnchorY)/2,Math.Abs(x-label.AnchorX),Math.Abs(y-label.AnchorY));
                        if (fills.Exists(fill => route.Overlaps(fill,0) && !fill.Contains(new Box(label.AnchorX,label.AnchorY,0,0)))) cost += 5;
                        foreach (var line in lines)
                        {
                            if (candidate.Overlaps(line, .04 * height)) cost += 4;
                            if (cost >= bestCost) break;
                        }
                        if (cost < bestCost) { best = candidate; bestCost = cost; }
                    }
            return best;
        }
    }
}
