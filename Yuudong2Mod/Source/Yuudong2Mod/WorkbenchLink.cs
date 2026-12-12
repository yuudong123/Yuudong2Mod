using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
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
    //  - 작업 지시서 도구의 "함께 셀 물건"도 함께 맞춘다.
    //  - 설정 비교를 10프레임마다 모든 무리에 돌렸다 → 선택한 작업대와 열린 설정 창의 무리만 자주 보고 나머지는 250틱마다.
    //  - 부서져 자동 재건된 작업대는 연결이 끊긴 채였다 → 다시 지으면 원래 무리로 돌아간다.
    public class WorkbenchLinkStorage : WorldComponent
    {
        private const int SyncIntervalTicks = 250;
        private const int SettingsIntervalFrames = 10;

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<World, WorkbenchLinkStorage> byWorld = new();
        public static WorkbenchLinkStorage Current => Find.World is World current && byWorld.TryGetValue(current, out var value) ? value : null;

        public List<WorkbenchLinkGroup> groups = new List<WorkbenchLinkGroup>();
        private List<WorkbenchRejoin> rejoins = new List<WorkbenchRejoin>();

        private readonly Dictionary<Building_WorkTable, WorkbenchLinkGroup> groupOf = new Dictionary<Building_WorkTable, WorkbenchLinkGroup>();
        private readonly Dictionary<Bill, WorkbenchLinkRow> rowOf = new Dictionary<Bill, WorkbenchLinkRow>();
        private readonly HashSet<WorkbenchLinkGroup> settingsChecked = new();

        public WorkbenchLinkStorage(World world) : base(world)
        {
            byWorld.AddOrUpdate(world, this);
        }

        public static bool Active => Current != null && Yuudong2Mod.AppliedFeatures.Contains(Features.WorkbenchLink);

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
            return Link(benches, restoring: false);
        }

        private WorkbenchLinkGroup Link(IEnumerable<Building_WorkTable> benches, bool restoring)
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

                // 재건 중에도 남은 작업대의 반복 횟수는 줄어들 수 있다.
                Join(group, bench, groupWins: restoring || !fresh);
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
                SyncSettings(group);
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
                    Restamp(row);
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
                        member.billStack.AddBill(clone);
                        row.copies[member] = clone;
                        rowOf[clone] = row;
                    }
                    // 플레이어가 첫 비교 전 설정을 바꿔도 변경을 놓치지 않는다.
                    foreach (Bill copy in row.copies.Values)
                    {
                        if (!row.stamps.ContainsKey(copy))
                        {
                            row.stamps[copy] = WorkbenchLinkSettings.Stamp(copy, counts: true);
                        }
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
                Link(new[] { rejoin.partner, rebuilt }, restoring: true);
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
                    if (Active)
                    {
                        SyncSettings(group);
                    }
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
            byWorld.AddOrUpdate(world, this);
            Reindex();
            if (Active)
            {
                foreach (WorkbenchLinkGroup group in groups)
                {
                    foreach (WorkbenchLinkRow row in group.rows)
                    {
                        Restamp(row);
                    }
                }
            }
        }
    }

    public class WorkbenchLinkGroup : IExposable
    {
        internal int overlayFrame = -1;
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
}
