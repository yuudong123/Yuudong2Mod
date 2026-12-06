using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // 상인이 우라늄을 플라스틸만큼 판다.
    // 바닐라는 궤도 상선·상단 대부분이 우라늄을 아예 팔지 않고, 정착지도 플라스틸보다 적게 판다(외부인 정착지 플라스틸 100~250, 우라늄 40~200).
    // 플라스틸을 한 종류로 파는 상인(다른 모드 상인 포함)마다 우라늄 재고를 그 플라스틸 개수 범위로 맞추고, 없으면 같은 범위로 더한다.
    // 이미 우라늄을 더 많이 파는 상인은 그대로 둔다. 재고 배율(상인 재고 늘리기)은 이 범위에 그대로 곱해진다.
    public static class UraniumStockUtility
    {
        private static readonly AccessTools.FieldRef<StockGenerator_SingleDef, ThingDef> SingleDefThing =
            AccessTools.FieldRefAccess<StockGenerator_SingleDef, ThingDef>("thingDef");

        public static int Changed { get; private set; }

        public static void ApplyDefPatches()
        {
            ThingDef plasteel = ThingDefOf.Plasteel;
            ThingDef uranium = ThingDefOf.Uranium;
            foreach (TraderKindDef trader in DefDatabase<TraderKindDef>.AllDefsListForReading)
            {
                if (trader.stockGenerators == null)
                {
                    continue;
                }

                List<StockGenerator_SingleDef> singles = trader.stockGenerators.OfType<StockGenerator_SingleDef>().ToList();
                StockGenerator_SingleDef plasteelStock = singles.FirstOrDefault(g => SingleDefThing(g) == plasteel);
                if (plasteelStock == null)
                {
                    continue;
                }

                IntRange wanted = plasteelStock.countRange;
                StockGenerator_SingleDef uraniumStock = singles.FirstOrDefault(g => SingleDefThing(g) == uranium);
                if (uraniumStock == null)
                {
                    uraniumStock = new StockGenerator_SingleDef { countRange = wanted, price = plasteelStock.price };
                    SingleDefThing(uraniumStock) = uranium;
                    uraniumStock.ResolveReferences(trader);
                    trader.stockGenerators.Insert(trader.stockGenerators.IndexOf(plasteelStock) + 1, uraniumStock);
                    Changed++;
                }
                else if (uraniumStock.countRange.max < wanted.max || uraniumStock.countRange.min < wanted.min)
                {
                    uraniumStock.countRange = new IntRange(System.Math.Max(uraniumStock.countRange.min, wanted.min), System.Math.Max(uraniumStock.countRange.max, wanted.max));
                    Changed++;
                }
            }
        }
    }
}
