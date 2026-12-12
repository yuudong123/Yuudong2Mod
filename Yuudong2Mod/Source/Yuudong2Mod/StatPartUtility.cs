using System.Collections.Generic;
using RimWorld;

namespace Yuudong2Mod
{
    public static class StatPartUtility
    {
        // 게임은 시작할 때 부가 규칙이 없는 능력치를 "바뀌지 않음"으로 표시하고, 물건마다 처음 계산한 값을 계속 쓴다.
        // 나중에 규칙을 붙이면 그 표시를 풀어야 규칙이 반영된다.
        public static void Add(StatDef stat, StatPart part, System.Predicate<StatPart> duplicate = null)
        {
            stat.parts = stat.parts ?? new List<StatPart>();
            if (stat.parts.Exists(duplicate ?? (p => p.GetType() == part.GetType())))
            {
                return;
            }
            part.parentStat = stat;
            // 기존 동일 우선순위 부품의 순서를 유지하며 하한·상한 처리보다 먼저 적용한다.
            int index = stat.parts.FindIndex(p => p.priority < part.priority);
            stat.parts.Insert(index < 0 ? stat.parts.Count : index, part);
            if (stat.immutable)
            {
                stat.immutable = false;
                stat.Worker.SetCacheability(false);
            }
        }
    }
}
