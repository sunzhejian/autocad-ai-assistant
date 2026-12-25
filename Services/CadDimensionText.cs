using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Box = AutoCAD.AI.Assistant.Services.DimensionTextLayout.Box;
using Label = AutoCAD.AI.Assistant.Services.DimensionTextLayout.Label;
using Segment = AutoCAD.AI.Assistant.Services.DimensionTextLayout.Segment;

namespace AutoCAD.AI.Assistant.Services
{
    // Inspect only the current batch, never edit a block definition or another user's entity.
    internal sealed class CadDimensionText
    {
        private readonly List<Label> _labels = new List<Label>();
        private readonly List<Segment> _lines = new List<Segment>();
        private readonly List<string[]> _crossings = new List<string[]>();
        private readonly List<Box> _fills = new List<Box>();
        private readonly Dictionary<Label, Dimension> _targets = new Dictionary<Label, Dimension>();
        private readonly Dictionary<string, Point3d> _positions = new Dictionary<string, Point3d>();
        private readonly List<object> _changes = new List<object>();
        private readonly List<string[]> _remainingPairs = new List<string[]>();
        private Box? _frame;
        private int _before, _after, _skipped;
        private int _crossedBefore;
        internal int CrossedAfter { get; private set; }
        internal int Moved { get { return _changes.Count; } }
        internal int Remaining { get { return _after; } }

        internal object Summary()
        {
            return new { scope = "batch_model_space_dimension_vs_text_bounds", labels = _labels.Count, unavailable = _skipped,
                overlaps_before = _before, overlaps_after = _after, moved = Moved, changes = _changes,
                line_crossed_labels_before = _crossedBefore, line_crossed_labels_after = CrossedAfter,
                line_crossing_pairs_first_16 = _crossings,
                remaining_command_pairs_first_16 = _remainingPairs };
        }

        internal bool Matches(string path, Dimension dimension)
        {
            Point3d target;
            return !_positions.TryGetValue(path, out target) || dimension.TextPosition.DistanceTo(target) <= 1e-5;
        }

        private static Box Bounds(Entity e)
        {
            var ext = e.GeometricExtents;
            var low = ext.MinPoint; var high = ext.MaxPoint;
            return new Box((low.X + high.X) / 2, (low.Y + high.Y) / 2, high.X - low.X, high.Y - low.Y);
        }

        private static void AddStroke(List<Segment> lines, Point3d a, Point3d b, string path = null)
        {
            lines.Add(new Segment(a.X, a.Y, b.X, b.Y, path));
        }

