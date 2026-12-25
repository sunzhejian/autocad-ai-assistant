using System;
using System.Collections.Generic;
using System.Threading;
using System.Web.Script.Serialization;

namespace AutoCAD.AI.Assistant.Services
{
    /// <summary>Pure-data preflight, safe to run off the CAD thread. One execution only.</summary>
    internal sealed class PreparedCadPlan
    {
        public string Json { get; private set; }
        public Dictionary<string, double> FinalModelDimensionSizes { get; private set; }
        private Dictionary<string, object> _root;
        private int _claimed;
        private PreparedCadPlan() { }
        public static PreparedCadPlan Create(string json)
        {
            bool anchorsChanged, modelDimensionLengths;
            var errors = new List<string>();
            var root = CadPlanValidator.ParseValidated(json, errors, out anchorsChanged);
            if (errors.Count > 0) throw new InvalidOperationException("计划校验失败：" + String.Join("\n", errors.ToArray()));
            // Reuse the already resolved tree. Validate the exact serialized bytes to be
            // replayed whenever source units or anchor shorthand changed the plan.
            if (CadPlanNormalizer.NormalizeInPlace(root, out modelDimensionLengths) || anchorsChanged)
            {
                json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Serialize(root);
                bool changedAgain;
                root = CadPlanValidator.ParseValidated(json, errors, out changedAgain);
                if (errors.Count > 0) throw new InvalidOperationException("单位换算后校验失败：" + String.Join("\n", errors.ToArray()));
                if (changedAgain) throw new InvalidOperationException("标注端点展开后仍有未解析简写。");
            }
            var sizes = CadDimensionSizing.Prepare((object[])root["commands"], modelDimensionLengths);
            return new PreparedCadPlan { Json = json, _root = root, FinalModelDimensionSizes = sizes };
        }
        public Dictionary<string, object> Claim()
        {
            if (Interlocked.Exchange(ref _claimed, 1) != 0) throw new InvalidOperationException("该预检计划已经执行，请重新预检。");
            var root = _root; _root = null; return root;
        }
    }
}
