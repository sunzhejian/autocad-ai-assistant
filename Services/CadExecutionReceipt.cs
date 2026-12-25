using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutoCAD.AI.Assistant.Services
{
    internal sealed class CadExecutionReceipt : IDisposable
    {
        private readonly Database _database;
        [ThreadStatic] private static CadExecutionReceipt _active;
        private readonly CadExecutionReceipt _previous;
        private readonly Dictionary<ObjectId, string> _objects = new Dictionary<ObjectId, string>();
        private readonly Dictionary<string, Dictionary<string, object>> _commands = new Dictionary<string, Dictionary<string, object>>();
        // Scope ends with a dot, IDs may contain dots, so use a separate dictionary per scope.
        private readonly Dictionary<string, Dictionary<string,string>> _idsByScope = new Dictionary<string, Dictionary<string,string>>();
        private readonly Dictionary<string,List<ObjectId>> _targetObjects = new Dictionary<string,List<ObjectId>>();
        private int _definitionsChecked;
        private int _hatchBoundariesChecked;
        private double _maxDefinitionError;
        private readonly List<ObjectId> _roundCandidates = new List<ObjectId>();
        private readonly List<string> _unmatchedRadialPaths = new List<string>();
        internal IList<string> UnmatchedRadialPaths { get { return _unmatchedRadialPaths; } }
        private readonly List<object> _records = new List<object>();
        private string _current;
        private List<string> _readbackMismatches = new List<string>();
        private int _readbackCompared;
        private int _readbackSkipped;
        private bool _readbackDone;
        private bool _nativeChecksPassed = true;
        private string _executionState = "committed";
        private string _errorStage = "";
        private string _errorCode = "";
        private string _errorPath = "";
        public int Dimensions { get; private set; }
        public int Hatches { get; private set; }
        public int ObjectCount { get { return _records.Count; } }
        public Extents3d? ModelBounds { get; private set; }
        internal CadDimensionText Layout { get; private set; }
        internal bool HasModelDimensions { get; private set; }
        internal void ArrangeDimensionText(Transaction transaction, ObjectId modelSpace)
        {
            Layout = new CadDimensionText();
            Layout.Arrange(transaction, _objects, _commands, modelSpace);
        }
        /// <summary>借鉴 OpenCADStudio：多给的字段要报告而不是丢弃，仅警告不阻断。</summary>
        public List<string> UnconsumedFields { get; set; }
        public CadExecutionReceipt(Database database) { _database = database; _previous = _active; _active = this; }
        public void Begin(string path, Dictionary<string, object> command)
        {
            _current = path;
            _commands[path] = command;
            object raw;
            if (!command.TryGetValue("id", out raw)) return;
            var id = CadGeometryReferences.Id(raw);
            if (id == null) return;
            var scope = Scope(path);
            Dictionary<string,string> targets;
            if (!_idsByScope.TryGetValue(scope, out targets))
                _idsByScope.Add(scope, targets = new Dictionary<string,string>(StringComparer.Ordinal));
            targets[id] = targets.ContainsKey(id) ? null : path;
            _targetObjects[path] = new List<ObjectId>();
        }
        internal static void Record(Entity entity)
        {
            var receipt = _active;
            if (receipt != null && receipt._current != null && entity.Database == receipt._database)
            {
                receipt._objects[entity.ObjectId] = receipt._current;
                if (entity is Dimension && !receipt._current.Contains(".")) receipt.HasModelDimensions = true;
                List<ObjectId> targets;
                if (receipt._targetObjects.TryGetValue(receipt._current, out targets)) targets.Add(entity.ObjectId);
                if (entity is Circle || entity is Arc ||
                    (entity is Polyline && receipt._commands[receipt._current].ContainsKey("bulges")))
                    receipt._roundCandidates.Add(entity.ObjectId);
            }
        }
        public void Inspect(Transaction transaction)
        {
            var checkedPaths = new HashSet<string>();
            var spaces = new Dictionary<ObjectId,string>();
            // Snapshot: RecomputeDimensionBlock may append internal objects.
            foreach (var pair in new List<KeyValuePair<ObjectId, string>>(_objects))
            {
                if (pair.Key.IsErased || !pair.Key.IsValid) continue;
                var entity = transaction.GetObject(pair.Key, OpenMode.ForRead) as Entity;
                if (entity == null) continue;
                try
                {
                    string ownerName;
                    var ownerId = entity.OwnerId;
                    if (!spaces.TryGetValue(ownerId, out ownerName))
                    {
                        var owner = transaction.GetObject(ownerId, OpenMode.ForRead) as BlockTableRecord;
                        ownerName = owner == null || owner.IsAnonymous ? null : owner.Name;
                        spaces.Add(ownerId, ownerName);
                    }
                    if (ownerName == null) continue;
                    var isModel = String.Equals(ownerName, BlockTableRecord.ModelSpace, StringComparison.OrdinalIgnoreCase);
                    var record = new Dictionary<string, object> {
                        { "command", pair.Value }, { "handle", entity.Handle.ToString() }, { "type", entity.GetType().Name },
                        { "layer", entity.Layer }, { "space", ownerName }
                    };
                    var command = _commands[pair.Value];
                    if (command.ContainsKey("id")) record["geometry_id"] = CadGeometryReferences.Id(command["id"]);
                    if (command.ContainsKey("dashLength") && (entity is Line || entity is Polyline))
                    {
                        string name;
                        var basis = CadNativeLinetype.LongestBaseDash(transaction, entity, out name);
                        var actualDash = basis * entity.LinetypeScale * _database.Ltscale;
                        var expectedDash = CadPlanQuality.Number(command["dashLength"]);
                        if (Double.IsNaN(actualDash) || Double.IsInfinity(actualDash) || Math.Abs(actualDash - expectedDash) > Math.Max(1e-6, expectedDash * 1e-8))
                            throw new InvalidOperationException("原生线型最长实段与dashLength不一致，可能在创建图元后又修改了全局线型比例。");
                        record["linetype"] = name; record["linetype_base_long_dash_mm"] = basis;
                        record["linetype_entity_scale"] = entity.LinetypeScale; record["linetype_global_scale"] = _database.Ltscale;
                        record["long_dash_mm"] = actualDash; record["expected_long_dash_mm"] = expectedDash;
                    }
                    var dimension = entity as Dimension;
                    if (dimension != null)
                    {
                        if (Layout == null || !isModel)
                            dimension.RecomputeDimensionBlock(true);
                        var actual = dimension.Measurement;
                        if (dimension is Point3AngularDimension)
                        {
                            record["native_measurement_radians"] = actual;
                            actual *= 180 / Math.PI; record["measurement_unit"] = "deg";
                        }
                        if (Double.IsNaN(actual) || Double.IsInfinity(actual) || actual <= 0)
                            throw new InvalidOperationException("原生标注测量失败：第 " + pair.Value + " 条。");
                        record["measurement"] = actual; record["unit_factor"] = dimension.Dimlfac;
                        record["text"] = dimension.DimensionText;
                        record["dimension_scale"] = dimension.Dimscale;
                        if (command.ContainsKey("textPosition"))
                        {
                            var target = CadPlanQuality.ReadPoint(command["textPosition"]);
                            var textPosition = dimension.TextPosition;
                            if (textPosition.DistanceTo(new Point3d(target[0], target[1], 0)) > 1e-5)
                                throw new InvalidOperationException("原生标注文字位置偏移：第 " + pair.Value + " 条。");
                            record["text_position_mm"] = new[] { textPosition.X, textPosition.Y };
                        }
                        if (command.ContainsKey("reference"))
                            InspectReference(transaction, dimension, pair.Value, command, record);
                        else if (dimension is RadialDimension || dimension is DiametricDimension)
                            CheckUnreferencedRound(transaction, dimension, pair.Value, record);
                        var sizes = command.ContainsKey("_modelDimensionSizes") ? command["_modelDimensionSizes"] as Dictionary<string, double> : null;
                        if (sizes != null)
                        {
                            var paper = new Dictionary<string, double>();
                            var model = new Dictionary<string, double>();
                            foreach (var expectedSize in sizes)
                            {
                                var value = DimensionLength(dimension, expectedSize.Key);
                                paper[expectedSize.Key] = value;
                                var actualSize = value * dimension.Dimscale;
                                model[expectedSize.Key] = actualSize;
                                if (Double.IsNaN(actualSize) || Double.IsInfinity(actualSize)
                                    || Math.Abs(actualSize - expectedSize.Value) > Math.Max(1e-8, Math.Abs(expectedSize.Value) * 1e-8))
                                    throw new InvalidOperationException("原生标注格式长度重复缩放或不一致：" + expectedSize.Key);
                            }
                            record["dimension_lengths_paper_mm"] = paper;
                            record["dimension_lengths_model_mm"] = model;
                        }
                        if (command.ContainsKey("value"))
                        {
                            var expected = CadPlanQuality.Number(command["value"]);
                            record["expected"] = expected;
                            if (Math.Abs(actual - expected) > Math.Max(.01, expected * .00001))
                                throw new InvalidOperationException("原生标注与计划读数不一致：第 " + pair.Value + " 条，实际=" + actual + "，计划=" + expected);
                        }
                        Dimensions++; checkedPaths.Add(pair.Value);
                    }
                    var hatch = entity as Hatch;
                    if (hatch != null)
                    {
                        var expectedArea = HatchBoundaryValidator.ExpectedArea(command, true);
                        var actualArea = hatch.Area;
                        if (expectedArea <= 0 || Double.IsNaN(actualArea) || Double.IsInfinity(actualArea)
                            || Math.Abs(actualArea - expectedArea) > Math.Max(.001, expectedArea * .00001)
                            || hatch.NumberOfLoops != HatchBoundaryValidator.ExpectedLoops(command))
                            throw new InvalidOperationException("原生填充面积或内孔与计划不一致：第 " + pair.Value + " 条。");
                        record["area_mm2"] = actualArea; record["expected_area_mm2"] = expectedArea;
                        record["loops"] = hatch.NumberOfLoops; record["pattern"] = hatch.PatternName;
                        record["pattern_scale"] = hatch.PatternScale;
                        if (command.ContainsKey("pointSpacing"))
                        {
                            var density = CadNativeHatch.PointDensity(hatch);
                            var spacing = 1 / Math.Sqrt(density);
                            var expectedSpacing = CadPlanQuality.Number(command["pointSpacing"]);
                            if (Math.Abs(spacing - expectedSpacing) > Math.Max(1e-8, expectedSpacing * 1e-8))
                                throw new InvalidOperationException("原生点填充面积等效点距与计划不一致。");
                            record["point_density_per_mm2"] = density;
                            record["point_spacing_mm"] = spacing;
                            record["expected_point_spacing_mm"] = expectedSpacing;
                            record["estimated_pattern_points"] = actualArea * density;
                            record["point_density_scope"] = "infinite_pattern_symbol_rate_not_clipped_count";
                        }
                        Hatches++; checkedPaths.Add(pair.Value);
                    }
                    _records.Add(record);
                    if (isModel)
                    {
                        try
                        {
                            var box = entity.GeometricExtents;
                            record["bounds_min_mm"] = new[] { box.MinPoint.X, box.MinPoint.Y, box.MinPoint.Z };
                            record["bounds_max_mm"] = new[] { box.MaxPoint.X, box.MaxPoint.Y, box.MaxPoint.Z };
                            if (ModelBounds.HasValue) { var combined = ModelBounds.Value; combined.AddExtents(box); ModelBounds = combined; }
                            else ModelBounds = box;
                        }
                        catch { record["bounds_available"] = false; }
                    }
                }
                catch (Exception ex) { throw new InvalidOperationException("原生校核第 " + pair.Value + " 条（" + entity.GetType().Name + "）：" + ex.Message, ex); }
            }
            foreach (var pair in _commands)
            {
                var type = Convert.ToString(pair.Value["type"]).ToLowerInvariant();
                if ((type.StartsWith("dim", StringComparison.Ordinal) || type == "hatch") && !checkedPaths.Contains(pair.Key))
                    throw new InvalidOperationException("原生结果缺少标注或填充：第 " + pair.Key + " 条。");
            }
        }

        private static string Scope(string path)
        {
            var dot = path.LastIndexOf('.');
            return dot < 0 ? "" : path.Substring(0, dot + 1);
        }

        // 读回比对：事务提交后重新打开本批图元，与计划推导的期望几何逐条比对。
        // 只比对模型空间顶层图元；块定义/匿名块内图元与不支持类型按路径计入 skipped。
        public List<string> Readback(Transaction transaction)
        {
            var mismatches = new List<string>();
            var modelSpace = SymbolUtilityServices.GetBlockModelSpaceId(_database);
            var statusByPath = new Dictionary<string, string>(StringComparer.Ordinal);
            var byPath = new Dictionary<string, List<Entity>>();
            foreach (var pair in _objects)
            {
                if (pair.Key.IsErased || !pair.Key.IsValid) continue;
                var entity = transaction.GetObject(pair.Key, OpenMode.ForRead) as Entity;
                if (entity == null) continue;
                List<Entity> group;
                if (!byPath.TryGetValue(pair.Value, out group)) { group = new List<Entity>(); byPath[pair.Value] = group; }
                group.Add(entity);
            }
            // Handle 递增即创建顺序，保证 line 的多段与计划 segments 一一对应。
            foreach (var group in byPath.Values)
                if (group.Count > 1) group.Sort((left, right) => left.Handle.Value.CompareTo(right.Handle.Value));
            foreach (var pair in _commands)
            {
                var path = pair.Key;
                var command = pair.Value;
                var type = Convert.ToString(command["type"]).Trim().ToLowerInvariant();
                List<Entity> recorded;
                byPath.TryGetValue(path, out recorded);
                var topLevel = new List<Entity>();
                if (recorded != null)
                    foreach (var entity in recorded)
                        if (entity.OwnerId == modelSpace) topLevel.Add(entity);
                var issues = new List<string>();
                var expected = CadReadbackCheck.ExpectedGeometry(command);
                // 块定义/匿名块内图元不属于读回范围（块内标注/填充已由原生校核覆盖），计入 skipped。
                var blockLocal = recorded != null && recorded.Count > 0 && topLevel.Count == 0;
                var compared = !blockLocal && (expected != null || type.StartsWith("dim", StringComparison.Ordinal) || type == "hatch");
                if (compared && expected != null)
                {
                    if (type == "line")
                    {
                        var actualSegments = new object[topLevel.Count];
                        for (var i = 0; i < topLevel.Count; i++)
                        {
                            var line = topLevel[i] as Line;
                            actualSegments[i] = line == null ? null : new double[] {
                                line.StartPoint.X, line.StartPoint.Y, line.EndPoint.X, line.EndPoint.Y };
                        }
                        issues.AddRange(CadReadbackCheck.Compare(expected,
                            new Dictionary<string, object> { { "segments", actualSegments } }));
                    }
                    else
                    {
                        if (topLevel.Count != 1)
                            issues.Add("图元数量不一致：期望 1，实际 " + topLevel.Count);
                        else
                        {
                            var actual = ActualGeometry(type, topLevel[0]);
                            if (actual == null)
                                issues.Add("图元类型不符：期望 " + ExpectedEntityName(type) + "，实际 " + topLevel[0].GetType().Name);
                            else
                                issues.AddRange(CadReadbackCheck.Compare(expected, actual));
                        }
                    }
                }
                else if (compared && type.StartsWith("dim", StringComparison.Ordinal))
                {
                    if (topLevel.Count == 0) issues.Add("缺少可核对的标注图元");
                    foreach (var entity in topLevel)
                    {
                        var dimension = entity as Dimension;
                        if (dimension == null) { issues.Add("图元类型不符：期望 Dimension，实际 " + entity.GetType().Name); continue; }
                        if (type != "dimangular")
                        {
                            var drift = DefinitionError(type, dimension, command);
                            if (Double.IsNaN(drift) || Double.IsInfinity(drift) || drift > .001)
                                issues.Add("标注定义点或尺寸线偏离计划，允许误差 0.001 mm。");
                            else
                            {
                                _definitionsChecked++;
                                _maxDefinitionError = Math.Max(_maxDefinitionError, drift);
                            }
                        }
                        if (Layout != null && !Layout.Matches(path, dimension)) issues.Add("提交后自动避让位置不一致。");
                        if (command.ContainsKey("textPosition"))
                        {
                            var target = CadPlanQuality.ReadPoint(command["textPosition"]);
                            if (dimension.TextPosition.DistanceTo(new Point3d(target[0], target[1], 0)) > 1e-5)
                                issues.Add("提交后标注文字位置与 textPosition 不一致。");
                        }
                        if (command.ContainsKey("value"))
                        {
                            var actual = dimension.Measurement;
                            if (dimension is Point3AngularDimension) actual *= 180 / Math.PI;
                            var expectedValue = CadPlanQuality.Number(command["value"]);
                            if (Double.IsNaN(actual) || Double.IsInfinity(actual)
                                || Math.Abs(actual - expectedValue) > Math.Max(.01, expectedValue * .00001))
                                issues.Add("标注读数不一致：期望=" + expectedValue + "，实际=" + actual);
                        }
                    }
                }
                else if (compared && type == "hatch")
                {
                    if (topLevel.Count == 0) issues.Add("缺少可核对的填充图元");
                    foreach (var entity in topLevel)
                    {
                        var hatch = entity as Hatch;
                        if (hatch == null) { issues.Add("图元类型不符：期望 Hatch，实际 " + entity.GetType().Name); continue; }
                        var error = CadNativeHatch.CheckGeometry(hatch,command);
                        if (error != null) issues.Add(error);
                        else _hatchBoundariesChecked++;
                    }
                }
                if (compared)
                {
                    var expectedLayer = CadReadbackCheck.ExpectedLayer(command);
                    foreach (var entity in topLevel)
                        if (!String.Equals(entity.Layer, expectedLayer, StringComparison.OrdinalIgnoreCase))
                            issues.Add("图层不一致：期望 " + expectedLayer + "，实际 " + entity.Layer);
                    _readbackCompared++;
                }
                else _readbackSkipped++;
                foreach (var issue in issues) mismatches.Add("第 " + path + " 条：" + issue);
                statusByPath[path] = !compared ? "skipped" : issues.Count == 0 ? "passed" : "mismatch";
            }
            foreach (Dictionary<string, object> record in _records)
            {
                string status;
                if (statusByPath.TryGetValue((string)record["command"], out status)) record["readback"] = status;
            }
            _readbackMismatches = mismatches;
            _readbackDone = true;
            return mismatches;
        }

        // 补偿撤销：仅擦除本批新增的模型空间顶层图元；块定义、图层等设置不在此处回退。
        public void EraseCreated(Transaction transaction)
        {
            foreach (var pair in _objects)
            {
                if (pair.Key.IsErased || !pair.Key.IsValid) continue;
                var entity = transaction.GetObject(pair.Key, OpenMode.ForRead) as Entity;
                if (entity == null) continue;
                var owner = transaction.GetObject(entity.OwnerId, OpenMode.ForRead) as BlockTableRecord;
                if (owner == null || owner.IsAnonymous
                    || !String.Equals(owner.Name, BlockTableRecord.ModelSpace, StringComparison.OrdinalIgnoreCase)) continue;
                entity.UpgradeOpen();
                entity.Erase(true);
            }
        }

        private static Dictionary<string, object> ActualGeometry(string type, Entity entity)
        {
            switch (type)
            {
                case "polyline":
                case "rect":
                case "rectangle":
                case "ngon":
                case "polygon":
                case "donut":
                {
                    var polyline = entity as Polyline;
                    if (polyline == null) return null;
                    var count = polyline.NumberOfVertices;
                    var vertices = new object[count];
                    var bulges = new object[count];
                    var widths = new object[count];
                    for (var i = 0; i < count; i++)
                    {
                        var point = polyline.GetPoint3dAt(i);
                        vertices[i] = new[] { point.X, point.Y };
                        bulges[i] = polyline.GetBulgeAt(i);
                        widths[i] = polyline.GetStartWidthAt(i);
                    }
                    return new Dictionary<string, object> {
                        { "vertices", vertices }, { "closed", polyline.Closed }, { "bulges", bulges }, { "widths", widths } };
                }
                case "circle":
                {
                    var circle = entity as Circle;
                    if (circle == null) return null;
                    return new Dictionary<string, object> {
                        { "center", new[] { circle.Center.X, circle.Center.Y } }, { "radius", circle.Radius } };
                }
                case "ellipse":
                {
                    var ellipse = entity as Ellipse;
                    if (ellipse == null) return null;
                    return new Dictionary<string, object> {
                        { "center", new[] { ellipse.Center.X, ellipse.Center.Y } },
                        { "major_axis", new[] { ellipse.MajorAxis.X, ellipse.MajorAxis.Y } },
                        { "ratio", ellipse.RadiusRatio },
                        { "start_deg", ellipse.StartParam * 180 / Math.PI },
                        { "sweep", (ellipse.EndParam - ellipse.StartParam) * 180 / Math.PI } };
                }
                case "arc":
                {
                    var arc = entity as Arc;
                    if (arc == null) return null;
                    return new Dictionary<string, object> {
                        { "center", new[] { arc.Center.X, arc.Center.Y } }, { "radius", arc.Radius },
                        { "start_deg", arc.StartAngle * 180 / Math.PI }, { "end_deg", arc.EndAngle * 180 / Math.PI } };
                }
                case "text":
                {
                    var text = entity as DBText;
                    if (text == null) return null;
                    return new Dictionary<string, object> {
                        { "content", text.TextString },
                        { "position", new[] { text.Position.X, text.Position.Y } },
                        { "height", text.Height }, { "rotation_deg", text.Rotation * 180 / Math.PI } };
                }
                case "mtext":
                {
                    var text = entity as MText;
                    if (text == null) return null;
                    return new Dictionary<string, object> {
                        { "content", text.Contents },
                        { "position", new[] { text.Location.X, text.Location.Y } },
                        { "height", text.TextHeight }, { "width", text.Width },
                        { "rotation_deg", text.Rotation * 180 / Math.PI } };
                }
                case "point":
                {
                    var point = entity as DBPoint;
                    if (point == null) return null;
                    return new Dictionary<string, object> {
                        { "position", new[] { point.Position.X, point.Position.Y, point.Position.Z } } };
                }
                default:
                    return null;
            }
        }

        private static string ExpectedEntityName(string type)
        {
            switch (type)
            {
                case "circle": return "Circle";
                case "ellipse": return "Ellipse";
                case "arc": return "Arc";
                case "text": return "DBText";
                case "mtext": return "MText";
                case "point": return "DBPoint";
                default: return "Polyline";
            }
        }

        private static Point3d PlanPoint(object value)
        {
            var p = CadPlanQuality.ReadPoint(value);
            return new Point3d(p[0], p[1], 0);
        }

        // Same-length dimensions can be attached to completely different objects.
        // AutoCAD slides a dimension line's control point along the line, so only
        // compare its orthogonal offset. The two extension origins must match in XY.
        private static double DefinitionError(string type, Dimension dimension, Dictionary<string, object> command)
        {
            if (type == "dimradius" || type == "dimdiameter")
            {
                var center = PlanPoint(command["center"]); var point = PlanPoint(command["point"]);
                var radial = dimension as RadialDimension;
                if (type == "dimradius" && radial != null)
                    return Math.Max(center.DistanceTo(radial.Center), point.DistanceTo(radial.ChordPoint));
                var diameter = dimension as DiametricDimension;
                if (type != "dimdiameter" || diameter == null) return Double.PositiveInfinity;
                var opposite = center - (point-center);
                var first = diameter.ChordPoint; var second = diameter.FarChordPoint;
                return Math.Min(Math.Max(point.DistanceTo(first), opposite.DistanceTo(second)),
                    Math.Max(point.DistanceTo(second), opposite.DistanceTo(first)));
            }
            var p1 = PlanPoint(command["p1"]); var p2 = PlanPoint(command["p2"]);
            var position = PlanPoint(command["position"]);
            Point3d a, b, line;
            double angle;
            var aligned = dimension as AlignedDimension;
            var rotated = dimension as RotatedDimension;
            if (type == "dimaligned" && aligned != null)
            {
                a = aligned.XLine1Point; b = aligned.XLine2Point; line = aligned.DimLinePoint;
                angle = Math.Atan2(p2.Y-p1.Y, p2.X-p1.X);
            }
            else if ((type == "dimlinear" || type == "dim") && rotated != null)
            {
                a = rotated.XLine1Point; b = rotated.XLine2Point; line = rotated.DimLinePoint;
                angle = command.ContainsKey("rotation") ? CadPlanQuality.Number(command["rotation"])*Math.PI/180 : 0;
                if (Math.Abs(Math.Sin(rotated.Rotation-angle)) > 1e-8) return Double.PositiveInfinity;
            }
            else return Double.PositiveInfinity;
            var offset = Math.Abs((line.Y-position.Y)*Math.Cos(angle) - (line.X-position.X)*Math.Sin(angle));
            return Math.Max(Math.Max(a.DistanceTo(p1), b.DistanceTo(p2)), offset);
        }

        private void InspectReference(Transaction transaction, Dimension dimension, string path,
            Dictionary<string, object> command, Dictionary<string, object> record)
        {
            var reference = CadGeometryReferences.Id(command["reference"]);
            string targetPath;
            Dictionary<string,string> targets;
            if (reference == null || !_idsByScope.TryGetValue(Scope(path), out targets)
                || !targets.TryGetValue(reference, out targetPath))
                throw new InvalidOperationException("原生结果找不到同一作用域的引用几何：" + reference);
            if (targetPath == null) throw new InvalidOperationException("原生引用的几何id重复：" + reference);
            var tolerance = CadGeometryReferences.NativeTolerance(_commands[targetPath]);
            var rotated = dimension as RotatedDimension;
            var aligned = dimension as AlignedDimension;
            var radius = dimension as RadialDimension;
            var diameter = dimension as DiametricDimension;
            Point3d? center = null;
            Point3d[] endpoints;
            if (rotated != null) endpoints = new[] { rotated.XLine1Point, rotated.XLine2Point };
            else if (aligned != null) endpoints = new[] { aligned.XLine1Point, aligned.XLine2Point };
            else if (radius != null)
            {
                center = radius.Center;
                endpoints = new[] { radius.ChordPoint };
            }
            else if (diameter != null)
            {
                endpoints = new[] { diameter.ChordPoint, diameter.FarChordPoint };
                center = endpoints[0] + (endpoints[1] - endpoints[0]) / 2;
            }
            else throw new InvalidOperationException("原生标注类型不支持几何引用。");
            var curves = new List<Curve>();
            var handles = new List<string>();
            foreach (var target in _targetObjects[targetPath])
            {
                if (target.IsErased || !target.IsValid) continue;
                var curve = transaction.GetObject(target, OpenMode.ForRead) as Curve;
                if (curve == null || curve.OwnerId != dimension.OwnerId) continue;
                // Supported references are actual simple curves, never dimension blocks
                // or generated hatch ornaments that happen to pass through the points.
                if (!(curve is Line) && !(curve is Polyline) && !(curve is Circle) && !(curve is Arc)) continue;
                if (center.HasValue)
                {
                    if (diameter != null && !(curve is Circle)) continue;
                    if (!MatchesArc(curve, center.Value, endpoints[0], tolerance)) continue;
                    record["reference_center_mm"] = new[] { center.Value.X, center.Value.Y };
                }
                curves.Add(curve); handles.Add(curve.Handle.ToString());
            }
            if (curves.Count == 0) throw new InvalidOperationException("原生引用目标未生成同一空间中的可核对曲线：" + reference);
            var distances = new List<double>();
            foreach (var point in endpoints)
            {
                var distance = Double.MaxValue;
                foreach (var curve in curves)
                    distance = Math.Min(distance, point.DistanceTo(curve.GetClosestPointTo(point, false)));
                if (Double.IsNaN(distance) || Double.IsInfinity(distance) || distance > tolerance)
                    throw new InvalidOperationException("原生标注端点不在引用几何 '" + reference + "' 上，距离mm=" + distance);
                distances.Add(distance);
            }
            record["geometry_reference"] = reference;
            record["reference_command"] = targetPath;
            record["reference_handles"] = handles;
            record["reference_endpoint_distances_mm"] = distances;
            record["reference_tolerance_mm"] = tolerance;
            record["reference_checked_at_execution"] = true;
            record["persistent_association_created"] = false;
        }

        // An undeclared reference has advisory evidence only. Never invent a target,
        // silently attach it, or change the geometry to fit a stated measurement.
        private void CheckUnreferencedRound(Transaction tr, Dimension dimension, string path, Dictionary<string, object> record)
        {
            var radius = dimension as RadialDimension;
            var diameter = dimension as DiametricDimension;
            var point = radius != null ? radius.ChordPoint : diameter.ChordPoint;
            var center = radius != null ? radius.Center : point + (diameter.FarChordPoint - point) / 2;
            const double tolerance = .001;
            foreach (var id in _roundCandidates)
            {
                if (!id.IsValid || id.IsErased) continue;
                var curve = tr.GetObject(id, OpenMode.ForRead) as Curve;
                if (curve == null || curve.OwnerId != dimension.OwnerId || (diameter != null && !(curve is Circle))) continue;
                if (!MatchesArc(curve, center, point, tolerance)) continue;
                if (point.DistanceTo(curve.GetClosestPointTo(point, false)) > tolerance) continue;
                if (diameter != null && diameter.FarChordPoint.DistanceTo(curve.GetClosestPointTo(diameter.FarChordPoint, false)) > tolerance) continue;
                record["round_outline_candidate"] = true;
                return;
            }
            record["round_outline_candidate"] = false;
            _unmatchedRadialPaths.Add(path);
        }

        private static bool MatchesArc(Curve curve, Point3d center, Point3d point, double tolerance)
        {
            var circle = curve as Circle;
            if (circle != null) return center.DistanceTo(circle.Center) <= tolerance;
            var arc = curve as Arc;
            if (arc != null) return center.DistanceTo(arc.Center) <= tolerance;
            var path = curve as Polyline;
            if (path == null) return false;
            var segments = path.Closed ? path.NumberOfVertices : path.NumberOfVertices - 1;
            for (var i = 0; i < segments; i++)
            {
                if (path.GetSegmentType(i) != SegmentType.Arc) continue;
                using (var part = path.GetArcSegmentAt(i))
                    if (center.DistanceTo(part.Center) <= tolerance && part.IsOn(point, new Tolerance(1e-10, tolerance))) return true;
            }
            return false;
        }
        private static double DimensionLength(Dimension dimension, string name)
        {
            switch(name)
            {
                case "DIMTXT": return dimension.Dimtxt;
                case "DIMASZ": return dimension.Dimasz;
                case "DIMTSZ": return dimension.Dimtsz;
                case "DIMEXO": return dimension.Dimexo;
                case "DIMEXE": return dimension.Dimexe;
                case "DIMGAP": return dimension.Dimgap;
                default: throw new InvalidOperationException("未知标注长度变量：" + name);
            }
        }
        /// <summary>借鉴 OpenCADStudio（仅思想）：记录失败阶段/错误码/路径与执行状态；读回失败时原生校核本身已通过。</summary>
        public void MarkFailure(string stage, string code, string path, string state)
        {
            _errorStage = stage; _errorCode = code; _errorPath = path ?? "";
            _executionState = state;
            _nativeChecksPassed = stage == "readback";
        }
        public string Save(string plan, string name)
        {
            try
            {
                Directory.CreateDirectory(Path.Combine(DiagnosticsLog.Folder, "receipts"));
                var path = Path.Combine(DiagnosticsLog.Folder, "receipts", "receipt_" + Guid.NewGuid().ToString("N") + ".json");
                string hash;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(plan))).Replace("-", "").ToLowerInvariant();
                File.WriteAllText(path, new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Serialize(new {
                    schema = 1, utc = DateTime.UtcNow.ToString("o"), drawing = Path.GetFileName(name), plan_sha256 = hash,
                    native_checks_passed = _nativeChecksPassed, source_accuracy_verified = false,
                    execution_state = _executionState, error_stage = _errorStage, error_code = _errorCode, error_path = _errorPath,
                    retryable = _executionState != "committed",
                    precheck_scope = new { guarantees = CadPlanError.PrecheckGuarantees(), runtime_only = CadPlanError.PrecheckRuntimeOnly() },
                    readback_checks_passed = _readbackDone && _readbackMismatches.Count == 0,
                    readback_scope = "post_commit_entity_reread_vs_plan",
                    readback_compared = _readbackCompared, readback_skipped = _readbackSkipped,
                    readback_mismatches = _readbackMismatches,
                    dimension_definitions_checked = _definitionsChecked,
                    hatch_boundaries_checked = _hatchBoundariesChecked,
                    max_verified_definition_error_mm = _definitionsChecked == 0 ? (double?)null : _maxDefinitionError,
                    dimension_text_layout = Layout == null ? null : Layout.Summary(),
                    unmatched_radial_paths = _unmatchedRadialPaths,
                    unconsumed_fields = UnconsumedFields ?? new List<string>(),
                    dimensions = Dimensions, hatches = Hatches, objects = _records
                }), new UTF8Encoding(false));
                return path;
            }
            catch (Exception ex) { DiagnosticsLog.Error("保存原生校核回执", ex); return null; }
        }
        public void Dispose() { _active = _previous; }
    }
}
