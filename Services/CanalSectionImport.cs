using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Application;

namespace AutoCAD.AI.Assistant.Services
{
    internal static class CanalSectionImport
    {
        internal static void Run(Document document)
        {
            if (document == null) return;
            var editor = document.Editor;
            try
            {
                if (document.Database.Insunits != UnitsValue.Millimeters && ContainsModelEntities(document.Database))
                    throw new InvalidOperationException("当前图形已有图元且单位不是毫米。请新建毫米图形，或先核对并转换当前图形的单位。");
                var path = SelectFile(editor);
                if (path == null) return;
                var level = editor.GetDouble(new PromptDoubleOptions("\n水面高程（米，回车只画断面）: ")
                    { AllowNone = true, AllowNegative = true, AllowZero = true });
                if (level.Status != PromptStatus.OK && level.Status != PromptStatus.None) return;
                var plan = ReadPlan(path, level.Status == PromptStatus.OK ? (double?)level.Value : null);
                string message;
                var result = new CadDrawingExecutor().Execute(plan, out message);
                editor.WriteMessage("\n" + (result == null ? "渠道断面导入失败：" : "渠道断面已导入。") + message + "\n");
            }
            catch (Exception ex) { editor.WriteMessage("\n渠道断面导入失败：" + ex.Message + "\n"); }
        }

        private static bool ContainsModelEntities(Database db)
        {
            using (var transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                var space = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in space) return true;
                return false;
            }
        }

        private static string SelectFile(Editor editor)
        {
            PromptResult result;
            if (CadStartupUi.IsDesktopHost && Convert.ToInt32(AcApplication.GetSystemVariable("FILEDIA")) != 0
                && (Convert.ToInt32(AcApplication.GetSystemVariable("CMDACTIVE")) & 4) == 0)
                result = editor.GetFileNameForOpen(new PromptOpenFileOptions("\n选择渠道横断面测点 CSV")
                    { Filter = "测点 CSV (*.csv)|*.csv" });
            else
                result = editor.GetString(new PromptStringOptions("\n测点 CSV 文件路径: ") { AllowSpaces = true });
            return result.Status == PromptStatus.OK ? result.StringResult.Trim().Trim('"') : null;
        }

        private static string ReadPlan(string csv, double? level)
        {
            var path = Path.GetFullPath(csv);
            if (!File.Exists(path)) throw new FileNotFoundException("找不到测点 CSV 文件。", path);
            var folder = Path.GetDirectoryName(typeof(CanalSectionImport).Assembly.Location);
            var worker = Path.Combine(folder, "canal_section_plan.py");
            if (!File.Exists(worker)) throw new FileNotFoundException("缺少渠道断面组件，请重新安装插件。", worker);
            var python = Environment.GetEnvironmentVariable("CADAI_PYTHON");
            var args = "-I -S -X utf8 " + PdfSourceService.Quote(worker) + " --stdout"
                + (level.HasValue ? " --water-level-m=" + level.Value.ToString("R", CultureInfo.InvariantCulture) : "")
                + " -- " + PdfSourceService.Quote(path);
            var start = new ProcessStartInfo(String.IsNullOrWhiteSpace(python) ? "python" : python, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var process = new Process { StartInfo = start })
            {
                try { process.Start(); }
                catch (Win32Exception ex)
                { throw new InvalidOperationException("无法启动 Python 3，请检查安装或设置 CADAI_PYTHON。", ex); }
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15000))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    throw new TimeoutException("读取测点超过 15 秒，请检查 CSV 文件和本地 Python。");
                }
                var detail = error.GetAwaiter().GetResult().Trim();
                if (process.ExitCode != 0)
                    throw new InvalidDataException(detail.Length == 0 ? "读取 CSV 失败，请检查文件和本地 Python 3。" : detail);
                return output.GetAwaiter().GetResult();
            }
        }
    }
}
