using System;
using System.Linq;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // 타 모드 목록으로 만든 설계도의 건강 데이터만 정리한다. 실제 세이브의 참조는 변경하지 않는다.
    internal static class ImportedPawnHealth
    {
        [ThreadStatic] private static int depth;

        internal static void Register(Harmony harmony)
        {
            if (!ModsConfig.IsActive(RealRuinsBridge.PackageId)) return;
            Type type = AccessTools.TypeByName("RealRuins.PawnRestoreUtility");
            MethodInfo method = type?.GetMethod("RestorePawnHealth",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null, new[] { typeof(XmlNode), typeof(Pawn) }, null);
            if (method != null)
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(ImportedPawnHealth), nameof(FilterMissingDefs)));
        }

        internal static Scope BeginImport()
        {
            depth++;
            return default;
        }

        internal readonly struct Scope : IDisposable
        {
            public void Dispose() => depth--;
        }

        private static void FilterMissingDefs(XmlNode __0)
        {
            if (depth == 0 || __0 == null) return;
            var hediffs = __0.SelectSingleNode("saveable[@Class='Pawn_HealthTracker']/hediffSet/hediffs");
            if (hediffs == null) return;
            foreach (XmlNode hediff in hediffs.SelectNodes("li").Cast<XmlNode>().ToList())
            {
                var chemical = hediff["chemical"]?.InnerText;
                if (!chemical.NullOrEmpty() && chemical != "null" &&
                    DefDatabase<ChemicalDef>.GetNamedSilentFail(chemical) == null)
                {
                    hediffs.RemoveChild(hediff);
                    continue;
                }
                foreach (XmlNode gene in hediff.SelectNodes(".//genes/li[not(*)]").Cast<XmlNode>().ToList())
                {
                    string name = gene.InnerText;
                    if (!name.NullOrEmpty() && !name.StartsWith("Gene_", StringComparison.Ordinal) &&
                        DefDatabase<GeneDef>.GetNamedSilentFail(name) == null)
                        gene.ParentNode.RemoveChild(gene);
                }
            }
        }
    }
}