        private static Box? Measure(Transaction tr, Dimension dimension, List<Segment> lines)
        {
            var block = tr.GetObject(dimension.DimBlockId, OpenMode.ForRead) as BlockTableRecord;
            if (block == null) return null;
            Box? result = null;
            foreach (ObjectId id in block)
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e is MText || e is DBText)
                {
                    var b = Bounds(e);
                    if (result.HasValue || !(b.W > 0 && b.H > 0)) return null;
                    result = b;
                }
                var line = e as Line;
                if (lines != null && line != null) AddStroke(lines, line.StartPoint, line.EndPoint);
            }
            return result;
        }

        private static void Anchor(Label label, Dimension d)
        {
            var rotated = d as RotatedDimension;
            var aligned = d as AlignedDimension;
            if (rotated == null && aligned == null) return;
            var a = rotated != null ? rotated.XLine1Point : aligned.XLine1Point;
            var b = rotated != null ? rotated.XLine2Point : aligned.XLine2Point;
            var p = rotated != null ? rotated.DimLinePoint : aligned.DimLinePoint;
            var angle = rotated != null ? rotated.Rotation : Math.Atan2(b.Y - a.Y, b.X - a.X);
            if (Math.Abs(Math.Sin(2*angle)) > 1e-8) return;
            label.Vertical = Math.Abs(Math.Sin(angle)) > .5;
            label.AnchorX = label.Vertical ? p.X : (a.X + b.X) / 2;
            label.AnchorY = label.Vertical ? (a.Y + b.Y) / 2 : p.Y;
            label.Linear = true;
        }

        internal void Arrange(Transaction tr, Dictionary<ObjectId, string> objects,
            Dictionary<string, Dictionary<string, object>> commands, ObjectId modelSpace)
        {
            foreach (var pair in objects)
            {
                if (pair.Key.IsErased || !pair.Key.IsValid) continue;
                var entity = tr.GetObject(pair.Key, OpenMode.ForRead) as Entity;
                if (entity == null || entity.OwnerId != modelSpace) continue;
                var command = commands[pair.Value];
                var d = entity as Dimension;
                if (d != null) d.RecomputeDimensionBlock(true);
                try
                {
                    if (d != null || entity is DBText || entity is MText)
                    {
                        Box? extent = d == null ? (Box?)Bounds(entity) : Measure(tr, d, _lines);
                        if (!extent.HasValue) { _skipped++; continue; }
                        var label = new Label { Path = pair.Value, Bounds = extent.Value, PlainText = d == null };
                        if (d != null && d.Normal.IsEqualTo(Vector3d.ZAxis))
                            Anchor(label, d);
                        label.Movable = label.Linear && !command.ContainsKey("textPosition");
                        _labels.Add(label);
                        if (label.Movable) _targets.Add(label, d);
                    }
                    var line = entity as Line;
                    if (line != null) AddStroke(_lines, line.StartPoint, line.EndPoint, pair.Value);
                    if (entity is Hatch) _fills.Add(Bounds(entity));
                    var polyline = entity as Polyline;
                    if (polyline == null) continue;
                    if (String.Equals(Convert.ToString(command["type"]), "frame", StringComparison.OrdinalIgnoreCase)
                        && entity.Layer == "图框" && !_frame.HasValue) _frame = Bounds(polyline);
                    var count = polyline.NumberOfVertices;
                    for (int i = 0; i < (polyline.Closed ? count : count-1); i++)
                        if (polyline.GetBulgeAt(i) == 0) AddStroke(_lines, polyline.GetPoint3dAt(i), polyline.GetPoint3dAt((i+1)%count), pair.Value);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { _skipped++; }
            }
            _before = DimensionTextLayout.Count(_labels);
            _crossedBefore = DimensionTextLayout.CountCrossings(_labels, _lines);
            if (_before == 0 && _crossedBefore == 0) return;
            // Prefer moving labels already displaced outside their measured span by
            // the native fit rules. Keep labels which already align with their span.
            _labels.Sort(delegate(Label a, Label b) {
                var order = Math.Round(b.Offset,2).CompareTo(Math.Round(a.Offset,2));
                return order != 0 ? order : String.CompareOrdinal(a.Path,b.Path);
            });
            foreach (var label in _labels)
            {
                var slot = DimensionTextLayout.Find(label, _labels, _lines, _fills, _frame);
                if (!slot.HasValue) continue;
                var d = _targets[label];
                if (!d.IsWriteEnabled) d.UpgradeOpen();
                var old = d.TextPosition;
                var next = old + new Vector3d(slot.Value.X-label.Bounds.X, slot.Value.Y-label.Bounds.Y, 0);
                var originalMode = d.Dimtmove;
                var measurement = d.Measurement;
                // Only use a native leader for distant slots. Its landing is not the
                // text center. Measure the real shift and compensate before accepting.
                double height = Math.Min(label.Bounds.W, label.Bounds.H);
                bool leader = Math.Abs(slot.Value.X-label.AnchorX) + Math.Abs(slot.Value.Y-label.AnchorY) > 4.2*height;
                d.Dimtmove = 2;
                Box? updated = null;
                if (leader)
                {
                    d.Dimtmove = 1;
                    d.TextPosition = next;
                    d.RecomputeDimensionBlock(true);
                    var measured = Measure(tr, d, null);
                    if (measured.HasValue)
                    {
                        var landing = next + new Vector3d(slot.Value.X-measured.Value.X, slot.Value.Y-measured.Value.Y, 0);
                        d.TextPosition = landing;
                        d.RecomputeDimensionBlock(true);
                        measured = Measure(tr, d, null);
                        if (measured.HasValue && Math.Abs(measured.Value.X-slot.Value.X) < .1*height
                            && Math.Abs(measured.Value.Y-slot.Value.Y) < .1*height)
                        {
                            next = landing;
                            updated = measured;
                        }
                    }
                }
                if (!updated.HasValue)
                {
                    leader = false;
                    d.Dimtmove = 2;
                    d.TextPosition = next;
                    d.RecomputeDimensionBlock(true);
                    updated = Measure(tr, d, null);
                }
                if (!updated.HasValue || DimensionTextLayout.Collides(label, updated.Value, _labels, 0)
                    || DimensionTextLayout.Crossing(updated.Value, _lines) != null
                    || _fills.Exists(fill => updated.Value.Overlaps(fill, 0))
                    || (_frame.HasValue && !_frame.Value.Contains(updated.Value)))
                {
                    d.Dimtmove = originalMode;
                    d.UsingDefaultTextPosition = true;
                    d.RecomputeDimensionBlock(true);
                    if (d.TextPosition.DistanceTo(old) > 1e-5) throw new InvalidOperationException("未能还原标注文字位置：" + label.Path);
                    continue;
                }
                if (Math.Abs(d.Measurement - measurement) > 1e-6 || d.TextPosition.DistanceTo(next) > 1e-5)
                    throw new InvalidOperationException("标注文字避让校核失败：第 " + label.Path + " 条。");
                label.Bounds = updated.Value;
                _positions.Add(label.Path, next);
                _changes.Add(new { command = label.Path, from_mm = new[] { old.X, old.Y }, to_mm = new[] { next.X, next.Y },
                    text_center_mm = new[] { label.Bounds.X, label.Bounds.Y }, native_leader_mode = leader });
            }
            _after = DimensionTextLayout.Count(_labels, _remainingPairs);
            CrossedAfter = DimensionTextLayout.CountCrossings(_labels, _lines, _crossings);
        }
    }
}
