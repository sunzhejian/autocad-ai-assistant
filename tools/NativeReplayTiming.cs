using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using App = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(NativeReplayTiming))]
public sealed class NativeReplayTiming
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };

    [CommandMethod("AIREPLAYTIME")]
    public void TimePlan()
    {
        var output = Environment.GetEnvironmentVariable("CADAI_BENCH_RESULT");
        if (String.IsNullOrEmpty(output)) return;
        try
        {
            var db = App.DocumentManager.MdiActiveDocument.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var model = (BlockTableRecord)tr.GetObject(blocks[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model) throw new InvalidOperationException("Replay needs an empty model space.");
            }
            var assembly = Assembly.LoadFrom(Environment.GetEnvironmentVariable("CADAI_PLUGIN_DLL"));
            var plan = File.ReadAllText(Environment.GetEnvironmentVariable("CADAI_BENCH_PLAN"));
            var executor = assembly.GetType("AutoCAD.AI.Assistant.Services.CadDrawingExecutor", true);
            var instance = Activator.CreateInstance(executor, true);
            var create = assembly.GetType("AutoCAD.AI.Assistant.Services.PreparedCadPlan", true).GetMethod("Create");
            var execute = executor.GetMethod("ExecutePrepared", BindingFlags.NonPublic | BindingFlags.Instance);
            var watch = Stopwatch.StartNew();
            var prepared = create.Invoke(null, new object[] { plan });
            var prepare = watch.Elapsed.TotalMilliseconds;
            var args = new object[] { prepared, null };
            var success = execute.Invoke(instance, args);
            var total = watch.Elapsed.TotalMilliseconds;
            if (success == null) throw new InvalidOperationException(Convert.ToString(args[1]));
            var path = Convert.ToString(executor.GetProperty("LastReceiptPath").GetValue(instance, null));
            var result = (Dictionary<string, object>)Json.DeserializeObject(File.ReadAllText(path));
            if (!Object.Equals(result["native_checks_passed"], true) || !Object.Equals(result["readback_checks_passed"], true))
                throw new InvalidOperationException("Native checks failed.");
            File.AppendAllText(output, Json.Serialize(new {
                prepare_ms = prepare, execute_ms = total - prepare, total_ms = total,
                entities = ((object[])result["objects"]).Length, dimensions = result["dimensions"],
                hatches = result["hatches"], compared = result["readback_compared"], hash = result["plan_sha256"]
            }) + Environment.NewLine);
        }
        catch (System.Exception ex)
        {
            File.AppendAllText(output, Json.Serialize(new { error = ex.GetBaseException().Message }) + Environment.NewLine);
        }
    }
}
