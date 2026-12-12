using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Yuudong2Mod
{
    // 작업 지시서 도구. Better Workbench Management(BWM)를 빼고 쓸모 있던 것만 간단하게 다시 만들었다.
    //  - 함께 셀 물건: "X개가 될 때까지"를 셀 때 다른 물건도 같이 센다(예: 일반 식사 목표에 고급 식사도 포함). 지시서 설정 창 왼쪽 아래 버튼 하나.
    //  - 지시서 설정 창 오른쪽 위 ◀ ▶: 같은 작업대의 이전·다음 지시서로 바로 넘어간다.
    //  - 작업대 지시서 탭의 "모두 복사 / 모두 붙여넣기": 작업대 하나의 지시서를 통째로 다른 작업대에 옮긴다.
    //  - "멈췄다가 다시 시작" 목표는 남은 개수 옆에 다시 시작할 개수를 (5) 3/10처럼 보여 준다.
    //  - 작업대·저장 구역을 고르면 지시서·저장 탭을 바로 연다(세부 설정에서 끌 수 있다).
    // BWM에서 뺀 것: 지시서 연결(작업대 연결이 대신한다), 작업대 단위 작업자 제한, 바닥에 내려놓기 기본값, 끌어서 순서 바꾸기,
    // 지시서 이름(바닐라 이름 바꾸기로 옮긴다), 자리 비운 정착민 세기(바닐라 "장착 중인 것 포함"을 장착 부위 세기 기능이 어디에 있든 센다).
    // 저장: 함께 셀 물건은 BWM과 같은 이름(productFilter)으로 지시서 안에 저장해 기존 세이브를 이어받는다. BWM 이름(name)은 바닐라 이름으로 옮긴다.
    public static class BillToolsUtility
    {
        public static bool AutoOpenTab = true;

        private class Extra
        {
            public ThingFilter alsoCount;
        }

        private static readonly ConditionalWeakTable<Bill_Production, Extra> extras = new ConditionalWeakTable<Bill_Production, Extra>();

        // 기능을 꺼도 기존 지시서의 필터가 저장·복제되도록 별도 카테고리로 둔다.
        public const string StorageCategory = "Yuudong2.BillStorage";

        // 이전 정착민 제한과 저장 구역을 다른 게임에 붙여넣지 않는다.
        private static readonly ConditionalWeakTable<Game, List<Bill>> clipboards = new();
        private static List<Bill> Clipboard => clipboards.GetOrCreateValue(Current.Game);

        public static ThingFilter AlsoCount(Bill_Production bill)
        {
            return bill != null && extras.TryGetValue(bill, out Extra extra) ? extra.alsoCount : null;
        }

        public static void SetAlsoCount(Bill_Production bill, ThingFilter filter)
        {
            if (filter == null || filter.AllowedDefCount == 0)
            {
                extras.Remove(bill);
                return;
            }

            extras.GetOrCreateValue(bill).alsoCount = filter;
        }

        public static void CopyAlsoCount(Bill_Production from, Bill_Production to)
        {
            ThingFilter source = AlsoCount(from);
            if (source == null)
            {
                SetAlsoCount(to, null);
                return;
            }

            ThingFilter copy = new ThingFilter();
            copy.CopyAllowancesFrom(source);
            SetAlsoCount(to, copy);
        }

        public static bool CanAlsoCount(Bill_Production bill)
        {
            return bill.repeatMode == BillRepeatModeDefOf.TargetCount && bill.recipe?.WorkerCounter != null && bill.recipe.WorkerCounter.CanCountProducts(bill);
        }

        // 바닐라 CountProducts와 같은 규칙으로 다른 물건 하나를 센다.
        public static int CountDef(RecipeWorkerCounter counter, Bill_Production bill, ThingDef def)
        {
            Map map = bill.Map;
            if (map == null)
            {
                return 0;
            }

            ISlotGroup include = bill.GetIncludeSlotGroup();
            bool plain = def.CountAsResource && !bill.includeEquipped && (bill.includeTainted || !def.IsApparel || !def.apparel.careIfWornByCorpse) && include == null
                && bill.hpRange.min == 0f && bill.hpRange.max == 1f && bill.qualityRange.min == QualityCategory.Awful && bill.qualityRange.max == QualityCategory.Legendary && !bill.limitToAllowedStuff;
            if (plain)
            {
                return map.resourceCounter.GetCount(def) + Carried(counter, bill, def, map);
            }

            int count = 0;
            if (include == null)
            {
                count += CountIn(map.listerThings.ThingsOfDef(def), counter, bill, def);
                if (def.Minifiable)
                {
                    List<Thing> minified = map.listerThings.ThingsInGroup(ThingRequestGroup.MinifiedThing);
                    for (int i = 0; i < minified.Count; i++)
                    {
                        if (minified[i] is MinifiedThing box && counter.CountValidThing(box.InnerThing, bill, def))
                        {
                            count += box.stackCount * box.InnerThing.stackCount;
                        }
                    }
                }

                count += Carried(counter, bill, def, map);
                foreach (IHaulSource source in map.haulDestinationManager.AllHaulSourcesListForReading)
                {
                    count += CountIn(source.GetDirectlyHeldThings(), counter, bill, def);
                }
            }
            else
            {
                foreach (Thing held in include.HeldThings)
                {
                    Thing inner = held.GetInnerIfMinified();
                    if (counter.CountValidThing(inner, bill, def))
                    {
                        count += inner.stackCount;
                    }
                }
            }

            if (bill.includeEquipped)
            {
                foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
                {
                    count += CountIn(pawn.equipment.AllEquipmentListForReading, counter, bill, def);
                    count += CountIn(pawn.apparel.WornApparel, counter, bill, def);
                    count += CountIn(pawn.inventory.innerContainer, counter, bill, def);
                }
            }

            return count;
        }

        private static int CountIn<T>(IList<T> things, RecipeWorkerCounter counter, Bill_Production bill, ThingDef def) where T : Thing
        {
            int count = 0;
            for (int i = 0; i < things.Count; i++)
            {
                if (counter.CountValidThing(things[i], bill, def))
                {
                    count += things[i].stackCount;
                }
            }

            return count;
        }

        private static int CountIn(ThingOwner things, RecipeWorkerCounter counter, Bill_Production bill, ThingDef def)
        {
            int count = 0;
            for (int i = 0; i < things.Count; i++)
            {
                if (counter.CountValidThing(things[i], bill, def))
                {
                    count += things[i].stackCount;
                }
            }

            return count;
        }

        private static int Carried(RecipeWorkerCounter counter, Bill_Production bill, ThingDef def, Map map)
        {
            int count = 0;
            foreach (Pawn pawn in map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer))
            {
                Thing carried = pawn.carryTracker?.CarriedThing;
                if (carried != null && counter.CountValidThing(carried.GetInnerIfMinified(), bill, def))
                {
                    count += carried.stackCount;
                }
            }

            return count;
        }

        // 모두 복사: 그때의 지시서를 복제해 둔다(원본을 지우거나 고쳐도 붙여넣는 내용은 그대로).
        public static void CopyAll(Building_WorkTable bench)
        {
            List<Bill> clipboard = Clipboard;
            clipboard.Clear();
            foreach (Bill bill in bench.billStack.Bills)
            {
                if (WorkbenchLinkUtility.Linkable(bill))
                {
                    clipboard.Add(bill.Clone());
                }
            }
        }

        public static bool HasClipboard => Clipboard.Count > 0;

        public static int ClipboardCount => Clipboard.Count;

        // 이 작업대에서 할 수 있는 지시서만 붙여넣는다. 붙여 넣은 수를 돌려준다.
        public static int PasteAll(Building_WorkTable bench)
        {
            int pasted = 0;
            foreach (Bill bill in Clipboard)
            {
                if (bench.billStack.Count >= BillStack.MaxCount || !bench.def.AllRecipes.Contains(bill.recipe) || !bill.recipe.AvailableNow || !bill.recipe.AvailableOnNow(bench))
                {
                    continue;
                }

                Bill clone = bill.Clone();
                clone.InitializeAfterClone();
                bench.billStack.AddBill(clone);
                pasted++;
            }

            return pasted;
        }

        public static int PastableCount(Building_WorkTable bench)
        {
            int room = System.Math.Max(0, BillStack.MaxCount - bench.billStack.Count);
            return Clipboard.Where(b => bench.def.AllRecipes.Contains(b.recipe) && b.recipe.AvailableNow && b.recipe.AvailableOnNow(bench)).Take(room).Count();
        }
    }

    // 함께 셀 물건을 지시서 안에 저장한다. 이름은 BWM과 같아서 기존 세이브를 이어받는다.
    [HarmonyPatchCategory(BillToolsUtility.StorageCategory)]
    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.ExposeData))]
    internal static class Bill_Production_ExposeData_BillTools_Patch
    {
        private static readonly AccessTools.FieldRef<Bill_Production, string> playerCustomName = AccessTools.FieldRefAccess<Bill_Production, string>("playerCustomName");

        private static void Postfix(Bill_Production __instance)
        {
            ThingFilter filter = BillToolsUtility.AlsoCount(__instance);
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                if (filter != null)
                {
                    Scribe_Deep.Look(ref filter, "productFilter");
                }

                return;
            }

            Scribe_Deep.Look(ref filter, "productFilter");
            string legacyName = null;
            Scribe_Values.Look(ref legacyName, "name");
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                BillToolsUtility.SetAlsoCount(__instance, filter);
                if (!legacyName.NullOrEmpty() && playerCustomName(__instance).NullOrEmpty())
                {
                    playerCustomName(__instance) = legacyName;
                }
            }
        }
    }

    [HarmonyPatchCategory(BillToolsUtility.StorageCategory)]
    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.Clone))]
    internal static class Bill_Production_Clone_BillTools_Patch
    {
        private static void Postfix(Bill_Production __instance, Bill __result)
        {
            if (__result is Bill_Production clone && BillToolsUtility.AlsoCount(__instance) != null)
            {
                BillToolsUtility.CopyAlsoCount(__instance, clone);
            }
        }
    }

    [HarmonyPatchCategory(Features.BillTools)]
    [HarmonyPatch(typeof(RecipeWorkerCounter), nameof(RecipeWorkerCounter.CountProducts))]
    internal static class RecipeWorkerCounter_CountProducts_BillTools_Patch
    {
        private static void Postfix(RecipeWorkerCounter __instance, Bill_Production bill, ref int __result)
        {
            ThingFilter filter = BillToolsUtility.AlsoCount(bill);
            if (filter == null || __instance.recipe?.products.NullOrEmpty() != false)
            {
                return;
            }

            ThingDef main = __instance.recipe.products[0].thingDef;
            foreach (ThingDef def in filter.AllowedThingDefs)
            {
                if (def != main)
                {
                    __result += BillToolsUtility.CountDef(__instance, bill, def);
                }
            }
        }
    }

    // "멈췄다가 다시 시작" 목표: (다시 시작할 개수) 지금/목표.
    [HarmonyPatchCategory(Features.BillTools)]
    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.RepeatInfoText), MethodType.Getter)]
    internal static class Bill_Production_RepeatInfoText_BillTools_Patch
    {
        private static void Postfix(Bill_Production __instance, ref string __result)
        {
            if (__instance.repeatMode == BillRepeatModeDefOf.TargetCount && __instance.pauseWhenSatisfied)
            {
                __result = $"({__instance.unpauseWhenYouHave}) {__result}";
            }
        }
    }

    // 지시서 설정 창: 오른쪽 위 이전·다음 지시서, 왼쪽 아래 함께 셀 물건.
    [HarmonyPatchCategory(Features.BillTools)]
    [HarmonyPatch(typeof(Dialog_BillConfig), nameof(Dialog_BillConfig.DoWindowContents))]
    [StaticConstructorOnStartup]
    internal static class Dialog_BillConfig_DoWindowContents_BillTools_Patch
    {
        private static readonly AccessTools.FieldRef<Dialog_BillConfig, Bill_Production> billField = AccessTools.FieldRefAccess<Dialog_BillConfig, Bill_Production>("bill");
        private static readonly Texture2D LeftArrow = ContentFinder<Texture2D>.Get("Yuudong2/BillTools/LeftArrow");
        private static readonly Texture2D RightArrow = ContentFinder<Texture2D>.Get("Yuudong2/BillTools/RightArrow");

        private static void Postfix(Dialog_BillConfig __instance, Rect inRect)
        {
            Bill_Production bill = billField(__instance);
            if (bill?.billStack == null)
            {
                return;
            }

            DrawNavigation(__instance, bill, inRect);
            if (BillToolsUtility.CanAlsoCount(bill))
            {
                DrawAlsoCount(__instance, bill, inRect);
            }
        }

        private static void DrawNavigation(Dialog_BillConfig dialog, Bill_Production bill, Rect inRect)
        {
            List<Bill> bills = bill.billStack.Bills;
            int index = bills.IndexOf(bill);
            if (bills.Count < 2 || index < 0 || !(bill.billStack.billGiver is Thing giver))
            {
                return;
            }

            Rect left = new Rect(inRect.xMax - 76f, 6f, 20f, 24f);
            Rect right = new Rect(left.xMax + 4f, 6f, 20f, 24f);
            Bill_Production previous = bills.Take(index).OfType<Bill_Production>().LastOrDefault();
            Bill_Production next = bills.Skip(index + 1).OfType<Bill_Production>().FirstOrDefault();
            if (previous != null)
            {
                TooltipHandler.TipRegion(left, "Yuudong2.BillTools.Previous".Translate(previous.LabelCap));
                if (Widgets.ButtonImage(left, LeftArrow))
                {
                    Open(dialog, previous, giver);
                }
            }

            if (next != null)
            {
                TooltipHandler.TipRegion(right, "Yuudong2.BillTools.Next".Translate(next.LabelCap));
                if (Widgets.ButtonImage(right, RightArrow))
                {
                    Open(dialog, next, giver);
                }
            }

            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(left.x - 44f, 10f, 40f, 20f), $"{index + 1}/{bills.Count}");
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
        }

        private static void Open(Dialog_BillConfig dialog, Bill_Production bill, Thing giver)
        {
            dialog.Close(doCloseSound: false);
            Find.WindowStack.Add(new Dialog_BillConfig(bill, giver.Position));
        }

        private static void DrawAlsoCount(Dialog_BillConfig dialog, Bill_Production bill, Rect inRect)
        {
            float width = (int)((inRect.width - 34f) / 3f);
            Rect rect = new Rect(0f, inRect.height - 32f, width, 30f);
            ThingFilter filter = BillToolsUtility.AlsoCount(bill);
            ThingDef main = bill.recipe.products[0].thingDef;
            int kinds = filter == null ? 0 : filter.AllowedThingDefs.Count(d => d != main);
            string label = kinds == 0 ? "Yuudong2.BillTools.AlsoCountNone".Translate() : "Yuudong2.BillTools.AlsoCountSome".Translate(kinds);
            TooltipHandler.TipRegion(rect, () => AlsoCountTip(bill, filter, main), 7263511);
            if (Widgets.ButtonText(rect, label))
            {
                dialog.Close(doCloseSound: false);
                Find.WindowStack.Add(new Dialog_AlsoCount(bill));
            }
        }

        private static string AlsoCountTip(Bill_Production bill, ThingFilter filter, ThingDef main)
        {
            string tip = "Yuudong2.BillTools.AlsoCountDesc".Translate(main.LabelCap);
            if (filter != null)
            {
                List<string> names = filter.AllowedThingDefs.Where(d => d != main).Select(d => d.LabelCap.ToString()).Take(12).ToList();
                if (names.Count > 0)
                {
                    tip += "\n\n" + string.Join(", ", names);
                }
            }

            return tip;
        }
    }

    // 함께 셀 물건 고르기. 닫으면 지시서 설정 창을 다시 연다.
    public class Dialog_AlsoCount : Window
    {
        private static ThingFilter parentFilter;
        private static List<SpecialThingFilterDef> hiddenSpecials;

        private readonly Bill_Production bill;
        private readonly ThingFilter filter = new ThingFilter();
        private readonly ThingFilterUI.UIState state = new ThingFilterUI.UIState();

        public override Vector2 InitialSize => new Vector2(420f, 640f);

        public Dialog_AlsoCount(Bill_Production bill)
        {
            this.bill = bill;
            ThingFilter current = BillToolsUtility.AlsoCount(bill);
            if (current != null)
            {
                filter.CopyAllowancesFrom(current);
            }

            forcePause = true;
            doCloseX = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = true;
            if (parentFilter == null)
            {
                parentFilter = new ThingFilter();
                parentFilter.SetAllowAll(null, includeNonStorable: false);
                parentFilter.DisplayRootCategory = ThingCategoryNodeDatabase.RootNode;
                parentFilter.allowedHitPointsConfigurable = false;
                parentFilter.allowedQualitiesConfigurable = false;
                hiddenSpecials = DefDatabase<SpecialThingFilterDef>.AllDefs.ToList();
            }
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width - 30f, 34f), "Yuudong2.BillTools.AlsoCountTitle".Translate());
            Text.Font = GameFont.Small;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, 34f, inRect.width, 40f), "Yuudong2.BillTools.AlsoCountDesc".Translate(bill.recipe.products[0].thingDef.LabelCap));
            GUI.color = Color.white;
            Rect list = new Rect(0f, 78f, inRect.width, inRect.height - 78f - 40f);
            ThingFilterUI.DoThingFilterConfigWindow(list, state, filter, parentFilter, 2, null, hiddenSpecials, false, false, false, null, null);
            Rect clear = new Rect(0f, inRect.height - 34f, inRect.width / 2f - 4f, 34f);
            Rect ok = new Rect(inRect.width / 2f + 4f, inRect.height - 34f, inRect.width / 2f - 4f, 34f);
            if (Widgets.ButtonText(clear, "ClearAll".Translate()))
            {
                filter.SetDisallowAll();
            }

            if (Widgets.ButtonText(ok, "OK".Translate()))
            {
                Close();
            }
        }

        public override void PreClose()
        {
            base.PreClose();
            ThingFilter result = null;
            if (filter.AllowedDefCount > 0)
            {
                result = new ThingFilter();
                result.CopyAllowancesFrom(filter);
            }

            BillToolsUtility.SetAlsoCount(bill, result);
            if (!bill.DeletedOrDereferenced && bill.billStack?.billGiver is Thing giver)
            {
                Find.WindowStack.Add(new Dialog_BillConfig(bill, giver.Position));
            }
        }
    }

    // 지시서 탭 위쪽, 바닐라 붙여넣기 버튼 왼쪽에 모두 복사·모두 붙여넣기.
    [HarmonyPatchCategory(Features.BillTools)]
    [HarmonyPatch(typeof(ITab_Bills), "FillTab")]
    [StaticConstructorOnStartup]
    internal static class ITab_Bills_FillTab_BillTools_Patch
    {
        private static readonly Texture2D CopyAllTex = ContentFinder<Texture2D>.Get("UI/Buttons/Copy");
        private static readonly Texture2D PasteAllTex = ContentFinder<Texture2D>.Get("UI/Buttons/Paste");

        private static void Postfix()
        {
            if (!(Find.Selector.SingleSelectedThing is Building_WorkTable bench) || bench.billStack == null)
            {
                return;
            }

            Vector2 size = (Vector2)AccessTools.Field(typeof(ITab_Bills), "WinSize").GetValue(null);
            float pasteX = (float)AccessTools.Field(typeof(ITab_Bills), "PasteX").GetValue(null);
            float pasteY = (float)AccessTools.Field(typeof(ITab_Bills), "PasteY").GetValue(null);
            float button = (float)AccessTools.Field(typeof(ITab_Bills), "PasteSize").GetValue(null);
            Rect copy = new Rect(size.x - pasteX - (button + 6f) * 2f, pasteY, button, button);
            Rect paste = new Rect(size.x - pasteX - (button + 6f), pasteY, button, button);
            if (bench.billStack.Count > 0)
            {
                TooltipHandler.TipRegion(copy, "Yuudong2.BillTools.CopyAll".Translate(bench.billStack.Count));
                if (Widgets.ButtonImageFitted(copy, CopyAllTex, new Color(0.7f, 0.9f, 1f)))
                {
                    BillToolsUtility.CopyAll(bench);
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
                }
            }

            int pastable = BillToolsUtility.HasClipboard ? BillToolsUtility.PastableCount(bench) : 0;
            if (pastable > 0)
            {
                TooltipHandler.TipRegion(paste, "Yuudong2.BillTools.PasteAll".Translate(pastable, BillToolsUtility.ClipboardCount));
                if (Widgets.ButtonImageFitted(paste, PasteAllTex, new Color(0.7f, 0.9f, 1f)))
                {
                    BillToolsUtility.PasteAll(bench);
                    SoundDefOf.Tick_Low.PlayOneShotOnCamera();
                }
            }
        }
    }

    // 작업대·저장 구역·저장 건물을 하나만 고르면 지시서·저장 탭을 연다. 다른 탭이 이미 열려 있으면 그대로 둔다.
    [HarmonyPatchCategory(Features.BillTools)]
    [HarmonyPatch(typeof(Selector), nameof(Selector.Select))]
    internal static class Selector_Select_BillTools_Patch
    {
        private static void Postfix(Selector __instance)
        {
            if (!BillToolsUtility.AutoOpenTab || __instance.NumSelected != 1)
            {
                return;
            }

            IEnumerable<InspectTabBase> tabs = null;
            if (__instance.SelectedZone is Zone_Stockpile zone)
            {
                tabs = zone.GetInspectTabs();
            }
            else if (__instance.SingleSelectedThing is Building_WorkTable || __instance.SingleSelectedThing is Building_Storage)
            {
                tabs = __instance.SingleSelectedThing.GetInspectTabs();
            }

            if (tabs == null || !(MainButtonDefOf.Inspect.TabWindow is MainTabWindow_Inspect inspect))
            {
                return;
            }

            List<InspectTabBase> list = tabs.ToList();
            if (inspect.OpenTabType != null && list.Any(t => t.GetType() == inspect.OpenTabType))
            {
                return;
            }

            InspectTabBase tab = list.FirstOrDefault(t => t is ITab_Bills) ?? list.FirstOrDefault(t => t is ITab_Storage);
            if (tab != null)
            {
                tab.OnOpen();
                inspect.OpenTabType = tab.GetType();
            }
        }
    }
}
