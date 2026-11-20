using System;
using System.Collections.Generic;
using System.Globalization;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>
    /// 执行前的纯逻辑准备：图框出图比例解析与逐指令比例因子标记。
    /// 不依赖 AutoCAD 宿主，可离线回归；由 CadDrawingExecutor 在事务内调用。
    /// </summary>
    internal static class CadExecutionPrep
    {
        /// <summary>解析出图比例：支持 1:100、1∶100、100；返回放大倍数。</summary>
        internal static double FrameScale(Dictionary<string, object> command)
        {
            var raw = Text(command, "scale").Replace(" ", string.Empty)
                .Replace("：", ":").Replace("∶", ":");
            if (raw.Length == 0) return 1.0;

            var colon = raw.IndexOf(':');
            if (colon > 0)
            {
                double front;
                double back;
                if (!double.TryParse(raw.Substring(0, colon), NumberStyles.Float, CultureInfo.InvariantCulture, out front)) return 1.0;
                if (!double.TryParse(raw.Substring(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out back)) return 1.0;
                if (front <= 0 || back <= 0) return 1.0;
                return ClampScale(back / front);
            }

            double value;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0) return ClampScale(value);
            return 1.0;
        }

        private static double ClampScale(double value)
        {
            if (value < 0.2) return 0.2;
            if (value > 2000) return 2000;
            return value;
        }

        /// <summary>为尺寸指令标记源单位换算因子；角度尺寸与长度单位无关，恒为 1。块内递归。</summary>
        internal static void PrepareDimensionUnits(object[] commands, double factor)
        {
            foreach (Dictionary<string, object> c in commands)
            {
                var type = Text(c, "type").ToLowerInvariant();
                if (type == "block") PrepareDimensionUnits((object[])c["commands"], factor);
                else if (type.StartsWith("dim", StringComparison.Ordinal)) c["_dimensionFactor"] = type == "dimangular" ? 1 : factor;
            }
        }

        /// <summary>为几何指令标记线型比例因子；块内递归，与尺寸单位因子作用域一致。</summary>
        internal static void PrepareLinetypes(object[] commands, double factor)
        {
            foreach (Dictionary<string, object> command in commands)
            {
                var type = Text(command, "type").ToLowerInvariant();
                if (type == "block") { PrepareLinetypes((object[])command["commands"], factor); continue; }
                switch (type)
                {
                    case "line": case "polyline": case "rect": case "rectangle": case "ngon": case "polygon":
                    case "circle": case "arc": case "ellipse": case "spline":
                        command["_linetypeFactor"] = factor; break;
                }
            }
        }

        private static string Text(Dictionary<string, object> command, string key)
        {
            if (!command.ContainsKey(key) || command[key] == null) return string.Empty;
            return Convert.ToString(command[key]).Trim();
        }
    }
}
