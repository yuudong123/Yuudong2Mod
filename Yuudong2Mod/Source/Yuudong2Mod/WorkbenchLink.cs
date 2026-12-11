using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ImprovedWorkbenches;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Yuudong2Mod
{
    // 같은 종류 작업대를 묶어 작업 지시서를 함께 쓴다(WorkbenchConnect 방식).
    // 작업대마다 같은 지시서의 사본을 들고 있다. 지시서 하나를 함께 쓰면 만들다 만 물건이 그 지시서를 붙잡아
    // 다른 정착민이 못 하므로(WorkbenchConnect 1.6판의 예약 오류), 사본을 두고 추가·삭제·순서·설정을 맞춘다.
    // 원본에서 문제였던 점은 이렇게 고쳤다.
    //  - 지시서가 있는 작업대끼리 묶으면 같은 지시서가 두 벌이 됐다 → 레시피와 설정이 같으면 한 줄로 합친다.
    //  - 이미 묶인 무리에 들어가는 작업대의 지시서를 지웠다 → 지우지 않고 같은 것은 합치고 나머지는 무리에 더한다.
    //  - 목록을 직접 고쳐 순서를 바꾸는 모드에서 순서가 되돌아갔다 → 순서가 바뀐 작업대를 따른다.
    //  - "X개가 될 때까지"를 여러 작업대가 동시에 시작해 목표를 넘겼다 → 다른 작업대에서 만드는 양까지 센다.
    //  - 중력선이 뜨면 작업대가 맵에서 빠지며 연결이 풀렸다 → 배에 실려 가는 동안은 유지한다.
    //  - 작업대 관리 개선의 추가 설정(제품 거르기, 자리 비운 정착민 세기, 이름)이 퍼지지 않았다 → 함께 맞춘다.
    //  - 설정 비교를 10프레임마다 모든 무리에 돌렸다 → 선택한 작업대와 열린 설정 창의 무리만 자주 보고 나머지는 250틱마다.
    //  - 부서져 자동 재건된 작업대는 연결이 끊긴 채였다 → 다시 지으면 원래 무리로 돌아간다.
    public class WorkbenchLinkStorage : WorldComponent
    {
        private const int SyncIntervalTicks = 250;
        private const int SettingsIntervalFrames = 10;

        public static WorkbenchLinkStorage Current;

        public List<WorkbenchLinkGroup> groups = new List<WorkbenchLinkGroup>();
        private List<WorkbenchRejoin> rejoins = new List<WorkbenchRejoin>();

        private readonly Dictionary<Building_WorkTable, WorkbenchLinkGroup> groupOf = new Dictionary<Building_WorkTable, WorkbenchLinkGroup>();
        private readonly Dictionary<Bill, WorkbenchLinkRow> rowOf = new Dictionary<Bill, WorkbenchLinkRow>();
        private static readonly HashSet<WorkbenchLinkGroup> settingsChecked = new HashSet<WorkbenchLinkGroup>();

        public WorkbenchLinkStorage(World world) : base(world)
        {
            Current = this;
        }

        public static bool Active => Current != null && Features.Enabled(Features.WorkbenchLink);

        public WorkbenchLinkGroup GroupOf(Building_WorkTable bench)
        {
            return bench != null && groupOf.TryGetValue(bench, out WorkbenchLinkGroup group) ? group : null;
        }

        public WorkbenchLinkRow RowOf(Bill bill)
        {
            return bill != null && rowOf.TryGetValue(bill, out WorkbenchLinkRow row) ? row : null;
        }

        public WorkbenchLinkGroup GroupOf(Bill bill)
        {
            return bill?.billStack?.billGiver is Building_WorkTable bench ? GroupOf(bench) : null;
        }

        internal void Reindex()
        {
            groupOf.Clear();
            rowOf.Clear();
            foreach (WorkbenchLinkGroup group in groups)
            {
                foreach (Building_WorkTable member in group.members)
                {
                    groupOf[member] = group;
                }

                foreach (WorkbenchLinkRow row in group.rows)
                {
                    foreach (Bill bill in row.copies.Values)
                    {
                        rowOf[bill] = row;
                    }
                }
            }
        }

        // 고른 작업대들을 하나로 묶는다. 이미 무리가 있으면 거기에 들어가고, 무리가 둘 이상이면 첫 무리로 모은다.
        public WorkbenchLinkGroup Link(IEnumerable<Building_WorkTable> benches)
        {
            List<Building_WorkTable> list = benches.Where(b => b != null && b.Spawned && b.billStack != null).Distinct().ToList();
            if (list.Count < 2 || list.Any(b => b.def != list[0].def || b.Map != list[0].Map))
            {
                return null;
            }

            WorkbenchLinkGroup group = list.Select(GroupOf).FirstOrDefault(g => g != null);
            if (group == null)
            {
                group = new WorkbenchLinkGroup();
                groups.Add(group);
            }

            // 새로 만드는 무리는 첫 작업대의 지시서가 줄이 되고, 나머지 작업대의 같은 지시서는 그 줄에 합쳐진다.
            bool fresh = group.members.Count == 0;
            foreach (Building_WorkTable bench in list)
            {
                if (group.members.Contains(bench))
                {
                    continue;
                }

                if (GroupOf(bench) is WorkbenchLinkGroup other)
                {
                    Leave(other, bench);
                }

                Join(group, bench, groupWins: !fresh);
            }

            Reindex();
            Sync(group);
            return group;
        }

        // 들어오는 작업대의 지시서 중 무리에 이미 있는 것(레시피·설정이 같은 것)은 그 줄의 사본이 된다.
        // 무리에 원래 있던 줄이면 무리 쪽 설정을 따르고, 새로 묶는 중이면 남은 반복 횟수는 큰 쪽을 쓴다.
        private void Join(WorkbenchLinkGroup group, Building_WorkTable bench, bool groupWins)
        {
            if (group.members.Count > 0)
            {
                AddNewRows(group);
                foreach (Bill bill in bench.billStack.Bills.ToList())
                {
                    if (!WorkbenchLinkUtility.Linkable(bill) || RowOf(bill) != null)
                    {
                        continue;
                    }

                    WorkbenchLinkRow row = group.rows.FirstOrDefault(r => !r.copies.ContainsKey(bench) && WorkbenchLinkUtility.SameOrder(r.Source, bill));
                    if (row == null)
                    {
                        continue;
                    }

                    Bill source2 = row.Source;
                    if (!groupWins && source2 is Bill_Production a && bill is Bill_Production b && a.repeatMode == BillRepeatModeDefOf.RepeatCount)
                    {
                        int count = Math.Max(a.repeatCount, b.repeatCount);
                        foreach (Bill copy in row.copies.Values)
                        {
                            if (copy is Bill_Production p)
                            {
                                p.repeatCount = count;
                            }
                        }
                    }

                    WorkbenchLinkSettings.Copy(source2, bill);
                    row.copies[bench] = bill;
                    rowOf[bill] = row;
                    row.stamps.Clear();
                }
            }

            group.members.Add(bench);
            groupOf[bench] = group;
        }

        // 작업대가 무리를 떠난다. 들고 있던 사본은 보통 지시서로 남는다.
        public void Leave(WorkbenchLinkGroup group, Building_WorkTable bench)
        {
            if (!group.members.Remove(bench))
            {
                return;
            }

            groupOf.Remove(bench);
            foreach (WorkbenchLinkRow row in group.rows)
            {
                if (row.copies.TryGetValue(bench, out Bill bill))
                {
                    row.copies.Remove(bench);
                    rowOf.Remove(bill);
                    row.stamps.Remove(bill);
                }
            }

            group.rows.RemoveAll(r => r.copies.Count == 0);
            if (group.members.Count < 2)
            {
                Dissolve(group);
            }
        }

        private void Dissolve(WorkbenchLinkGroup group)
        {
            foreach (Building_WorkTable member in group.members)
            {
                groupOf.Remove(member);
            }

            foreach (WorkbenchLinkRow row in group.rows)
            {
                foreach (Bill bill in row.copies.Values)
                {
                    rowOf.Remove(bill);
                }
            }

            group.members.Clear();
            group.rows.Clear();
            groups.Remove(group);
        }

        // 부서진 작업대, 다른 맵에 남은 작업대를 뺀다. 무리가 남아 있고 모두 맵에 있으면 true.
        private bool Prune(WorkbenchLinkGroup group)
        {
            foreach (Building_WorkTable member in group.members.ToList())
            {
                if (member == null || member.Destroyed || member.billStack == null || (!member.Spawned && !WorkbenchLinkUtility.InTransit(member)))
                {
                    Leave(group, member);
                    if (!groups.Contains(group))
                    {
                        return false;
                    }
                }
            }

            if (group.members.Any(m => !m.Spawned))
            {
                return false;
            }

            Map main = group.members.GroupBy(m => m.Map).OrderByDescending(g => g.Count()).First().Key;
            foreach (Building_WorkTable member in group.members.Where(m => m.Map != main).ToList())
            {
                Leave(group, member);
            }

            return groups.Contains(group);
        }

        // 모든 작업대가 같은 줄마다 사본 하나씩을 같은 순서로 갖게 한다.
        // orderFrom: 플레이어가 순서를 바꾼 작업대. 없으면 순서가 어긋난 작업대를 찾아 따른다(선택한 작업대 우선).
        public void Sync(WorkbenchLinkGroup group, Building_WorkTable orderFrom = null)
        {
            if (!groups.Contains(group) || !Prune(group))
            {
                return;
            }

            using (WorkbenchLinkUtility.Suppress())
            {
                // 1. 사본 하나가 없어지면(플레이어가 지웠거나, 다른 모드가 목록에서 뺐다) 그 줄을 모두 지운다.
                for (int i = group.rows.Count - 1; i >= 0; i--)
                {
                    WorkbenchLinkRow row = group.rows[i];
                    bool lost = false;
                    foreach (KeyValuePair<Building_WorkTable, Bill> pair in row.copies.ToList())
                    {
                        if (pair.Value == null || pair.Value.deleted || !pair.Key.billStack.Bills.Contains(pair.Value))
                        {
                            lost = true;
                            row.copies.Remove(pair.Key);
                            if (pair.Value != null)
                            {
                                rowOf.Remove(pair.Value);
                            }
                        }
                    }

                    if (!lost && row.copies.Count > 0)
                    {
                        continue;
                    }

                    foreach (Bill bill in row.copies.Values.ToList())
                    {
                        rowOf.Remove(bill);
                        if (!bill.deleted && bill.billStack != null && bill.billStack.Bills.Contains(bill))
                        {
                            bill.billStack.Delete(bill);
                        }
                    }

                    group.rows.RemoveAt(i);
                }

                // 2. 순서가 바뀐 작업대를 찾는다. 새 지시서는 아직 줄이 없으니 무시된다.
                orderFrom ??= ReorderedMember(group);
                if (orderFrom != null && group.members.Contains(orderFrom))
                {
                    List<WorkbenchLinkRow> ordered = new List<WorkbenchLinkRow>();
                    foreach (Bill bill in orderFrom.billStack.Bills)
                    {
                        if (RowOf(bill) is WorkbenchLinkRow row && group.rows.Contains(row) && !ordered.Contains(row))
                        {
                            ordered.Add(row);
                        }
                    }

                    ordered.AddRange(group.rows.Where(r => !ordered.Contains(r)));
                    group.rows.Clear();
                    group.rows.AddRange(ordered);
                }

                // 3. 줄이 없는 지시서는 새 줄이 된다.
                AddNewRows(group);

                // 4. 사본이 없는 작업대에 복사해 넣는다.
                foreach (WorkbenchLinkRow row in group.rows)
                {
                    Bill source = row.Source;
                    foreach (Building_WorkTable member in group.members)
                    {
                        if (row.copies.ContainsKey(member))
                        {
                            continue;
                        }

                        Bill clone = source.Clone();
                        clone.InitializeAfterClone();
                        WorkbenchLinkSettings.CopyExtended(source, clone);
                        member.billStack.AddBill(clone);
                        row.copies[member] = clone;
                        rowOf[clone] = row;
                    }
                }

                // 5. 모든 작업대의 연결된 지시서를 줄 순서대로 놓는다. 연결 안 된 지시서는 제자리에 둔다.
                foreach (Building_WorkTable member in group.members)
                {
                    List<Bill> list = member.billStack.Bills;
                    List<Bill> wanted = group.rows.Select(r => r.copies.TryGetValue(member, out Bill b) ? b : null).Where(b => b != null).ToList();
                    int next = 0;
                    for (int i = 0; i < list.Count && next < wanted.Count; i++)
                    {
                        if (RowOf(list[i]) is WorkbenchLinkRow row && group.rows.Contains(row))
                        {
                            list[i] = wanted[next++];
                        }
                    }
                }
            }
        }

        // 줄이 없는 지시서를 새 줄로 만든다. 그 작업대 목록에서 앞에 있던 줄 바로 뒤에 넣는다.
        private void AddNewRows(WorkbenchLinkGroup group)
        {
            foreach (Building_WorkTable member in group.members)
            {
                List<Bill> list = member.billStack.Bills;
                WorkbenchLinkRow previous = null;
                for (int i = 0; i < list.Count; i++)
                {
                    Bill bill = list[i];
                    if (RowOf(bill) is WorkbenchLinkRow known && group.rows.Contains(known))
                    {
                        previous = known;
                        continue;
                    }

                    if (!WorkbenchLinkUtility.Linkable(bill))
                    {
                        continue;
                    }

                    WorkbenchLinkRow row = new WorkbenchLinkRow();
                    row.copies[member] = bill;
                    rowOf[bill] = row;
                    int index = previous != null ? group.rows.IndexOf(previous) + 1 : NextKnownIndex(group, list, i);
                    group.rows.Insert(index, row);
                    previous = row;
                }
            }
        }

        private int NextKnownIndex(WorkbenchLinkGroup group, List<Bill> list, int from)
        {
            for (int j = from + 1; j < list.Count; j++)
            {
                if (RowOf(list[j]) is WorkbenchLinkRow row && group.rows.Contains(row))
                {
                    return group.rows.IndexOf(row);
                }
            }

            return group.rows.Count;
        }

        // 연결된 지시서의 순서가 줄 순서와 다른 작업대. 선택한 작업대를 먼저 본다.
        private Building_WorkTable ReorderedMember(WorkbenchLinkGroup group)
        {
            Building_WorkTable found = null;
            foreach (Building_WorkTable member in group.members)
            {
                int last = -1;
                bool outOfOrder = false;
                foreach (Bill bill in member.billStack.Bills)
                {
                    if (RowOf(bill) is WorkbenchLinkRow row && row.copies.TryGetValue(member, out Bill copy) && copy == bill)
                    {
                        int index = group.rows.IndexOf(row);
                        if (index < 0)
                        {
                            continue;
                        }

                        if (index < last)
                        {
                            outOfOrder = true;
                            break;
                        }

                        last = index;
                    }
                }

                if (outOfOrder)
                {
                    if (Find.Selector != null && Find.Selector.IsSelected(member))
                    {
                        return member;
                    }

                    found ??= member;
                }
            }

            return found;
        }

        // 플레이어가 바꾼 설정을 다른 사본에 옮긴다. 바뀐 사본이 여럿이면 선택한 작업대 것을 쓴다.
        public void SyncSettings(WorkbenchLinkGroup group)
        {
            foreach (WorkbenchLinkRow row in group.rows)
            {
                SyncSettings(row);
            }
        }

        public void SyncSettings(WorkbenchLinkRow row)
        {
            Bill changed = null;
            foreach (Bill bill in row.copies.Values)
            {
                int now = WorkbenchLinkSettings.Stamp(bill, counts: true);
                if (!row.stamps.TryGetValue(bill, out int before))
                {
                    row.stamps[bill] = now;
                    continue;
                }

                if (before != now && (changed == null || !OnSelectedBench(changed) && OnSelectedBench(bill)))
                {
                    changed = bill;
                }
            }

            if (changed == null)
            {
                return;
            }

            foreach (Bill bill in row.copies.Values)
            {
                if (bill != changed)
                {
                    WorkbenchLinkSettings.Copy(changed, bill);
                }
            }

            Restamp(row);
        }

        public void Restamp(WorkbenchLinkRow row)
        {
            foreach (Bill bill in row.copies.Values)
            {
                row.stamps[bill] = WorkbenchLinkSettings.Stamp(bill, counts: true);
            }
        }

        private static bool OnSelectedBench(Bill bill)
        {
            return bill.billStack?.billGiver is Thing bench && Find.Selector != null && Find.Selector.IsSelected(bench);
        }

        // 한 사본이 반복을 마쳤다. 다른 사본의 남은 횟수도 줄인다.
        public void OnRepeatsDone(Bill_Production bill, int done)
        {
            WorkbenchLinkRow row = RowOf(bill);
            if (row == null)
            {
                return;
            }

            foreach (Bill copy in row.copies.Values)
            {
                if (copy != bill && copy is Bill_Production other && other.repeatMode == BillRepeatModeDefOf.RepeatCount)
                {
                    other.repeatCount = Math.Max(0, other.repeatCount - done);
                }
            }

            Restamp(row);
        }

        // 다른 작업대에서 지금 만들고 있는 사본 수.
        public int InProgressElsewhere(Bill bill, Pawn claimant)
        {
            WorkbenchLinkRow row = RowOf(bill);
            if (row == null)
            {
                return 0;
            }

            int count = 0;
            foreach (Bill copy in row.copies.Values)
            {
                if (copy != bill && WorkbenchLinkUtility.InProgress(copy, claimant))
                {
                    count++;
                }
            }

            return count;
        }

        // 부서진 작업대 자리에 같은 작업대가 다시 지어지면 원래 무리로 돌려보낸다.
        public void RememberForRebuild(Building_WorkTable bench, WorkbenchLinkGroup group)
        {
            Building_WorkTable partner = group.members.FirstOrDefault(m => m != bench && m.Spawned && m.Map == bench.Map);
            if (partner != null)
            {
                rejoins.RemoveAll(r => r.cell == bench.Position && r.partner?.Map == bench.Map);
                rejoins.Add(new WorkbenchRejoin { partner = partner, def = bench.def, cell = bench.Position });
            }
        }

        public void TryRejoin(Building_WorkTable rebuilt)
        {
            if (rebuilt?.Map == null)
            {
                return;
            }

            rejoins.RemoveAll(r => r.partner == null || r.partner.Destroyed);
            WorkbenchRejoin rejoin = rejoins.FirstOrDefault(r => r.def == rebuilt.def && r.cell == rebuilt.Position && r.partner.Map == rebuilt.Map);
            if (rejoin == null)
            {
                return;
            }

            rejoins.Remove(rejoin);
            if (rejoin.partner.Spawned)
            {
                Link(new[] { rejoin.partner, rebuilt });
            }
        }

        public override void WorldComponentTick()
        {
            if (groups.Count == 0 || Find.TickManager.TicksGame % SyncIntervalTicks != 0 || !Active)
            {
                return;
            }

            // 다른 모드처럼 지시서 목록을 직접 고친 것과, 게임이 바꾼 설정(일시정지 등)을 잡는다.
            foreach (WorkbenchLinkGroup group in groups.ToList())
            {
                Sync(group);
                if (groups.Contains(group))
                {
                    SyncSettings(group);
                }
            }
        }

        public override void WorldComponentUpdate()
        {
            if (groups.Count == 0 || Time.frameCount % SettingsIntervalFrames != 0 || !Active || Find.Selector == null)
            {
                return;
            }

            // 설정은 창 곳곳에서 필드를 바로 고치므로 가로채지 않고 비교한다. 일시정지 중에도 돈다.
            settingsChecked.Clear();
            foreach (object selected in Find.Selector.SelectedObjectsListForReading)
            {
                if (selected is Building_WorkTable bench && GroupOf(bench) is WorkbenchLinkGroup group && settingsChecked.Add(group))
                {
                    SyncSettings(group);
                }
            }

            foreach (Window window in Find.WindowStack.Windows)
            {
                if (window is Dialog_BillConfig && WorkbenchLinkUtility.DialogBill(window) is Bill bill && RowOf(bill) is WorkbenchLinkRow row)
                {
                    SyncSettings(row);
                }
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                foreach (WorkbenchLinkGroup group in groups)
                {
                    group.members.RemoveAll(m => m == null || m.Destroyed);
                }

                groups.RemoveAll(g => g.members.Count < 2);
                rejoins.RemoveAll(r => r.partner == null || r.partner.Destroyed);
            }

            Scribe_Collections.Look(ref groups, "groups", LookMode.Deep);
            Scribe_Collections.Look(ref rejoins, "rejoins", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                groups ??= new List<WorkbenchLinkGroup>();
                groups.RemoveAll(g => g == null || g.members.Count < 2);
                rejoins ??= new List<WorkbenchRejoin>();
                rejoins.RemoveAll(r => r?.partner == null);
                Reindex();
            }
        }

        public override void FinalizeInit(bool fromLoad)
        {
            base.FinalizeInit(fromLoad);
            Current = this;
            Reindex();
        }
    }

    public class WorkbenchLinkGroup : IExposable
    {
        public List<Building_WorkTable> members = new List<Building_WorkTable>();
        public List<WorkbenchLinkRow> rows = new List<WorkbenchLinkRow>();

        public void ExposeData()
        {
            Scribe_Collections.Look(ref members, "members", LookMode.Reference);
            Scribe_Collections.Look(ref rows, "rows", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                members ??= new List<Building_WorkTable>();
                members.RemoveAll(m => m == null);
                rows ??= new List<WorkbenchLinkRow>();
                foreach (WorkbenchLinkRow row in rows)
                {
                    row.copies.RemoveAll(pair => !members.Contains(pair.Key));
                }

                rows.RemoveAll(r => r.copies.Count == 0);
            }
        }
    }

    // 연결된 지시서 한 줄: 작업대마다 사본 하나. 사본은 작업대가 저장하고 여기는 참조만 남긴다.
    public class WorkbenchLinkRow : IExposable
    {
        public Dictionary<Building_WorkTable, Bill> copies = new Dictionary<Building_WorkTable, Bill>();
        public readonly Dictionary<Bill, int> stamps = new Dictionary<Bill, int>();

        private List<Building_WorkTable> savedBenches;
        private List<Bill> savedBills;

        public Bill Source => copies.Values.FirstOrDefault();

        public void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                // 지워진 사본과 부서진 작업대는 저장되지 않으니 참조도 남기지 않는다.
                savedBenches = copies.Keys.Where(b => b != null && !b.Destroyed && copies[b] != null && !copies[b].deleted && b.billStack.Bills.Contains(copies[b])).ToList();
                savedBills = savedBenches.Select(b => copies[b]).ToList();
            }

            Scribe_Collections.Look(ref savedBenches, "benches", LookMode.Reference);
            Scribe_Collections.Look(ref savedBills, "bills", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                copies = new Dictionary<Building_WorkTable, Bill>();
                if (savedBenches != null && savedBills != null)
                {
                    for (int i = 0; i < savedBenches.Count && i < savedBills.Count; i++)
                    {
                        if (savedBenches[i] != null && savedBills[i] != null)
                        {
                            copies[savedBenches[i]] = savedBills[i];
                        }
                    }
                }
            }

            if (Scribe.mode == LoadSaveMode.Saving || Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                savedBenches = null;
                savedBills = null;
            }
        }
    }

    public class WorkbenchRejoin : IExposable
    {
        public Building_WorkTable partner;
        public ThingDef def;
        public IntVec3 cell;

        public void ExposeData()
        {
            Scribe_References.Look(ref partner, "partner");
            Scribe_Defs.Look(ref def, "def");
            Scribe_Values.Look(ref cell, "cell");
        }
    }

    internal static class WorkbenchLinkUtility
    {
        private static int suppressDepth;

        private static readonly Func<Bill, bool> canCopy = AccessTools.PropertyGetter(typeof(Bill), "CanCopy") is System.Reflection.MethodInfo getter
            ? AccessTools.MethodDelegate<Func<Bill, bool>>(getter)
            : null;

        private static readonly AccessTools.FieldRef<Dialog_BillConfig, Bill_Production> dialogBill =
            AccessTools.FieldRefAccess<Dialog_BillConfig, Bill_Production>("bill");

        public static bool Suppressed => suppressDepth > 0;

        public static SuppressScope Suppress()
        {
            suppressDepth++;
            return default;
        }

        public readonly struct SuppressScope : IDisposable
        {
            public void Dispose() => suppressDepth--;
        }

        // 복사할 수 없는 지시서(특정 시체 도살 등)는 제 작업대에만 둔다.
        public static bool Linkable(Bill bill)
        {
            return bill != null && !bill.deleted && bill.recipe != null && (canCopy == null || canCopy(bill));
        }

        // 묶을 때 하나로 합칠 지시서: 레시피가 같고 남은 횟수·일시정지 말고 설정이 같다.
        public static bool SameOrder(Bill a, Bill b)
        {
            return a.recipe == b.recipe && a.GetType() == b.GetType()
                && WorkbenchLinkSettings.Stamp(a, counts: false) == WorkbenchLinkSettings.Stamp(b, counts: false);
        }

        public static Bill DialogBill(Window window)
        {
            return window is Dialog_BillConfig dialog ? dialogBill(dialog) : null;
        }

        // 중력선에 실려 가는 중(맵에서 잠시 빠짐)인 작업대.
        public static bool InTransit(Building_WorkTable bench)
        {
            if (bench.Spawned || bench.Destroyed)
            {
                return false;
            }

            if (Verse.Current.Game?.Gravship is Gravship current && current.Things.Contains(bench))
            {
                return true;
            }

            foreach (WorldObject worldObject in Find.WorldObjects.AllWorldObjects)
            {
                if (worldObject is Gravship gravship && gravship.Things.Contains(bench))
                {
                    return true;
                }
            }

            return false;
        }

        // 게임이 한 작업대 안에서 쓰는 규칙과 같다. 만들다 만 물건이 묶여 있거나, 누가 그 사본으로 작업대를 쓰고 있다.
        public static bool InProgress(Bill copy, Pawn claimant)
        {
            if (copy is Bill_ProductionWithUft uft && uft.BoundUft != null)
            {
                return true;
            }

            if (!(copy.billStack?.billGiver is Thing bench) || !bench.Spawned)
            {
                return false;
            }

            Pawn worker = bench.Map.reservationManager.FirstRespectedReserver(bench, claimant);
            return worker?.CurJob?.bill == copy;
        }

        public static List<Building_WorkTable> SelectedLike(Building_WorkTable bench)
        {
            List<Building_WorkTable> list = new List<Building_WorkTable>();
            foreach (object selected in Find.Selector.SelectedObjectsListForReading)
            {
                if (selected is Building_WorkTable other && other.def == bench.def && other.Map == bench.Map && other.Spawned && other.Faction == Faction.OfPlayer)
                {
                    list.Add(other);
                }
            }

            return list;
        }
    }

    // 지시서의 플레이어 설정: Bill.Clone과 Bill_Production.Clone이 옮기는 필드에 작업대 관리 개선의 추가 설정을 더한 것.
    // 만들다 만 물건, 재료 찾기 대기 같은 진행 상태는 사본마다 따로 둔다.
    internal static class WorkbenchLinkSettings
    {
        private static readonly AccessTools.FieldRef<Bill, Pawn> pawnRestriction = AccessTools.FieldRefAccess<Bill, Pawn>("pawnRestriction");
        private static readonly AccessTools.FieldRef<Bill, bool> slavesOnly = AccessTools.FieldRefAccess<Bill, bool>("slavesOnly");
        private static readonly AccessTools.FieldRef<Bill, bool> mechsOnly = AccessTools.FieldRefAccess<Bill, bool>("mechsOnly");
        private static readonly AccessTools.FieldRef<Bill, bool> nonMechsOnly = AccessTools.FieldRefAccess<Bill, bool>("nonMechsOnly");
        private static readonly AccessTools.FieldRef<Bill_Production, BillStoreModeDef> storeMode = AccessTools.FieldRefAccess<Bill_Production, BillStoreModeDef>("storeMode");
        private static readonly AccessTools.FieldRef<Bill_Production, ISlotGroup> storeGroup = AccessTools.FieldRefAccess<Bill_Production, ISlotGroup>("storeGroup");
        private static readonly AccessTools.FieldRef<Bill_Production, ISlotGroup> includeGroup = AccessTools.FieldRefAccess<Bill_Production, ISlotGroup>("includeGroup");
        private static readonly AccessTools.FieldRef<Bill_Production, string> playerCustomName = AccessTools.FieldRefAccess<Bill_Production, string>("playerCustomName");
        private static readonly AccessTools.FieldRef<ThingFilter, HashSet<ThingDef>> allowedDefs = AccessTools.FieldRefAccess<ThingFilter, HashSet<ThingDef>>("allowedDefs");
        private static readonly AccessTools.FieldRef<ThingFilter, List<SpecialThingFilterDef>> disallowedSpecialFilters = AccessTools.FieldRefAccess<ThingFilter, List<SpecialThingFilterDef>>("disallowedSpecialFilters");

        private static ExtendedBillDataStorage Extended => Features.Enabled(Features.BetterWorkbench) ? ImprovedWorkbenches.Main.Instance?.GetExtendedBillDataStorage() : null;

        // 할당 없는 해시라 몇 프레임마다 돌려도 된다. counts=false면 남은 횟수와 일시정지를 뺀다(묶을 때 같은 지시서 찾기).
        public static int Stamp(Bill bill, bool counts)
        {
            HashCode hash = new HashCode();
            hash.Add(bill.recipe);
            hash.Add(bill.precept);
            hash.Add(bill.style);
            hash.Add(bill.globalStyle);
            hash.Add(bill.xenogerm);
            hash.Add(bill.suspended);
            hash.Add(bill.ingredientSearchRadius);
            hash.Add(bill.allowedSkillRange.min);
            hash.Add(bill.allowedSkillRange.max);
            hash.Add(pawnRestriction(bill));
            hash.Add(slavesOnly(bill));
            hash.Add(mechsOnly(bill));
            hash.Add(nonMechsOnly(bill));
            hash.Add(FilterStamp(bill.ingredientFilter));
            if (bill is Bill_Production p)
            {
                hash.Add(p.repeatMode);
                if (counts)
                {
                    hash.Add(p.repeatCount);
                    hash.Add(p.paused);
                }

                hash.Add(p.targetCount);
                hash.Add(p.pauseWhenSatisfied);
                hash.Add(p.unpauseWhenYouHave);
                hash.Add(p.includeEquipped);
                hash.Add(p.includeTainted);
                hash.Add(p.hpRange.min);
                hash.Add(p.hpRange.max);
                hash.Add(p.qualityRange.min);
                hash.Add(p.qualityRange.max);
                hash.Add(p.limitToAllowedStuff);
                hash.Add(storeMode(p));
                hash.Add(storeGroup(p));
                hash.Add(includeGroup(p));
                hash.Add(playerCustomName(p));
                ExtendedBillData extended = Extended?.GetExtendedDataFor(p);
                if (extended != null)
                {
                    hash.Add(extended.CountAway);
                    hash.Add(extended.Name);
                    hash.Add(FilterStamp(extended.ProductAdditionalFilter));
                }
            }

            return hash.ToHashCode();
        }

        public static void Copy(Bill from, Bill to)
        {
            to.precept = from.precept;
            to.style = from.style;
            to.globalStyle = from.globalStyle;
            to.xenogerm = from.xenogerm;
            to.suspended = from.suspended;
            to.ingredientSearchRadius = from.ingredientSearchRadius;
            to.allowedSkillRange = from.allowedSkillRange;
            pawnRestriction(to) = pawnRestriction(from);
            slavesOnly(to) = slavesOnly(from);
            mechsOnly(to) = mechsOnly(from);
            nonMechsOnly(to) = nonMechsOnly(from);
            if (from.ingredientFilter != null && to.ingredientFilter != null && FilterStamp(from.ingredientFilter) != FilterStamp(to.ingredientFilter))
            {
                to.ingredientFilter.CopyAllowancesFrom(from.ingredientFilter);
            }

            if (from is Bill_Production source && to is Bill_Production target)
            {
                target.repeatMode = source.repeatMode;
                target.repeatCount = source.repeatCount;
                target.targetCount = source.targetCount;
                target.pauseWhenSatisfied = source.pauseWhenSatisfied;
                target.unpauseWhenYouHave = source.unpauseWhenYouHave;
                target.includeEquipped = source.includeEquipped;
                target.includeTainted = source.includeTainted;
                target.hpRange = source.hpRange;
                target.qualityRange = source.qualityRange;
                target.limitToAllowedStuff = source.limitToAllowedStuff;
                target.paused = source.paused;
                storeMode(target) = storeMode(source);
                storeGroup(target) = storeGroup(source);
                includeGroup(target) = includeGroup(source);
                playerCustomName(target) = playerCustomName(source);
            }

            CopyExtended(from, to);
        }

        public static void CopyExtended(Bill from, Bill to)
        {
            ExtendedBillDataStorage storage = Extended;
            if (storage == null || !(from is Bill_Production source) || !(to is Bill_Production target))
            {
                return;
            }

            ExtendedBillData data = storage.GetExtendedDataFor(source);
            ExtendedBillData other = storage.GetExtendedDataFor(target);
            if (data == null && other == null)
            {
                return;
            }

            if (data == null)
            {
                data = storage.GetOrCreateExtendedDataFor(source);
            }

            if (other != null && other.CountAway == data.CountAway && other.Name == data.Name && FilterStamp(other.ProductAdditionalFilter) == FilterStamp(data.ProductAdditionalFilter))
            {
                return;
            }

            storage.GetOrCreateExtendedDataFor(target)?.CloneFrom(data, cloneName: true);
        }

        private static int FilterStamp(ThingFilter filter)
        {
            if (filter == null)
            {
                return 0;
            }

            // 순서와 무관하게 같은 허용 목록이면 같은 값이 나오게 더한다.
            long allowed = 0;
            int count = 0;
            foreach (ThingDef def in allowedDefs(filter))
            {
                allowed += Mix(def.shortHash);
                count++;
            }

            long special = 0;
            List<SpecialThingFilterDef> specials = disallowedSpecialFilters(filter);
            if (specials != null)
            {
                foreach (SpecialThingFilterDef def in specials)
                {
                    special += Mix(def.shortHash);
                }
            }

            FloatRange hp = filter.AllowedHitPointsPercents;
            QualityRange quality = filter.AllowedQualityLevels;
            return HashCode.Combine(HashCode.Combine(allowed, count, special), hp.min, hp.max, quality.min, quality.max);
        }

        private static long Mix(ushort value)
        {
            ulong x = (value + 1UL) * 0x9E3779B97F4A7C15UL;
            x ^= x >> 29;
            return (long)x;
        }
    }

    // 지시서 추가·삭제·순서 바꾸기를 같은 무리의 다른 작업대에도 한다.
    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(BillStack))]
    internal static class BillStack_WorkbenchLink_Patch
    {
        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.AddBill))]
        private static void AddBill(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.Delete))]
        private static void Delete(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.Clear))]
        private static void Clear(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.RemoveIncompletableBills))]
        private static void RemoveIncompletableBills(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.Reorder))]
        private static void Reorder(BillStack __instance) => Changed(__instance, true);

        private static void Changed(BillStack stack, bool reordered)
        {
            if (WorkbenchLinkUtility.Suppressed || !(stack?.billGiver is Building_WorkTable bench) || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            if (storage.GroupOf(bench) is WorkbenchLinkGroup group)
            {
                storage.Sync(group, reordered ? bench : null);
            }
        }
    }

    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Building))]
    internal static class Building_WorkbenchLink_Patch
    {
        // 옮기기(포장), 해체, 파괴는 무리를 떠난다. 중력선 이륙(WillReplace)은 실려 가는 동안 무리를 유지한다.
        [HarmonyPrefix, HarmonyPatch(nameof(Building.DeSpawn))]
        private static void DeSpawn(Building __instance, DestroyMode mode)
        {
            if (!(__instance is Building_WorkTable bench) || mode == DestroyMode.WillReplace || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            if (storage.GroupOf(bench) is WorkbenchLinkGroup group)
            {
                if (mode == DestroyMode.KillFinalize)
                {
                    storage.RememberForRebuild(bench, group);
                }

                storage.Leave(group, bench);
            }
        }

        [HarmonyPostfix, HarmonyPatch(nameof(Building.GetGizmos))]
        private static IEnumerable<Gizmo> GetGizmos(IEnumerable<Gizmo> __result, Building __instance)
        {
            foreach (Gizmo gizmo in __result)
            {
                yield return gizmo;
            }

            if (__instance is Building_WorkTable bench && bench.Faction == Faction.OfPlayer && bench.Spawned && WorkbenchLinkStorage.Active)
            {
                foreach (Gizmo gizmo in WorkbenchLinkGizmos.For(bench))
                {
                    yield return gizmo;
                }
            }
        }

        [HarmonyPostfix, HarmonyPatch(nameof(Building.DrawExtraSelectionOverlays))]
        private static void DrawExtraSelectionOverlays(Building __instance)
        {
            if (__instance is Building_WorkTable bench && WorkbenchLinkStorage.Active)
            {
                WorkbenchLinkGizmos.DrawOverlay(bench);
            }
        }
    }

    // 다시 지은 작업대를 원래 무리로 돌려보낸다. 지시서 복구(RebuildBills)가 지시서를 넣은 뒤에 돌아야 같은 지시서가 합쳐진다.
    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Frame), nameof(Frame.CompleteConstruction))]
    internal static class Frame_CompleteConstruction_WorkbenchLink_Patch
    {
        private static void Prefix(Frame __instance, out (Map map, IntVec3 cell) __state)
        {
            __state = (__instance.Map, __instance.Position);
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Frame __instance, (Map map, IntVec3 cell) __state)
        {
            if (__state.map == null || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            foreach (Thing thing in __state.cell.GetThingList(__state.map))
            {
                if (thing is Building_WorkTable bench && thing.def == __instance.def.entityDefToBuild)
                {
                    WorkbenchLinkStorage.Current.TryRejoin(bench);
                    return;
                }
            }
        }
    }

    // "X번 반복"은 무리 전체에서 센다. 다른 작업대에서 만드는 사본이 남은 횟수를 다 채우면 새로 시작하지 않는다.
    // "X개가 될 때까지"도 다른 작업대에서 만드는 양까지 세어 목표를 넘기지 않는다.
    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Bill), nameof(Bill.PawnAllowedToStartAnew))]
    internal static class Bill_PawnAllowedToStartAnew_WorkbenchLink_Patch
    {
        private static void Postfix(Bill __instance, Pawn p, ref bool __result)
        {
            if (!__result || !(__instance is Bill_Production bill) || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            if (bill is Bill_ProductionWithUft uft && uft.BoundUft != null)
            {
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            if (storage.RowOf(bill) == null)
            {
                return;
            }

            int busy = storage.InProgressElsewhere(bill, p);
            if (busy == 0)
            {
                return;
            }

            bool full;
            if (bill.repeatMode == BillRepeatModeDefOf.RepeatCount)
            {
                full = busy >= bill.repeatCount;
            }
            else if (bill.repeatMode == BillRepeatModeDefOf.TargetCount && bill.recipe.WorkerCounter.CanCountProducts(bill))
            {
                int perIteration = bill.recipe.products != null && bill.recipe.products.Count == 1 ? Math.Max(1, bill.recipe.products[0].count) : 1;
                full = bill.recipe.WorkerCounter.CountProducts(bill) + busy * perIteration >= bill.targetCount;
            }
            else
            {
                return;
            }

            if (full)
            {
                JobFailReason.Is("Yuudong2.WorkbenchLink.InProgress".Translate(), bill.Label);
                __result = false;
            }
        }
    }

    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted))]
    internal static class Bill_Production_Notify_IterationCompleted_WorkbenchLink_Patch
    {
        private static void Prefix(Bill_Production __instance, out int __state)
        {
            __state = __instance.repeatCount;
            if (WorkbenchLinkStorage.Active && WorkbenchLinkStorage.Current.RowOf(__instance) is WorkbenchLinkRow row)
            {
                // 아직 안 퍼진 수정이 있으면 먼저 퍼뜨려 모든 사본이 같은 수에서 줄게 한다.
                WorkbenchLinkStorage.Current.SyncSettings(row);
                __state = __instance.repeatCount;
            }
        }

        private static void Postfix(Bill_Production __instance, int __state)
        {
            int done = __state - __instance.repeatCount;
            if (done > 0 && WorkbenchLinkStorage.Active)
            {
                WorkbenchLinkStorage.Current.OnRepeatsDone(__instance, done);
            }
        }
    }

    [StaticConstructorOnStartup]
    internal static class WorkbenchLinkGizmos
    {
        private static readonly Texture2D LinkTex = ContentFinder<Texture2D>.Get("UI/Commands/LinkStorageSettings");
        private static readonly Texture2D UnlinkTex = ContentFinder<Texture2D>.Get("UI/Commands/UnlinkStorageSettings");
        private static readonly Texture2D SelectTex = ContentFinder<Texture2D>.Get("UI/Commands/SelectAllLinked");
        private static readonly Material LinkedMat = MaterialPool.MatFrom("UI/Overlays/SelectionBracket", ShaderDatabase.MetaOverlay, new Color(0f, 1f, 1f, 0.2f));
        private static int overlayFrame = -1;
        private static readonly HashSet<WorkbenchLinkGroup> overlayDrawn = new HashSet<WorkbenchLinkGroup>();

        // 여러 작업대를 고르면 게임이 같은 버튼을 합쳐 작업대마다 동작을 부르므로 여러 번 불려도 같은 결과가 나야 한다.
        public static IEnumerable<Gizmo> For(Building_WorkTable bench)
        {
            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            WorkbenchLinkGroup group = storage.GroupOf(bench);
            List<Building_WorkTable> selection = WorkbenchLinkUtility.SelectedLike(bench);

            Command_Action link = new Command_Action
            {
                defaultLabel = "Yuudong2.WorkbenchLink.Link".Translate(),
                defaultDesc = "Yuudong2.WorkbenchLink.LinkDesc".Translate(),
                icon = LinkTex,
                action = () =>
                {
                    List<Building_WorkTable> now = WorkbenchLinkUtility.SelectedLike(bench);
                    if (now.Count >= 2 && !(storage.GroupOf(now[0]) is WorkbenchLinkGroup g && now.All(b => storage.GroupOf(b) == g)))
                    {
                        storage.Link(now);
                        Messages.Message("Yuudong2.WorkbenchLink.Linked".Translate(now.Count), MessageTypeDefOf.NeutralEvent, historical: false);
                    }
                },
            };
            if (selection.Count < 2)
            {
                link.Disable("Yuudong2.WorkbenchLink.SelectTwo".Translate());
            }
            else if (group != null && selection.All(b => storage.GroupOf(b) == group))
            {
                link.Disable("Yuudong2.WorkbenchLink.AlreadyLinked".Translate());
            }

            yield return link;
            if (group == null)
            {
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = "Yuudong2.WorkbenchLink.Unlink".Translate(),
                defaultDesc = "Yuudong2.WorkbenchLink.UnlinkDesc".Translate(),
                icon = UnlinkTex,
                action = () =>
                {
                    if (storage.GroupOf(bench) is WorkbenchLinkGroup g)
                    {
                        storage.Leave(g, bench);
                    }
                },
            };
            yield return new Command_Action
            {
                defaultLabel = "Yuudong2.WorkbenchLink.SelectLinked".Translate(),
                defaultDesc = "Yuudong2.WorkbenchLink.SelectLinkedDesc".Translate(),
                icon = SelectTex,
                action = () =>
                {
                    if (!(storage.GroupOf(bench) is WorkbenchLinkGroup g))
                    {
                        return;
                    }

                    bool any = false;
                    foreach (Building_WorkTable member in g.members)
                    {
                        if (member.Spawned && member.Map == bench.Map && !Find.Selector.IsSelected(member))
                        {
                            Find.Selector.Select(member, playSound: false);
                            any = true;
                        }
                    }

                    if (any)
                    {
                        SoundDefOf.ThingSelected.PlayOneShotOnCamera();
                    }
                },
            };
        }

        // 선택한 작업대의 무리를 옅은 괄호로 표시한다. 무리마다 한 프레임에 한 번.
        public static void DrawOverlay(Building_WorkTable bench)
        {
            if (!(WorkbenchLinkStorage.Current.GroupOf(bench) is WorkbenchLinkGroup group))
            {
                return;
            }

            if (overlayFrame != Time.frameCount)
            {
                overlayFrame = Time.frameCount;
                overlayDrawn.Clear();
            }

            if (!overlayDrawn.Add(group))
            {
                return;
            }

            foreach (Building_WorkTable member in group.members)
            {
                if (member.Spawned && member.Map == bench.Map)
                {
                    SelectionDrawer.DrawSelectionBracketFor(member, LinkedMat);
                }
            }
        }
    }
}
