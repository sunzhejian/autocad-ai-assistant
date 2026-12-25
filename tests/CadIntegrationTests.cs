using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(CadIntegrationTests))]
public sealed class CadIntegrationTests
{
    private static readonly List<object> Results = new List<object>();
    private static IDisposable WaitingGuard;
    private static string LastReceipt;
    private static string Run(string plan)
    {
        var assembly = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"));
        var type = assembly.GetType("AutoCAD.AI.Assistant.Services.CadDrawingExecutor", true);
        var instance = Activator.CreateInstance(type, true);
        var args = new object[] { plan, null };
        var result = type.GetMethod("Execute").Invoke(instance, args);
        LastReceipt = Convert.ToString(type.GetProperty("LastReceiptPath").GetValue(instance, null));
        Results.Add(new { result = result != null, message = Convert.ToString(args[1]), receipt_path = LastReceipt });
        return result == null ? null : Convert.ToString(args[1]);
    }
    private static int Count()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            int count = 0; foreach (ObjectId id in space) count++;
            return count;
        }
    }
    private static void Check(bool condition, string name)
    {
        Results.Add(new { test = name, passed = condition });
        AcApplication.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + (condition ? "PASS " : "FAIL ") + name + "\n");
        Save();
        if (!condition) throw new System.Exception("FAIL " + name);
    }
    private static void Save()
    {
        File.WriteAllText(Environment.GetEnvironmentVariable("CADAI_TEST_REPORT"), new JavaScriptSerializer().Serialize(Results));
    }
    [CommandMethod("AIVERIFY")]
    public void Verify()
    {
        try { VerifyCore(); }
        catch (System.Exception ex) { Results.Add(new { error = ex.Message }); Save(); }
    }
    private void VerifyCore()
    {
        var startup = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"))
            .GetType("AutoCAD.AI.Assistant.Services.CadStartupUi", true);
        Check(!(bool)startup.GetProperty("IsDesktopHost", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null, null)
            && !(bool)startup.GetField("_pending", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null),
            "headless host skips startup UI and does not retain an idle subscription");
        var oldLinetypeScale = AcApplication.DocumentManager.MdiActiveDocument.Database.Ltscale;
        double? existingCenter=null;
        using(var tr=AcApplication.DocumentManager.MdiActiveDocument.Database.TransactionManager.StartTransaction())
        {
            var table=(LinetypeTable)tr.GetObject(AcApplication.DocumentManager.MdiActiveDocument.Database.LinetypeTableId,OpenMode.ForRead);
            if(table.Has("CENTER")){var type=(LinetypeTableRecord)tr.GetObject(table["CENTER"],OpenMode.ForRead);var longest=0.0;for(var i=0;i<type.NumDashes;i++)longest=Math.Max(longest,type.DashLengthAt(i));existingCenter=longest;}
        }
        var imageLines = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"views\":[\"section\"],\"commands\":[{\"type\":\"setvar\",\"name\":\"DIMTXT\",\"value\":35},{\"type\":\"line\",\"points\":[[0,0],[1000,1100]],\"layer\":\"中心线\"}]}";
        Check(Run(imageLines) != null, "image centerline executes with explicit text height");
        using(var tr=AcApplication.DocumentManager.MdiActiveDocument.Database.TransactionManager.StartTransaction())
        {
            var table=(LinetypeTable)tr.GetObject(AcApplication.DocumentManager.MdiActiveDocument.Database.LinetypeTableId,OpenMode.ForRead);
            var type=(LinetypeTableRecord)tr.GetObject(table["CENTER"],OpenMode.ForRead);var longest=0.0;for(var i=0;i<type.NumDashes;i++)longest=Math.Max(longest,type.DashLengthAt(i));
            Check(Math.Abs(longest-(existingCenter??31.75))<1e-8,"missing CENTER loads metric millimeter definitions while an existing definition is preserved");
        }
        using (var tr = AcApplication.DocumentManager.MdiActiveDocument.Database.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(AcApplication.DocumentManager.MdiActiveDocument.Database.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            Line last = null; foreach (ObjectId id in space) { var line = tr.GetObject(id, OpenMode.ForRead) as Line; if (line != null) last = line; }
            Check(last != null && Math.Abs(last.LinetypeScale * oldLinetypeScale - 100) < 1e-8
                && AcApplication.DocumentManager.MdiActiveDocument.Database.Ltscale == oldLinetypeScale,
                "new centerline scale is visible without changing existing drawing linetype scale");
        }
        var before = Count();
        AcApplication.SetSystemVariable("LWDISPLAY", 0);
        var cm = "{\"sourceUnit\":\"cm\",\"commands\":[{\"type\":\"standard\"},{\"type\":\"rect\",\"p1\":[0,0],\"p2\":[6000,1200]},{\"type\":\"dimlinear\",\"p1\":[0,0],\"p2\":[6000,0],\"position\":[0,-200],\"value\":600,\"confidence\":\"inferred\"}]}";
        Check(Run(cm) != null && Count() == before + 2, "cm geometry created atomically");
        Check(!AcApplication.DocumentManager.MdiActiveDocument.Database.Dimtih
            && !AcApplication.DocumentManager.MdiActiveDocument.Database.Dimtoh,
            "standard dimensions keep vertical text aligned with vertical dimension lines");
        Check(Convert.ToInt32(AcApplication.GetSystemVariable("LWDISPLAY")) == 0, "drawing preserves the user's lightweight lineweight display");
        var receipt = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(LastReceipt));
        Check(Convert.ToBoolean(receipt["native_checks_passed"]) && !Convert.ToBoolean(receipt["source_accuracy_verified"])
            && Convert.ToInt32(receipt["dimensions"]) == 1, "receipt records native checks without claiming source accuracy");
        Check(Convert.ToBoolean(receipt["readback_checks_passed"])
            && Convert.ToString(receipt["readback_scope"]) == "post_commit_entity_reread_vs_plan"
            && Convert.ToInt32(receipt["readback_compared"]) == 2
            && ((System.Collections.ICollection)receipt["readback_mismatches"]).Count == 0, "receipt records post-commit readback comparison");
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            bool found = false;
            foreach (ObjectId id in space)
            {
                var dim = tr.GetObject(id, OpenMode.ForRead) as Dimension;
                if (dim == null) continue;
                found = true;
                var linear = dim as RotatedDimension;
                Results.Add(new { native_measurement = dim.Measurement, unit_factor = dim.Dimlfac });
                Check(linear != null && Math.Abs(linear.XLine2Point.DistanceTo(linear.XLine1Point) - 6000) < 1e-6
                    && Math.Abs(dim.Dimlfac - .1) < 1e-9, "cm dimension displays source units");
                Check(dim.DimensionText.Contains("估") && dim.ColorIndex == 30, "estimated dimension marked visibly");
            }
            Check(found, "native dimension exists");
        }
        var invalid = "{\"commands\":[{\"type\":\"line\",\"points\":[[0,0],[100,100]]},{\"type\":\"hatch\",\"points\":[[0,0],[100,0],[0,100]],\"pattern\":\"NO_SUCH_PATTERN_XYZ\"}]}";
        var countBeforeFailure = Count();
        Check(Run(invalid) == null && Count() == countBeforeFailure, "native failure rolls back earlier entities");
        var hole = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":[{\"type\":\"hatch\",\"pattern\":\"ANSI31\",\"points\":[[0,0],[1000,0],[1000,1100],[0,1100]],\"holes\":[[[150,150],[850,150],[850,950],[150,950]]]}]}";
        Check(Run(hole) != null && Count() == countBeforeFailure + 1, "source unit hollow section created");
        receipt = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(LastReceipt));
        Check(Convert.ToInt32(receipt["hatches"]) == 1, "receipt includes native hatch area and holes");
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                var hatch = tr.GetObject(id, OpenMode.ForRead) as Hatch;
                if (hatch != null) Check(hatch.NumberOfLoops == 2 && Math.Abs(hatch.Area - 54000000) < 1, "hatch preserves hole after cm conversion");
            }
        }
        var materialBefore=Count();
        VerifyCurvedSection();
        VerifyPointHatches();
        materialBefore=Count();
        var materials="{\"commands\":[{\"type\":\"hatch\",\"material\":\"gravel\",\"spacing\":50,\"points\":[[20000,0],[21000,0],[21000,200],[20000,200]]},{\"type\":\"hatch\",\"material\":\"gravel\",\"spacing\":50,\"points\":[[20000,500],[25000,500],[25000,700],[20000,700]]}]}";
        Check(Run(materials)!=null && Count()==materialBefore+2,"material hatch native execution");
        using(var tr=db.TransactionManager.StartTransaction())
        {
            var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
            var space=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
            var scales=new List<double>();
            foreach(ObjectId id in space)
            {
                var hatch=tr.GetObject(id,OpenMode.ForRead) as Hatch;
                if(hatch!=null && hatch.PatternName=="GRAVEL")scales.Add(hatch.PatternScale);
            }
            Check(scales.Count==2 && Math.Abs(scales[0]-scales[1])<1e-8,"texture size independent of long boundary");
        }
        var denseBefore=Count();
        Check(Run("{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5},{\"type\":\"hatch\",\"material\":\"sand\",\"spacing\":0.1,\"points\":[[0,0],[1000,0],[1000,1000],[0,1000]]}]}")==null
            && Count()==denseBefore,"excessive density rolls back native batch");
        Run("{\"commands\":[{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":1},{\"type\":\"hatch\",\"material\":\"gravel\",\"points\":[[30000,0],[30010,0],[30010,10],[30000,10]]},{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":0.5},{\"type\":\"hatch\",\"material\":\"gravel\",\"points\":[[30020,0],[30030,0],[30030,10],[30020,10]]}]}");
        using(var tr=db.TransactionManager.StartTransaction())
        {
            var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
            var space=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
            var scales=new List<double>();
            foreach(ObjectId id in space){var h=tr.GetObject(id,OpenMode.ForRead) as Hatch;if(h!=null&&h.PatternName=="GRAVEL")scales.Add(h.PatternScale);}
            Check(scales.Count==4&&Math.Abs(scales[3]/scales[2]-.5)<1e-8,"material density follows enlarged paper scale");
        }
        countBeforeFailure = Count();
        var roundDims = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":[{\"type\":\"circle\",\"center\":[100,100],\"radius\":10},{\"type\":\"dimradius\",\"center\":[100,100],\"point\":[110,100],\"value\":10},{\"type\":\"dimdiameter\",\"center\":[100,100],\"point\":[110,100],\"value\":20}]}";
        Check(Run(roundDims) != null && Count() == countBeforeFailure + 3, "radius and diameter source unit native readback");
        var nested = "{\"commands\":[{\"type\":\"block\",\"name\":\"receipt_test\",\"commands\":[{\"type\":\"dimaligned\",\"p1\":[0,0],\"p2\":[30,40],\"position\":[-5,10],\"value\":50}]},{\"type\":\"insert\",\"name\":\"receipt_test\",\"position\":[0,0]}]}";
        Check(Run(nested) != null && File.ReadAllText(LastReceipt).Contains("\"command\":\"1.1\""), "nested block receipt preserves command identity");
        VerifyNewFeatures();
        VerifyRevisionGuard();
        VerifyPreviewSettings();
        VerifyRecorderLifecycle();
        VerifyOpenChannelHatch();
        VerifyGeometryReferences();
        VerifyCurvedReferencesAndText();
        VerifyLineClearance();
        VerifyDefinitionDrift();
        VerifyBoundaryDrift();
        VerifyPlanBudget();
        VerifyDimensionAnchors();
        VerifyPlanPatch();
        VerifyDashLengths();
        VerifyUnconsumedFields();
        VerifyErrorReceipts();
        countBeforeFailure = Count();
        var commands = new List<string>();
        for (var i = 0; i < 400; i++) commands.Add("{\"type\":\"circle\",\"center\":[" + (i * 20) + ",2000],\"radius\":5}");
        var timer = Stopwatch.StartNew();
        Check(Run("{\"commands\":[" + string.Join(",", commands.ToArray()) + "]}") != null && Count() == countBeforeFailure + 400, "400 command native batch");
        Results.Add(new { test = "400 command execution", milliseconds = timer.ElapsedMilliseconds });
        Save();
    }

    private static void VerifyDashLengths()
    {
        var db=AcApplication.DocumentManager.MdiActiveDocument.Database;
        var previous=db.Ltscale;ObjectId oldId;var layerName="DASH_CUSTOM_NATIVE";
        using(var tr=db.TransactionManager.StartTransaction())
        {
            var types=(LinetypeTable)tr.GetObject(db.LinetypeTableId,OpenMode.ForWrite);
            var custom=new LinetypeTableRecord{Name="CADAI_TEST_CUSTOM_DASH",NumDashes=2,PatternLength=2};
            custom.SetDashLengthAt(0,1.5);custom.SetDashLengthAt(1,-.5);types.Add(custom);tr.AddNewlyCreatedDBObject(custom,true);
            var layers=(LayerTable)tr.GetObject(db.LayerTableId,OpenMode.ForWrite);
            var layer=new LayerTableRecord{Name=layerName,LinetypeObjectId=custom.ObjectId,Color=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,3)};
            layers.Add(layer);tr.AddNewlyCreatedDBObject(layer,true);
            var blocks=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
            var model=(BlockTableRecord)tr.GetObject(blocks[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
            var old=new Line(new Point3d(0,-100,0),new Point3d(1000,-100,0)){Layer=layerName,LinetypeScale=2};
            oldId=model.AppendEntity(old);tr.AddNewlyCreatedDBObject(old,true);tr.Commit();
        }
        db.Ltscale=7;
        try
        {
            var before=Count();
            var plan="{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":["
                +"{\"type\":\"line\",\"points\":[[0,0],[1000,0]],\"layer\":\"DASH_CUSTOM_NATIVE\",\"dashLength\":300},"
                +"{\"type\":\"polyline\",\"points\":[[0,100],[500,100],[1000,100]],\"layer\":\"DASH_CUSTOM_NATIVE\",\"dashLength\":150}]}";
            Check(Run(plan)!=null&&Count()==before+2,"source-unit explicit dash lengths execute for lines and polylines with custom linetypes");
            var lineOk=false;var polyOk=false;var oldOk=false;var definitionOk=false;
            using(var tr=db.TransactionManager.StartTransaction())
            {
                var blocks=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);var model=(BlockTableRecord)tr.GetObject(blocks[BlockTableRecord.ModelSpace],OpenMode.ForRead);
                foreach(ObjectId id in model)
                {
                    var entity=(Entity)tr.GetObject(id,OpenMode.ForRead);if(entity.Layer!=layerName)continue;
                    if(id==oldId){oldOk=Math.Abs(entity.LinetypeScale-2)<1e-8;continue;}
                    var dash=1.5*entity.LinetypeScale*db.Ltscale;
                    if(entity is Line)lineOk=Math.Abs(dash-3000)<1e-7;
                    if(entity is Polyline)polyOk=Math.Abs(dash-1500)<1e-7;
                }
                var types=(LinetypeTable)tr.GetObject(db.LinetypeTableId,OpenMode.ForRead);var custom=(LinetypeTableRecord)tr.GetObject(types["CADAI_TEST_CUSTOM_DASH"],OpenMode.ForRead);
                definitionOk=Math.Abs(custom.DashLengthAt(0)-1.5)<1e-8;
            }
            Check(lineOk&&polyOk&&File.ReadAllText(LastReceipt).Contains("expected_long_dash_mm"),"native receipt verifies actual longest dashes against explicit model millimeters");
            Check(oldOk&&definitionOk&&db.Ltscale==7,"explicit dash lengths preserve old entities, custom definitions and the global linetype scale");
            before=Count();
            Check(Run("{\"commands\":[{\"type\":\"line\",\"points\":[[0,0],[100,0]],\"dashLength\":10,\"layer\":\"DASH_CONTINUOUS_NATIVE\"}]}")==null&&Count()==before,
                "a continuous linetype cannot silently satisfy a requested dashed appearance");
            Check(Run("{\"commands\":[{\"type\":\"line\",\"points\":[[0,0],[100,0]],\"dashLength\":300,\"layer\":\"DASH_CUSTOM_NATIVE\"},{\"type\":\"setvar\",\"name\":\"LTSCALE\",\"value\":14}]}")==null
                &&Count()==before&&db.Ltscale==7,"late global scale changes that invalidate explicit dashes roll back the entire batch");
            Check(Run("{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":1},{\"type\":\"layer\",\"name\":\"UNKNOWN_DASH_NATIVE\",\"linetype\":\"NO_SUCH_LINETYPE_XYZ\"}]}")==null&&Count()==before,
                "missing requested linetypes fail atomically instead of degrading to continuous lines");
        }
        finally{db.Ltscale=previous;}
    }

    private static void VerifyUnconsumedFields()
    {
        var before = Count();
        // 借鉴 OpenCADStudio run 回执：多给的字段照常执行，并在回执 unconsumed_fields 中报告。
        var extra = "{\"review_status\":\"native_test\",\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5,\"raduis\":5}]}";
        var message = Run(extra);
        var receipt = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(LastReceipt));
        var fields = (System.Collections.ArrayList)receipt["unconsumed_fields"];
        Check(message != null && Count() == before + 1 && message.Contains("未消费字段")
            && fields.Count == 2
            && Convert.ToString(fields[0]).Contains("review_status")
            && Convert.ToString(fields[1]).Contains("第 1 条") && Convert.ToString(fields[1]).Contains("raduis"),
            "extra fields execute and are reported in receipt unconsumed_fields");
        var clean = Run("{\"commands\":[{\"type\":\"line\",\"points\":[[0,0],[10,0]]}]}");
        receipt = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(LastReceipt));
        Check(clean != null && ((System.Collections.ArrayList)receipt["unconsumed_fields"]).Count == 0,
            "clean plan receipt unconsumed_fields is empty");
    }

    private static void VerifyErrorReceipts()
    {
        // 借鉴 OpenCADStudio（仅思想）：回执携带执行状态/错误阶段/错误码/路径与可重试分类。
        var before = Count();
        var ok = Run("{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5}]}");
        var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(LastReceipt));
        var scope = (Dictionary<string, object>)data["precheck_scope"];
        Check(ok != null && Count() == before + 1
            && Convert.ToString(data["execution_state"]) == "committed" && !Convert.ToBoolean(data["retryable"])
            && Convert.ToString(data["error_stage"]) == "" && Convert.ToString(data["error_code"]) == "" && Convert.ToString(data["error_path"]) == ""
            && ((System.Collections.ArrayList)scope["guarantees"]).Count > 0
            && ((System.Collections.ArrayList)scope["runtime_only"]).Count > 0,
            "committed receipt reports execution_state, empty error fields and precheck scope");
        before = Count();
        // 默认层为 Continuous，dashLength 在创建期被原生线型检查拒绝，整批中止。
        var failed = Run("{\"commands\":[{\"type\":\"line\",\"points\":[[0,0],[100,0]],\"dashLength\":10}]}");
        data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(LastReceipt));
        Check(failed == null && Count() == before
            && Convert.ToString(data["execution_state"]) == "not_executed"
            && Convert.ToString(data["error_stage"]) == "execution"
            && Convert.ToString(data["error_code"]) == "execution_error"
            && Convert.ToString(data["error_path"]) == "1"
            && Convert.ToBoolean(data["retryable"]) && !Convert.ToBoolean(data["native_checks_passed"]),
            "execution failure receipt reports stage, code and retryable not_executed state");
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var type = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"))
            .GetType("AutoCAD.AI.Assistant.Services.CadExecutionReceipt", true);
        var plan = "{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5}]}";
        var command = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
            "{\"type\":\"circle\",\"center\":[0,0],\"radius\":5}");
        string path;
        using (var instance = (IDisposable)Activator.CreateInstance(type, new object[] { db }))
        {
            type.GetMethod("Begin").Invoke(instance, new object[] { "1", command });
            type.GetMethod("MarkFailure").Invoke(instance, new object[] { "readback", "readback_mismatch", "1", "rolled_back" });
            path = (string)type.GetMethod("Save").Invoke(instance, new object[] { plan, "error-receipt-test.dwg" });
        }
        data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        Check(Convert.ToString(data["execution_state"]) == "rolled_back"
            && Convert.ToString(data["error_stage"]) == "readback"
            && Convert.ToString(data["error_code"]) == "readback_mismatch"
            && Convert.ToString(data["error_path"]) == "1"
            && Convert.ToBoolean(data["retryable"])
            && Convert.ToBoolean(data["native_checks_passed"]) && !Convert.ToBoolean(data["readback_checks_passed"]),
            "readback failure receipt keeps native checks passed and marks rolled_back retryable");
    }

    private static void VerifyPlanPatch()
    {
        var assembly=Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"));
        var type=assembly.GetType("AutoCAD.AI.Assistant.Services.CadPlanPatch",true);
        var flags=BindingFlags.Static|BindingFlags.NonPublic;
        var original="{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"views\":[\"synthetic\"],\"commands\":["
            +"{\"type\":\"standard\"},{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":100},"
            +"{\"type\":\"rect\",\"id\":\"opening\",\"p1\":[150,150],\"p2\":[850,950]},"
            +"{\"type\":\"dimlinear\",\"reference\":\"opening\",\"side\":\"right\",\"position\":[900,550],\"value\":800,\"layer\":\"PATCH_NATIVE_DIM\"},"
            +"{\"type\":\"text\",\"position\":[500,-100],\"height\":30,\"content\":\"PATCH\",\"layer\":\"PATCH_NATIVE_TEXT\"},"
            +"{\"type\":\"line\",\"points\":[[500,100],[500,1000]],\"layer\":\"PATCH_NATIVE_中心\"}]}";
        var hash=(string)type.GetMethod("Hash",flags).Invoke(null,new object[]{original});
        var patch=new JavaScriptSerializer().Serialize(new{base_sha256=hash,updates=new object[]{
            new{command="4",fields=new{position=new[]{1100,550}}},new{command="5",fields=new{height=100}}},setvars=new{LTSCALE=4000,DIMTSZ=25}});
        var applied=(string)type.GetMethod("Apply",flags).Invoke(null,new object[]{original,patch});
        var before=Count();var db=AcApplication.DocumentManager.MdiActiveDocument.Database;
        var previousScale=db.Ltscale;var previousDimScale=db.Dimscale;var previousTick=db.Dimtsz;
        try
        {
            Check(Run(applied)!=null && Count()==before+4 && hash==(string)type.GetMethod("Hash",flags).Invoke(null,new object[]{original}),
                "hash-bound style patch executes as a normal atomic native batch without changing its original plan");
            var dimensionOk=false;var textOk=false;var lineOk=false;
            using(var tr=db.TransactionManager.StartTransaction())
            {
                var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
                var space=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
                foreach(ObjectId id in space)
                {
                    var entity=(Entity)tr.GetObject(id,OpenMode.ForRead);
                    var dim=entity as RotatedDimension;var text=entity as DBText;var line=entity as Line;
                    if(dim!=null&&entity.Layer=="PATCH_NATIVE_DIM")dimensionOk=Math.Abs(dim.Measurement-800)<1e-8
                        &&Math.Abs(dim.XLine1Point.X-8500)<1e-8&&Math.Abs(dim.DimLinePoint.X-11000)<1e-8
                        &&Math.Abs(dim.Dimtsz*dim.Dimscale-250)<1e-8;
                    if(text!=null&&entity.Layer=="PATCH_NATIVE_TEXT")textOk=Math.Abs(text.Height-1000)<1e-8&&text.TextString=="PATCH";
                    if(line!=null&&entity.Layer=="PATCH_NATIVE_中心")lineOk=Math.Abs(line.LinetypeScale*db.Ltscale-4000)<1e-8;
                }
            }
            Check(dimensionOk&&textOk&&lineOk,"patch source-unit styles, actual dimension location, original endpoints and native readings are consistent");
            before=Count();var rejected=false;
            var unsafePatch=new JavaScriptSerializer().Serialize(new{base_sha256=hash,updates=new[]{new{command="4",fields=new{value=900}}}});
            try{type.GetMethod("Apply",flags).Invoke(null,new object[]{original,unsafePatch});}
            catch(TargetInvocationException ex){rejected=ex.InnerException is InvalidOperationException;}
            Check(rejected&&Count()==before,"a native-host patch cannot change source readings or partially edit the drawing");
            var expectedPatch=new JavaScriptSerializer().Serialize(new{base_sha256=hash,updates=new object[]{new{command="5",fields=new{height=60},expected=new{height=30}}}});
            var expectedApplied=(string)type.GetMethod("Apply",flags).Invoke(null,new object[]{original,expectedPatch});
            Check(expectedApplied.Contains("\"height\":60"),"a compare-and-set patch with a matching expected old value applies in the native host");
            var staleRejected=false;
            var stalePatch=new JavaScriptSerializer().Serialize(new{base_sha256=hash,updates=new object[]{new{command="5",fields=new{height=60},expected=new{height=25}}}});
            try{type.GetMethod("Apply",flags).Invoke(null,new object[]{original,stalePatch});}
            catch(TargetInvocationException ex){staleRejected=ex.InnerException is InvalidOperationException;}
            Check(staleRejected&&Count()==before,"a mismatched expected old value rejects the whole patch without touching the drawing");
        }
        finally{db.Ltscale=previousScale;db.Dimscale=previousDimScale;db.Dimtsz=previousTick;}
    }

    private static void VerifyDimensionAnchors()
    {
        var commands = new List<object>();
        commands.Add(new {type="rect",id="opening",p1=new[]{850,950},p2=new[]{150,150}});
        foreach (var side in new[]{"top","bottom","left","right"})
            commands.Add(new {type="dimlinear",reference="opening",side=side,position=new[]{1050,550},value=(side=="top"||side=="bottom"?700:800)});
        var plan = new JavaScriptSerializer().Serialize(new {sourceUnit="cm",coordinateUnit="source",commands=commands.ToArray()});
        var before=Count();
        Check(Run(plan)!=null && Count()==before+5,
            "four rectangle-side intents create exact native cm dimensions without AI-specified extension endpoints");
        var receipt=(Dictionary<string,object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(LastReceipt));
        var checkedCount=0;
        foreach(Dictionary<string,object> item in (object[])receipt["objects"])
            if(item.ContainsKey("reference_checked_at_execution") && (bool)item["reference_checked_at_execution"])
            {
                var distances=(object[])item["reference_endpoint_distances_mm"];
                if(Convert.ToDouble(distances[0])==0 && Convert.ToDouble(distances[1])==0)checkedCount++;
            }
        Check(checkedCount==4 && Convert.ToInt32(receipt["dimensions"])==4,
            "resolved rectangle-side endpoints are independently checked against the actual native target");
        before=Count();
        Check(Run(plan.Replace("\"value\":800","\"value\":805"))==null && Count()==before,
            "rectangle-side resolution refuses a wrong source reading instead of silently changing it");
    }

    private static void VerifyPlanBudget()
    {
        var before = Count();
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var previousUnits = db.Insunits;
        var previousScale = db.Dimscale;
        var points = new List<int[]>();
        for (var i = 0; i < 6002; i++) points.Add(new[] { i, i % 2 });
        var plan = new JavaScriptSerializer().Serialize(new { sourceUnit="cm",coordinateUnit="source",commands=new object[] {
            new {type="setvar",name="DIMSCALE",value=123}, new {type="line",points=points.ToArray()}} });
        var rejected = Run(plan) == null;
        Check(rejected && Count() == before && LastReceipt == "" && db.Insunits == previousUnits && db.Dimscale == previousScale,
            "over-budget line expansion never enters CAD execution or changes entities, units, variables or receipt");
    }

    private static void VerifyCurvedReferencesAndText()
    {
        var serializer = new JavaScriptSerializer();
        var header = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":[";
        var curves = "{\"type\":\"circle\",\"id\":\"bore\",\"center\":[40,30],\"radius\":20},"
            + "{\"type\":\"arc\",\"id\":\"arc\",\"center\":[100,0],\"radius\":30,\"start\":320,\"end\":30},"
            + "{\"type\":\"polyline\",\"id\":\"cap\",\"points\":[[-20,0],[20,0]],\"bulges\":[1,0]},"
            + "{\"type\":\"dimdiameter\",\"reference\":\"bore\",\"angle\":36,\"value\":40},"
            + "{\"type\":\"dimradius\",\"reference\":\"arc\",\"angle\":10,\"value\":30},"
            + "{\"type\":\"dimradius\",\"reference\":\"cap\",\"center\":[0,0],\"radius\":20,\"angle\":-90,\"value\":20},"
            + "{\"type\":\"dimlinear\",\"reference\":\"cap\",\"p1\":[0,-20],\"p2\":[20,0],\"position\":[10,-40],\"value\":20}]}";
        var before = Count();
        Check(Run(header + curves) != null && Count()==before+7, "native circle, wrap-around arc and bulged path support actual references");
        var receipt = (Dictionary<string,object>)serializer.DeserializeObject(File.ReadAllText(LastReceipt));
        var centers = 0; var points = 0;
        foreach (Dictionary<string,object> obj in (object[])receipt["objects"])
        {
            if (obj.ContainsKey("reference_center_mm")) centers++;
            if (obj.ContainsKey("reference_endpoint_distances_mm"))
                foreach (var value in (object[])obj["reference_endpoint_distances_mm"]) if (Convert.ToDouble(value) <= .001) points++;
        }
        Check(centers==3 && points==6, "arc and circle receipts verify three centers and six true boundary points");
        Check(Run(header+curves.Replace("\"angle\":-90","\"angle\":90")) == null && Count()==before+7,
            "same radius on the wrong half of an arc cannot enter the drawing");
        var loose = header + "{\"type\":\"circle\",\"center\":[0,0],\"radius\":20},"
            + "{\"type\":\"dimradius\",\"center\":[0,0],\"radius\":20,\"angle\":45,\"value\":20},"
            + "{\"type\":\"dimradius\",\"center\":[0,0],\"radius\":30,\"angle\":45,\"value\":30}]}";
        Check(Run(loose)!=null && File.ReadAllText(LastReceipt).Contains("\"unmatched_radial_paths\":[\"3\"]"),
            "only the unsupported radius is flagged when explicit references are absent");
        var plan = "{\"autoDimensionText\":true,\"commands\":[{\"type\":\"standard\"},"
            + "{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":1},"
            + "{\"type\":\"dimlinear\",\"p1\":[0,0],\"p2\":[80,0],\"position\":[40,12],\"value\":80},"
            + "{\"type\":\"dimlinear\",\"p1\":[20,0],\"p2\":[60,0],\"position\":[40,12],\"value\":40}]}";
        Check(Run(plan)!=null, "explicit dimension layout works in a populated drawing");
        receipt = (Dictionary<string,object>)serializer.DeserializeObject(File.ReadAllText(LastReceipt));
        var layout = (Dictionary<string,object>)receipt["dimension_text_layout"];
        Check(Convert.ToInt32(layout["overlaps_before"])==1 && Convert.ToInt32(layout["overlaps_after"])==0
            && Convert.ToInt32(layout["moved"])==1 && (bool)receipt["readback_checks_passed"],
            "native text boxes separate, preserving the two measured values through commit");
        var locked = plan.Replace("\"position\":[40,12]", "\"position\":[40,12],\"textPosition\":[40,15]");
        Check(Run(locked)!=null, "overlapping manual text is preserved");
        receipt = (Dictionary<string,object>)serializer.DeserializeObject(File.ReadAllText(LastReceipt));
        layout = (Dictionary<string,object>)receipt["dimension_text_layout"];
        Check(Convert.ToInt32(layout["moved"])==0 && Convert.ToInt32(layout["overlaps_after"])==1
            && ((object[])layout["remaining_command_pairs_first_16"]).Length==1,
            "manual collision is reported by path without moving either label");
        Check(Run(plan.Replace(":true",":false"))!=null
            && File.ReadAllText(LastReceipt).Contains("\"dimension_text_layout\":null"),
            "explicit opt-out bypasses layout");
        Check(Run(plan.Replace("\"autoDimensionText\":true","\"views\":[\"existing\"]"))!=null
            && File.ReadAllText(LastReceipt).Contains("\"dimension_text_layout\":null"),
            "views do not silently trigger layout in a populated drawing");
    }

    private static void VerifyLineClearance()
    {
        var json = new JavaScriptSerializer();
        var plan = "{\"autoDimensionText\":true,\"sourceUnit\":\"mm\",\"coordinateUnit\":\"source\",\"commands\":["
            + "{\"type\":\"standard\"},{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":1},"
            + "{\"type\":\"setvar\",\"name\":\"DIMTXT\",\"value\":4},"
            + "{\"type\":\"setvar\",\"name\":\"DIMGAP\",\"value\":1},"
            + "{\"type\":\"dimlinear\",\"p1\":[0,24],\"p2\":[80,24],\"position\":[40,40],\"value\":80},"
            + "{\"type\":\"line\",\"points\":[[4,13],[72,70]]}]}";
        Check(Run(plan)!=null, "a linear dimension with a diagonal crossing draws successfully");
        var receipt = (Dictionary<string,object>)json.DeserializeObject(File.ReadAllText(LastReceipt));
        var stats = (Dictionary<string,object>)receipt["dimension_text_layout"];
        Check(Convert.ToInt32(stats["overlaps_before"])==0 && Convert.ToInt32(stats["line_crossed_labels_before"])==1
            && Convert.ToInt32(stats["line_crossed_labels_after"])==0 && Convert.ToInt32(stats["moved"])==1
            && Convert.ToInt32(receipt["dimension_definitions_checked"])==1 && Convert.ToDouble(receipt["max_verified_definition_error_mm"])<.001,
            "lone label clears the diagonal and preserves both dimension origins and the dimension line");
        var pinned = plan.Replace("\"position\":[40,40]", "\"position\":[40,40],\"textPosition\":[40,43]");
        Check(Run(pinned)!=null && File.ReadAllText(LastReceipt).Contains("\"line_crossing_pairs_first_16\":[[\"5\",\"6\"]]"),
            "locked label on a line is reported with both paths");
        var alternate = plan.Replace("[4,13],[72,70]", "[0,0],[20,50]");
        Check(Run(alternate)!=null && File.ReadAllText(LastReceipt).Contains("\"moved\":0"),
            "unrelated geometry cannot displace the label");
        var style = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":[{\"type\":\"standard\"},"
            + "{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":100},"
            + "{\"type\":\"setvar\",\"name\":\"DIMTXT\",\"value\":20},"
            + "{\"type\":\"dimlinear\",\"p1\":[0,0],\"p2\":[200,0],\"position\":[100,20],\"value\":200},"
            + "{\"type\":\"dimlinear\",\"p1\":[0,0],\"p2\":[300,0],\"position\":[100,50],\"value\":300},"
            + "{\"type\":\"setvar\",\"name\":\"DIMTXT\",\"value\":30},"
            + "{\"type\":\"dimlinear\",\"p1\":[0,0],\"p2\":[400,0],\"position\":[100,90],\"value\":400}]}";
        Check(Run(style)!=null, "mixed native dimension sizes pass all source-unit checks in one transaction");
        receipt = (Dictionary<string,object>)json.DeserializeObject(File.ReadAllText(LastReceipt));
        var heights = new List<double>();
        foreach (Dictionary<string,object> row in (object[])receipt["objects"])
            heights.Add(Convert.ToDouble(((Dictionary<string,object>)row["dimension_lengths_model_mm"])["DIMTXT"]));
        Check(heights.Count==3 && Math.Abs(heights[0]-200)<.001 && Math.Abs(heights[1]-200)<.001 && Math.Abs(heights[2]-300)<.001,
            "native style cache invalidates at setvar, without changing previous dimensions");
    }

    private static void VerifyDefinitionDrift()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var type = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"))
            .GetType("AutoCAD.AI.Assistant.Services.CadExecutionReceipt", true);
        var record = type.GetMethod("Record", BindingFlags.Static | BindingFlags.NonPublic);
        var before = Count();
        using (var receipt = (IDisposable)Activator.CreateInstance(type, new object[] { db }))
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            var dim = new RotatedDimension(0, Point3d.Origin, new Point3d(40,0,0),new Point3d(0,-10,0),"",db.Dimstyle);
            var wrongOrigin = new RotatedDimension(0,new Point3d(0,5,0),new Point3d(40,5,0),new Point3d(0,-10,0),"",db.Dimstyle);
            var wrongLine = new RotatedDimension(0,Point3d.Origin,new Point3d(40,0,0),new Point3d(0,-20,0),"",db.Dimstyle);
            var wrongRadius = new RadialDimension(new Point3d(0,5,0),new Point3d(40,5,0),10,"",db.Dimstyle);
            int i = 0;
            foreach (Dimension native in new Dimension[]{dim,wrongOrigin,wrongLine,wrongRadius})
            {
                var spec = native == wrongRadius
                    ? "{\"type\":\"dimradius\",\"center\":[0,0],\"point\":[40,0],\"value\":40}"
                    : "{\"type\":\"dimlinear\",\"p1\":[0,0],\"p2\":[40,0],\"position\":[20,-10],\"value\":40}";
                var command = new JavaScriptSerializer().DeserializeObject(spec);
                type.GetMethod("Begin").Invoke(receipt,new object[]{(++i).ToString(),command});
                native.Layer = "0"; native.Dimlfac = 1;
                space.AppendEntity(native); tr.AddNewlyCreatedDBObject(native,true);
                native.RecomputeDimensionBlock(true);
                record.Invoke(null,new object[]{native});
            }
            var errors = (List<string>)type.GetMethod("Readback").Invoke(receipt,new object[]{tr});
            Check(errors.Count == 3 && errors.TrueForAll(e => e.Contains("标注定义点"))
                && errors.Exists(e => e.Contains("第 2 条")) && errors.Exists(e => e.Contains("第 3 条"))
                && errors.Exists(e => e.Contains("第 4 条")),
                "readback rejects equal-length offsets and a shifted radius but accepts sliding along the same dimension line");
        }
        Check(Count()==before,"negative dimension probes leave the drawing unchanged");
    }

    private static void VerifyBoundaryDrift()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var type = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"))
            .GetType("AutoCAD.AI.Assistant.Services.CadNativeHatch",true);
        var verify = type.GetMethod("CheckGeometry",BindingFlags.Static|BindingFlags.NonPublic);
        var before = Count();
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
            var hatch = new Hatch();
            hatch.SetHatchPattern(HatchPatternType.PreDefined,"ANSI31");
            hatch.AppendLoop(HatchLoopTypes.External,new Point2dCollection {
                new Point2d(0,0),new Point2d(80,0),new Point2d(80,40),new Point2d(0,40),new Point2d(0,0)
            },new DoubleCollection(new double[] {0,1,0,0,0}));
            hatch.AppendLoop(HatchLoopTypes.Default,new Point2dCollection {
                new Point2d(10,10),new Point2d(20,10),new Point2d(20,20),new Point2d(10,20),new Point2d(10,10)
            },new DoubleCollection(new double[] {0,0,0,0,0}));
            hatch.HatchStyle=HatchStyle.Normal;
            hatch.EvaluateHatch(true);
            space.AppendEntity(hatch); tr.AddNewlyCreatedDBObject(hatch,true);
            const string spec="{\"type\":\"hatch\",\"points\":[[0,0],[80,0],[80,40],[0,40]],\"bulges\":[0,1,0,0],"
                + "\"holes\":[[[10,10],[20,10],[20,20],[10,20]]]}";
            Func<string,bool> matches = plan=>verify.Invoke(null,new object[]{hatch,new JavaScriptSerializer().DeserializeObject(plan)})==null;
            Check(Math.Abs(hatch.Area-(3100+200*Math.PI))<.001 && matches(spec),
                "native net area agrees with stored semicircle and rectangular hole");
            Check(matches(spec.Replace("[[0,0],[80,0],[80,40],[0,40]]","[[80,40],[80,0],[0,0],[0,40]]")
                .Replace("[0,1,0,0]","[-1,0,0,0]")), "loop start and reversed winding preserve outgoing arc semantics");
            Check(!matches(spec.Replace("[[10,10],[20,10],[20,20],[10,20]]","[[30,10],[40,10],[40,20],[30,20]]")),
                "a translated hole fails even when loop count and net area agree");
            Check(!matches(spec.Replace("[0,1,0,0]","[0,0,0,1]")),
                "moving a semicircle to an equal length edge fails even with equal area");
        }
        Check(Count()==before,"boundary mismatch probes do not persist");
    }

    private static void VerifyGeometryReferences()
    {
        var geometry = "{\"type\":\"rect\",\"id\":\"opening\",\"p1\":[150,150],\"p2\":[850,950]}";
        var dimension = "{\"type\":\"dimlinear\",\"reference\":\"opening\",\"p1\":[850,300],\"p2\":[850,800],\"position\":[1050,550],\"rotation\":90,\"value\":500}";
        var header = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":[";
        Check(Run(header + geometry + "," + dimension + "]}") != null,
            "referenced cm dimension uses the actual native inner contour including mid-edge points");
        var receipt = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(LastReceipt));
        var checkedReference = false;
        foreach (var item in (object[])receipt["objects"])
        {
            var record = (Dictionary<string, object>)item;
            if (!record.ContainsKey("geometry_reference")) continue;
            var distances = (object[])record["reference_endpoint_distances_mm"];
            checkedReference = Convert.ToString(record["reference_command"]) == "1"
                && Convert.ToBoolean(record["reference_checked_at_execution"])
                && !Convert.ToBoolean(record["persistent_association_created"])
                && Convert.ToDouble(distances[0]) < 1e-8 && Convert.ToDouble(distances[1]) < 1e-8;
        }
        Check(checkedReference && !Convert.ToBoolean(receipt["source_accuracy_verified"]),
            "receipt records native endpoint distances without claiming persistent association or source accuracy");
        var before = Count();
        Check(Run(header + geometry + "," + dimension.Replace("[850,300]", "[1000,300]").Replace("[850,800]", "[1000,800]") + "]}") == null
            && Count() == before, "correct reading on the wrong contour is rejected before creating any native entities");
        var body = geometry + "," + dimension;
        Check(Run("{\"commands\":[{\"type\":\"block\",\"name\":\"ref_local_a\",\"commands\":[" + body
            + "]},{\"type\":\"block\",\"name\":\"ref_local_b\",\"commands\":[" + body + "]}]}") != null
            && File.ReadAllText(LastReceipt).Contains("\"reference_command\":\"2.1\""),
            "native references remain local to each named block when geometry IDs repeat in different blocks");
        Check(Run("{\"commands\":[{\"type\":\"circle\",\"id\":\"c\",\"center\":[0,0],\"radius\":20},"
            + "{\"type\":\"dimaligned\",\"reference\":\"c\",\"p1\":[-20,0],\"p2\":[20,0],\"position\":[0,-30],\"value\":40}]}") != null,
            "native circle chord checks the circumference rather than its center");
        Check(Run("{\"commands\":[{\"type\":\"line\",\"id\":\"chain\",\"points\":[[0,0],[40,0],[40,30]]},"
            + "{\"type\":\"dimaligned\",\"reference\":\"chain\",\"p1\":[0,0],\"p2\":[40,30],\"position\":[-10,20],\"value\":50}]}") != null,
            "one reference can resolve the multiple actual line segments created by a line command");
        VerifyNativeReferenceMismatch();
    }

    private static void VerifyNativeReferenceMismatch()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var type = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"))
            .GetType("AutoCAD.AI.Assistant.Services.CadExecutionReceipt", true);
        var record = type.GetMethod("Record", BindingFlags.Static | BindingFlags.NonPublic);
        var geometry = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
            "{\"type\":\"line\",\"id\":\"edge\",\"points\":[[0,0],[40,0]]}");
        var dimension = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
            "{\"type\":\"dimlinear\",\"reference\":\"edge\",\"p1\":[0,0],\"p2\":[40,0],\"position\":[0,-10],\"value\":40}");
        var before = Count(); var rejected = false;
        using (var receipt = (IDisposable)Activator.CreateInstance(type, new object[] { db }))
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            type.GetMethod("Begin").Invoke(receipt, new object[] { "1", geometry });
            // Deliberately diverge actual geometry from its valid plan, to prove this
            // check reads native entities rather than just repeating JSON preflight.
            var line = new Line(new Point3d(0, 5, 0), new Point3d(40, 5, 0));
            space.AppendEntity(line); tr.AddNewlyCreatedDBObject(line, true); record.Invoke(null, new object[] { line });
            type.GetMethod("Begin").Invoke(receipt, new object[] { "2", dimension });
            var dim = new RotatedDimension(0, Point3d.Origin, new Point3d(40, 0, 0), new Point3d(0, -10, 0), "", db.Dimstyle);
            space.AppendEntity(dim); tr.AddNewlyCreatedDBObject(dim, true); record.Invoke(null, new object[] { dim });
            try { type.GetMethod("Inspect").Invoke(receipt, new object[] { tr }); }
            catch (TargetInvocationException ex) { rejected = ex.InnerException.Message.Contains("原生标注端点"); }
        }
        Check(rejected, "native inspection rejects a generated target that diverges from the valid plan");
        Check(Count() == before, "failed native geometry relationship leaves no partial entities after transaction rollback");
    }

    private static void VerifyNewFeatures()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var commands = new object[] {
            new { type="donut", center=new[]{5000,0}, innerDiameter=6, outerDiameter=10, layer="FEATURE_TEST" },
            new { type="donut", center=new[]{5050,0}, innerDiameter=0, outerDiameter=10, layer="FEATURE_TEST" },
            new { type="solid", points=new[]{new[]{5100,0},new[]{5104,0},new[]{5100,3}}, layer="FEATURE_TEST" },
            new { type="solid", points=new[]{new[]{5150,0},new[]{5160,0},new[]{5160,5},new[]{5150,5}}, layer="FEATURE_TEST" },
            new { type="polyline", points=new[]{new[]{5200,0},new[]{5210,0}}, bulges=new[]{1,0}, layer="FEATURE_TEST" },
            new { type="dimangular", center=new[]{5300,0}, p1=new[]{5310,0}, p2=new[]{5300,10}, position=new[]{5305,5}, value=90, layer="FEATURE_TEST" },
            new { type="leader", points=new[]{new[]{5400,0},new[]{5410,10}}, position=new[]{5420,10}, height=.35, arrowSize=.2, content="引线测试", layer="FEATURE_TEST" },
            new { type="mtext", position=new[]{5450,0}, height=.35, content="说明\n复核", layer="FEATURE_TEST" }
        };
        var before = Count();
        Check(Run(new JavaScriptSerializer().Serialize(new { sourceUnit="cm", coordinateUnit="source", commands=commands })) != null && Count() == before + 8,
            "five new drawing capabilities execute atomically with source centimeter coordinates");
        var hollow=false; var disk=false; var curve=false; var triangle=false; var quad=false; var angle=false; var leaderOk=false; var mtextOk=false;
        using(var tr=db.TransactionManager.StartTransaction())
        {
            var bt=(BlockTable)tr.GetObject(db.BlockTableId,OpenMode.ForRead);
            var space=(BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace],OpenMode.ForRead);
            foreach(ObjectId id in space)
            {
                var e=(Entity)tr.GetObject(id,OpenMode.ForRead); if(e.Layer!="FEATURE_TEST")continue;
                var p=e as Polyline;
                if(p!=null && p.Closed)
                {
                    var middleRadius=p.GetPoint2dAt(0).GetDistanceTo(p.GetPoint2dAt(1))/2;
                    var width=p.GetStartWidthAt(0);
                    var outer=middleRadius+width/2; var inner=middleRadius-width/2;
                    if(Math.Abs(outer-50)<1e-8 && Math.Abs(inner-30)<1e-8)hollow=p.GetBulgeAt(0)==1 && p.GetBulgeAt(1)==1;
                    if(Math.Abs(outer-50)<1e-8 && Math.Abs(inner)<1e-8)disk=true;
                }
                if(p!=null && !p.Closed)curve=p.NumberOfVertices==2 && Math.Abs(p.Length-50*Math.PI)<1e-8 && Math.Abs(p.GetArcSegmentAt(0).Radius-50)<1e-8;
                var solid=e as Solid;
                if(solid!=null)
                {
                    var box=solid.GeometricExtents;
                    if(Math.Abs(box.MaxPoint.X-box.MinPoint.X-40)<1e-8 && Math.Abs(box.MaxPoint.Y-box.MinPoint.Y-30)<1e-8)triangle=true;
                    if(Math.Abs(box.MaxPoint.X-box.MinPoint.X-100)<1e-8 && Math.Abs(box.MaxPoint.Y-box.MinPoint.Y-50)<1e-8)quad=true;
                }
                var dim=e as Point3AngularDimension;
                if(dim!=null)angle=Math.Abs(dim.Measurement-Math.PI/2)<1e-8 && Math.Abs(dim.Dimlfac-1)<1e-8 && String.IsNullOrEmpty(dim.DimensionText);
                var ml=e as MLeader;
                if(ml!=null)
                {
                    var leaders=ml.GetLeaderIndexes(); var lines=ml.GetLeaderLineIndexes(Convert.ToInt32(leaders[0]));
                    using(var text=ml.MText)leaderOk=ml.GetFirstVertex(Convert.ToInt32(lines[0])).DistanceTo(new Autodesk.AutoCAD.Geometry.Point3d(54000,0,0))<1e-8
                        && text.Text.Contains("引线测试") && Math.Abs(ml.TextHeight-3.5)<1e-8 && Math.Abs(ml.ArrowSize-2)<1e-8;
                    leaderOk &= ml.VerticesCount(Convert.ToInt32(lines[0]))>=3 && ml.GetVertex(Convert.ToInt32(lines[0]),1)
                        .DistanceTo(new Autodesk.AutoCAD.Geometry.Point3d(54100,100,0))<1e-8;
                }
                var mtext=e as MText;
                if(mtext!=null)mtextOk=Math.Abs(mtext.TextHeight-3.5)<1e-8 && mtext.Contents.Contains("\\P");
            }
        }
        Check(hollow,"native donut retains correct inner and outer radii");
        Check(disk,"zero inner diameter renders a filled disk");
        Check(curve,"bulge polyline is a true radius 50 arc with exact semicircle length");
        Check(triangle && quad,"native solids preserve triangle and quadrilateral bounds");
        Check(angle,"native angular dimension reads 90 degrees without centimeter length scaling or text override");
        Check(leaderOk,"native MLeader preserves arrow tip bend text height arrow size and Chinese content");
        Check(mtextOk,"native MText retains requested character height and paragraph breaks");
        var receipt=File.ReadAllText(LastReceipt);
        Check(receipt.Contains("\"measurement_unit\":\"deg\"") && receipt.Contains("\"expected\":90"),"angular receipt explicitly records degrees and checks its expected value");
    }

    private static void VerifyPreviewSettings()
    {
        var assembly = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"));
        var type = assembly.GetType("AutoCAD.AI.Assistant.Services.CadPreviewSettings", true);
        var names = new[] { "SELECTIONPREVIEW", "COMMANDPREVIEW", "HPQUICKPREVIEW", "ROLLOVERTIPS" };
        var saved = new int[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            AcApplication.SetSystemVariable(names[i], i == 0 ? 3 : 1);
            saved[i] = Convert.ToInt32(AcApplication.GetSystemVariable(names[i]));
        }
        var autosave = Convert.ToInt32(AcApplication.GetSystemVariable("SAVETIME")); var before = Count();
        type.GetMethod("Apply").Invoke(null, null);
        var reduced = true; foreach (var name in names) reduced &= Convert.ToInt32(AcApplication.GetSystemVariable(name)) == 0;
        Check(reduced && Count() == before && Convert.ToInt32(AcApplication.GetSystemVariable("SAVETIME")) == autosave,
            "preview performance mode changes only whitelisted display options");
        type.GetMethod("Apply").Invoke(null, null); type.GetMethod("Restore").Invoke(null, null);
        var restored = true;
        for (var i = 0; i < names.Length; i++) restored &= Convert.ToInt32(AcApplication.GetSystemVariable(names[i])) == saved[i];
        Check(restored, "repeated performance mode preserves the original preview backup");
        var file = Path.Combine(Environment.GetEnvironmentVariable("CADAI_DATA_DIR"), "preview-settings.json");
        File.WriteAllText(file, "{\"schema\":1,\"active\":true,\"values\":{\"SECURELOAD\":0}}");
        var rejected = false;
        try { type.GetMethod("Restore").Invoke(null, null); } catch (TargetInvocationException) { rejected = true; }
        Check(rejected, "malformed preview backup cannot modify unrelated system variables");
    }

    private static void VerifyOpenChannelHatch()
    {
        var before = Count();
        var plan = "{\"commands\":[{\"type\":\"hatch\",\"layer\":\"U_SECTION_VERIFY\",\"points\":[[0,0],[10,0],[10,10],[8,10],[8,2],[2,2],[2,10],[0,10]]}]}";
        var executed = Run(plan) != null;
        var matches = 0;
        var database = AcApplication.DocumentManager.MdiActiveDocument.Database;
        using (var tr = database.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(database.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                var hatch = tr.GetObject(id, OpenMode.ForRead) as Hatch;
                if (hatch != null && hatch.Layer == "U_SECTION_VERIFY" && hatch.NumberOfLoops == 1 && Math.Abs(hatch.Area - 52) < 1e-8)
                    matches++;
            }
        }
        Check(executed && Count() == before + 1 && matches == 1,
            "open U-section uses one concave hatch boundary with actual area 52, not an invalid touching hole");
    }

    private static void VerifyRecorderLifecycle()
    {
        var assembly = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"));
        var catalog = assembly.GetType("AutoCAD.AI.Assistant.Services.ShortcutCatalog", true);
        var recorder = assembly.GetType("AutoCAD.AI.Assistant.Services.CadCommandRecorder", true);
        catalog.GetMethod("SetUsageTracking").Invoke(null, new object[] { false });
        recorder.GetMethod("Attach").Invoke(null, null);
        Check(!Convert.ToBoolean(recorder.GetProperty("IsAttached").GetValue(null, null)), "disabled usage tracking installs no document listener");
        catalog.GetMethod("SetUsageTracking").Invoke(null, new object[] { true });
        recorder.GetMethod("Attach").Invoke(null, null); recorder.GetMethod("Attach").Invoke(null, null);
        Check(Convert.ToBoolean(recorder.GetProperty("IsAttached").GetValue(null, null)), "usage recorder attaches idempotently when explicitly enabled");
        recorder.GetMethod("Detach").Invoke(null, null); recorder.GetMethod("Detach").Invoke(null, null);
        Check(!Convert.ToBoolean(recorder.GetProperty("IsAttached").GetValue(null, null)), "usage recorder detaches idempotently");
        catalog.GetMethod("SetUsageTracking").Invoke(null, new object[] { false });
    }

    private static void VerifyRevisionGuard()
    {
        var assembly = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"));
        var type = assembly.GetType("AutoCAD.AI.Assistant.Services.CadRevisionGuard", true);
        var document = AcApplication.DocumentManager.MdiActiveDocument;
        using (var guard = (IDisposable)Activator.CreateInstance(type, new object[] { document }))
        {
            type.GetMethod("Verify").Invoke(guard, null);
            Check(true, "unchanged drawing passes revision guard");
            Run("{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5}]}");
            var rejected = false;
            try { type.GetMethod("Verify").Invoke(guard, null); }
            catch (TargetInvocationException ex) { rejected = ex.InnerException is InvalidOperationException; }
            Check(rejected, "drawing edit invalidates waiting AI result");
        }
        var oldUnits = document.Database.Insunits;
        using (var guard = (IDisposable)Activator.CreateInstance(type, new object[] { document }))
        {
            document.Database.Insunits = UnitsValue.Meters;
            var rejected = false;
            try { type.GetMethod("Verify").Invoke(guard, null); } catch (TargetInvocationException) { rejected = true; }
            Check(rejected, "drawing unit change invalidates waiting AI result");
        }
        document.Database.Insunits = oldUnits;
    }

    private void VerifyCurvedSection()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var before = Count();
        var commands = new object[] {
            new { type="line", layer="ARC_TEST", pairs=true, points=new[]{new[]{0,20},new[]{20,20},new[]{20,40},new[]{40,40}} },
            new { type="ellipse", layer="ARC_TEST", center=new[]{500,200}, major=90, ratio=2.0/3, startParam=180, endParam=240 },
            new { type="ellipse", layer="ARC_TEST", center=new[]{500,400}, major=90, ratio=0.5, rotation=30 },
            new { type="hatch", layer="ARC_TEST", pattern="ANSI31", spacing=30, points=new[]{new[]{0,0},new[]{400,0},new[]{400,200},new[]{0,200}},
                bulges=new[]{0,1,0,0}, holes=new[]{new[]{new[]{100,20},new[]{160,20},new[]{160,180},new[]{100,180}}} },
            new { type="dimradius", layer="ARC_TEST", center=new[]{300,-300}, radius=300, angle=135, value=300 },
            new { type="dimdiameter", layer="ARC_TEST", center=new[]{400,100}, radius=100, angle=-30, value=200 },
            new { type="dimlinear", layer="ARC_TEST", p1=new[]{100,20}, p2=new[]{160,20}, position=new[]{130,-50},
                textPosition=new[]{210,-80}, value=60 }
        };
        var plan = new JavaScriptSerializer().Serialize(new { sourceUnit="cm", coordinateUnit="source", commands=commands });
        Check(Run(plan) != null && Count() == before+8, "curved hatch, ellipses, line pairs and polar dimensions commit together");
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            Hatch hatch = null; RadialDimension radial = null; DiametricDimension diameter = null; RotatedDimension linear = null;
            var lines = new List<Line>();
            Ellipse arc = null;
            foreach (ObjectId id in space)
            {
                var entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.Layer != "ARC_TEST") continue;
                if (entity is Line) lines.Add((Line)entity);
                if (entity is Ellipse && !((Ellipse)entity).Closed) arc = (Ellipse)entity;
                if (entity is Hatch) hatch = (Hatch)entity;
                if (entity is RadialDimension) radial = (RadialDimension)entity;
                if (entity is DiametricDimension) diameter = (DiametricDimension)entity;
                if (entity is RotatedDimension) linear = (RotatedDimension)entity;
            }
            Check(hatch != null && hatch.NumberOfLoops == 2 && Math.Abs(hatch.Area - 7040000 - 500000*Math.PI) < 0.01,
                "native hatch area includes the true semicircle minus the hole");
            Check(lines.Count == 2 && lines.TrueForAll(l => Math.Abs(l.Length - 200) < 1e-7
                && Math.Abs(l.StartPoint.Y - l.EndPoint.Y) < 1e-7), "paired line batch creates exactly two separate horizontal segments");
            Check(arc != null && arc.StartPoint.DistanceTo(new Point3d(4100,2000,0)) < 1e-6
                && arc.EndPoint.DistanceTo(new Point3d(4550,2000-300*Math.Sqrt(3),0)) < 1e-6,
                "native ellipse endpoints follow parametric angles instead of radial angles");
            Check(radial != null && Math.Abs(radial.Measurement-300)<1e-7 && Math.Abs(radial.ChordPoint.X-(3000-3000/Math.Sqrt(2)))<1e-7
                && diameter != null && Math.Abs(diameter.Measurement-200)<1e-7, "native radius and diameter preserve oblique endpoints");
            Check(linear != null && Math.Abs(linear.Measurement-60)<1e-7 && linear.TextPosition.DistanceTo(new Point3d(2100,-800,0))<1e-6
                && Math.Abs(linear.DimLinePoint.Y+500)<1e-6, "moving native text preserves the dimension line and reading");
        }
    }

    private void VerifyPointHatches()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        var originalDimscale = db.Dimscale;
        var before = Count();
        var plan = "{\"sourceUnit\":\"cm\",\"coordinateUnit\":\"source\",\"commands\":[{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":100},{\"type\":\"hatch\",\"pattern\":\"DOTS\",\"pointSpacing\":2,\"points\":[[4000,0],[4100,0],[4100,100],[4000,100]],\"holes\":[[[4020,20],[4080,20],[4080,80],[4020,80]]]},{\"type\":\"setvar\",\"name\":\"DIMSCALE\",\"value\":0.5},{\"type\":\"hatch\",\"pattern\":\"AR-SAND\",\"pointSpacing\":2,\"angle\":37,\"points\":[[4200,0],[4300,0],[4300,100],[4200,100]]}]}";
        try
        {
            Check(Run(plan) != null && Count() == before + 2, "DOTS and rotated AR-SAND execute with source-unit area-equivalent point spacing");
            var receipt = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(LastReceipt));
            var records = (object[])receipt["objects"];
            var valid = records.Length == 2;
            foreach (Dictionary<string, object> record in records)
                valid &= Math.Abs(Convert.ToDouble(record["point_spacing_mm"]) - 20) < 1e-8
                    && Math.Abs(Convert.ToDouble(record["point_density_per_mm2"]) - .0025) < 1e-10;
            Check(valid, "native point-density receipt measures 20mm spacing for both pattern families and rotation");
            Check(db.Dimscale == .5 && valid, "explicit point spacing stays physical across DIMSCALE changes");
            var first = (Dictionary<string, object>)records[0];
            Check(Convert.ToInt32(first["loops"]) == 2 && Math.Abs(Convert.ToDouble(first["area_mm2"]) - 640000) < 1e-6
                && Math.Abs(Convert.ToDouble(first["estimated_pattern_points"]) - 1600) < 1e-6,
                "point-density estimate subtracts the native empty hole and records symbol rate rather than exact clipped count");
        }
        finally { AcApplication.SetSystemVariable("DIMSCALE", originalDimscale); }
        before = Count();
        Check(Run("{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5},{\"type\":\"hatch\",\"pattern\":\"DOTS\",\"pointSpacing\":0.01,\"points\":[[0,0],[1000,0],[1000,1000],[0,1000]]}]}") == null
            && Count() == before, "excessive actual point rate rejects the entire native batch");
        Check(Run("{\"commands\":[{\"type\":\"circle\",\"center\":[0,0],\"radius\":5},{\"type\":\"hatch\",\"pattern\":\"ANSI31\",\"pointSpacing\":20,\"points\":[[0,0],[100,0],[100,100],[0,100]]}]}") == null
            && Count() == before, "line hatches cannot silently ignore a requested point spacing");
    }

    [CommandMethod("AIGUARDCAPTURE")]
    public void CaptureGuard()
    {
        var type = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL")).GetType("AutoCAD.AI.Assistant.Services.CadRevisionGuard", true);
        WaitingGuard = (IDisposable)Activator.CreateInstance(type, new object[] { AcApplication.DocumentManager.MdiActiveDocument });
    }
    [CommandMethod("AIGUARDMOVE")]
    public void MoveExisting()
    {
        var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                var circle = tr.GetObject(id, OpenMode.ForWrite) as Circle;
                if (circle != null) { circle.Center = circle.Center + new Autodesk.AutoCAD.Geometry.Vector3d(1, 0, 0); break; }
            }
            tr.Commit();
        }
    }
    [CommandMethod("AIGUARDVERIFY")]
    public void VerifyWaiting()
    {
        var rejected = false;
        try { WaitingGuard.GetType().GetMethod("Verify").Invoke(WaitingGuard, null); }
        catch (TargetInvocationException ex) { rejected = ex.InnerException is InvalidOperationException; }
        finally { WaitingGuard.Dispose(); WaitingGuard = null; }
        Check(rejected, "existing object edit across commands invalidates waiting AI result");
    }

    [CommandMethod("AIGUARDPAN")]
    public void PanOnly()
    {
        var editor = AcApplication.DocumentManager.MdiActiveDocument.Editor;
        using (var view = editor.GetCurrentView())
        {
            view.CenterPoint = new Autodesk.AutoCAD.Geometry.Point2d(view.CenterPoint.X + 20, view.CenterPoint.Y + 30);
            view.Width *= 1.1; view.Height *= 1.1; editor.SetCurrentView(view);
        }
    }
    [CommandMethod("AIGUARDSTABLE")]
    public void VerifyViewOnly()
    {
        var accepted = false;
        try { WaitingGuard.GetType().GetMethod("Verify").Invoke(WaitingGuard, null); accepted = true; }
        finally { WaitingGuard.Dispose(); WaitingGuard = null; }
        Check(accepted, "view-only pan and zoom does not invalidate waiting AI result");
    }

    [CommandMethod("AIEMPTY")]
    public void AssertEmpty() { Check(Count() == 0, "single U removes entire AIPLAN batch"); }

    [CommandMethod("AICOUNT")]
    public void ReportCount() { Results.Add(new { test = "entity count", count = Count() }); Save(); }

    [CommandMethod("AIREPRO")]
    public void Reproduce()
    {
        try
        {
            var plan = File.ReadAllText(Environment.GetEnvironmentVariable("CADAI_REPRO_PLAN"));
            Check(Run(plan) != null, "source plan executed");
            var db = AcApplication.DocumentManager.MdiActiveDocument.Database;
            var dimensions = new List<object>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var space = (BlockTableRecord)tr.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    var dim = tr.GetObject(id, OpenMode.ForRead) as Dimension;
                    if (dim != null) dimensions.Add(new { type = dim.GetType().Name, measurement = dim.Measurement,
                        unit_factor = dim.Dimlfac, text = dim.DimensionText, color = dim.ColorIndex });
                }
            }
            var target = Environment.GetEnvironmentVariable("CADAI_REPRO_OUTPUT");
            db.SaveAs(target + ".dwg", DwgVersion.Current);
            db.DxfOut(target + ".dxf", 16, DwgVersion.AC1027);
            Results.Add(new { test = "reproduction", entities = Count(), dimensions = dimensions });
            Save();
        }
        catch (System.Exception ex) { Results.Add(new { error = ex.Message }); Save(); }
    }
}
