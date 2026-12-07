using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Yuudong2Mod
{
    // Unlimited Threat Scale 포팅.
    // - 사용자 지정 난이도의 위협 배율을 슬라이더(최대 500%) 대신 숫자로 원하는 만큼 넣는다.
    // - 바닐라는 기본 위협 점수를 10000에서 자른다. 그 상한을 바꾸거나 없앤다.
    // - 바닐라는 재산이 위협 점수에 더해지는 곡선을 재산 100만에서 멈춘다. 그 뒤로도 마지막 기울기대로 계속 늘게 한다.
    // - 무리 구성(PawnGroupMaker: 습격, 상단, 방문객, 정착지 수비대 모두)의 최대 점수 제한을 무시한다.
    public static class UnlimitedThreatScaleUtility
    {
        public const int MinThreatPointsCap = 35;

        public static float ThreatPointsCap()
        {
            Yuudong2Settings s = Yuudong2Settings.Current;
            return s.uncapThreatPoints ? float.MaxValue : Mathf.Max(MinThreatPointsCap, s.threatPointsCap);
        }

        // 재산 곡선을 읽는 자리에서 부른다. 상한 해제를 켜면 마지막 점을 넘는 재산은 마지막 두 점의 기울기대로 늘린다.
        public static float EvaluateWealthCurve(SimpleCurve curve, float x)
        {
            List<CurvePoint> points = curve.Points;
            if (!Yuudong2Settings.Current.uncapWealthCurves || points.Count < 2 || x <= points[points.Count - 1].x)
            {
                return curve.Evaluate(x);
            }
            CurvePoint last = points[points.Count - 1];
            CurvePoint before = points[points.Count - 2];
            float rate = (last.y - before.y) / (last.x - before.x);
            return last.y + (x - last.x) * rate;
        }

        public static float PointsForMaxCheck(PawnGroupMakerParms parms)
        {
            return 0f;
        }

        // 입력 중인 글자. 프레임마다 값에서 다시 만들면 지우고 새로 칠 수 없어 따로 들고 있는다.
        private static string scaleBuffer;
        private static int lastScalePercent = int.MinValue;
        private static string capBuffer;

        // forceCustom: 모드 설정 창에서 바꿀 때. 사용자 지정 난이도가 아니면 바꾼 배율이 저장되지 않으므로 사용자 지정으로 바꾼다.
        public static void DrawThreatScale(Listing_Standard listing, ref float value, bool forceCustom)
        {
            int percent = (int)GenMath.RoundTo(value * 100f, 1f);
            if (percent != lastScalePercent)
            {
                scaleBuffer = null;
            }
            listing.Label("Difficulty_ThreatScale_Label".Translate() + ": " + value.ToStringByStyle(ToStringStyle.PercentZero, ToStringNumberSense.Absolute), -1f, "Difficulty_ThreatScale_Info".Translate());
            int before = percent;
            listing.IntEntry(ref percent, ref scaleBuffer, 10);
            if (percent != before)
            {
                value = GenMath.RoundTo(Mathf.Max(0, percent) / 100f, 0.01f);
                if (forceCustom && Find.Storyteller != null)
                {
                    Find.Storyteller.difficultyDef = DefDatabase<DifficultyDef>.AllDefsListForReading.FirstOrDefault(d => d.isCustom) ?? Find.Storyteller.difficultyDef;
                }
            }
            lastScalePercent = (int)GenMath.RoundTo(value * 100f, 1f);
        }

        public static void DrawSettings(Rect rect, Yuudong2Settings s)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(rect);
            if (Current.ProgramState == ProgramState.Playing && Find.Storyteller?.difficulty != null)
            {
                DrawThreatScale(listing, ref Find.Storyteller.difficulty.threatScale, forceCustom: true);
            }
            else
            {
                listing.Label("Yuudong2.UnlimitedThreatScale.ScaleInGame".Translate());
            }
            listing.CheckboxLabeled("Yuudong2.UnlimitedThreatScale.Uncap".Translate(), ref s.uncapThreatPoints, "Yuudong2.UnlimitedThreatScale.Uncap.Desc".Translate());
            if (!s.uncapThreatPoints)
            {
                listing.Label("Yuudong2.UnlimitedThreatScale.Cap".Translate());
                listing.IntEntry(ref s.threatPointsCap, ref capBuffer, 100);
                s.threatPointsCap = Mathf.Max(MinThreatPointsCap, s.threatPointsCap);
            }
            listing.CheckboxLabeled("Yuudong2.UnlimitedThreatScale.UncapWealth".Translate(), ref s.uncapWealthCurves, "Yuudong2.UnlimitedThreatScale.UncapWealth.Desc".Translate());
            listing.End();
        }
    }

    [HarmonyPatchCategory(Features.UnlimitedThreatScale)]
    [HarmonyPatch(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultThreatPointsNow))]
    internal static class StorytellerUtility_DefaultThreatPointsNow_UnlimitedThreatScale_Patch
    {
        private static readonly string[] CurveNames = { "PointsPerWealthCurve", "PointsPerColonistByWealthCurve", "PointsFactorForColonyMechsCurve", "PointsFactorForColonySubhumanCurve" };

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            HashSet<FieldInfo> curves = new HashSet<FieldInfo>();
            foreach (string name in CurveNames)
            {
                FieldInfo field = AccessTools.Field(typeof(StorytellerUtility), name);
                if (field != null)
                {
                    curves.Add(field);
                }
            }
            MethodInfo evaluate = AccessTools.Method(typeof(SimpleCurve), nameof(SimpleCurve.Evaluate));
            MethodInfo evaluateWealth = AccessTools.Method(typeof(UnlimitedThreatScaleUtility), nameof(UnlimitedThreatScaleUtility.EvaluateWealthCurve));
            MethodInfo cap = AccessTools.Method(typeof(UnlimitedThreatScaleUtility), nameof(UnlimitedThreatScaleUtility.ThreatPointsCap));

            bool curvePending = false;
            int curvesDone = 0;
            bool capDone = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldsfld && instruction.operand is FieldInfo field && curves.Contains(field))
                {
                    curvePending = true;
                }
                else if (curvePending && instruction.Calls(evaluate))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = evaluateWealth;
                    curvePending = false;
                    curvesDone++;
                }
                else if (!capDone && instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float value && value == 10000f)
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = cap;
                    capDone = true;
                }
                yield return instruction;
            }
            if (!capDone || curvesDone < CurveNames.Length)
            {
                Log.Error($"[Yuudong2Mod] 위협 배율 무제한: 위협 점수 계산(StorytellerUtility.DefaultThreatPointsNow)에서 상한(찾음 {capDone})이나 재산 곡선({curvesDone}/{CurveNames.Length})을 찾지 못했습니다. 게임이 바뀌었는지 확인하세요.");
            }
        }
    }

    [HarmonyPatchCategory(Features.UnlimitedThreatScale)]
    [HarmonyPatch(typeof(PawnGroupMaker), nameof(PawnGroupMaker.CanGenerateFrom))]
    internal static class PawnGroupMaker_CanGenerateFrom_UnlimitedThreatScale_Patch
    {
        // 첫 비교(parms.points > maxTotalPoints)만 바꾼다.
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo points = AccessTools.Field(typeof(PawnGroupMakerParms), nameof(PawnGroupMakerParms.points));
            MethodInfo replacement = AccessTools.Method(typeof(UnlimitedThreatScaleUtility), nameof(UnlimitedThreatScaleUtility.PointsForMaxCheck));
            bool done = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!done && instruction.LoadsField(points))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    done = true;
                }
                yield return instruction;
            }
            if (!done)
            {
                Log.Error("[Yuudong2Mod] 위협 배율 무제한: 무리 구성(PawnGroupMaker.CanGenerateFrom)에서 최대 점수 비교를 찾지 못했습니다. 게임이 바뀌었는지 확인하세요.");
            }
        }
    }

    // 사용자 지정 난이도 화면의 위협 배율 슬라이더를 숫자 입력으로 바꾼다.
    [HarmonyPatchCategory(Features.UnlimitedThreatScale)]
    [HarmonyPatch(typeof(StorytellerUI), "DrawCustomDifficultySlider",
        new[] { typeof(Listing_Standard), typeof(string), typeof(float), typeof(ToStringStyle), typeof(ToStringNumberSense), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(float) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Ref, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal })]
    internal static class StorytellerUI_DrawCustomDifficultySlider_UnlimitedThreatScale_Patch
    {
        private static bool Prefix(Listing_Standard listing, string optionName, ref float value)
        {
            if (optionName != "threatScale")
            {
                return true;
            }
            UnlimitedThreatScaleUtility.DrawThreatScale(listing, ref value, forceCustom: false);
            return false;
        }
    }
}
