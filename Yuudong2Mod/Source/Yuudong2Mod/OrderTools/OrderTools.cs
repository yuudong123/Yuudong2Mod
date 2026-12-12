using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod.OrderTools
{
    // AllowTool 모드에서 쓰던 기능만 옮긴 것(원본은 UnlimitedHugs의 AllowTool, 퍼블릭 도메인).
    // 지정·작업 종류·작업 Def 이름을 원본과 같게 두어, AllowTool을 빼도 세이브의 긴급 운반 지정과 작업 우선순위가 그대로 남는다.
    // 같은 이름이 겹치지 않도록 AllowTool이 켜져 있으면 이 기능의 Def 폴더를 읽지 않고(LoadFolders.xml) 패치도 걸지 않는다.
    public static class OrderToolsUtility
    {
        public const string AllowToolPackageId = "UnlimitedHugs.AllowTool";

        public const string TexturePath = "Yuudong2/OrderTools/";

        private static DesignationDef haulUrgently;

        private static DesignationDef finishOff;

        private static JobDef finishOffJob;

        private static WorkGiverDef finishOffGiver;

        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.OrderTools);

        public static DesignationDef HaulUrgently => haulUrgently ??= DefDatabase<DesignationDef>.GetNamed("HaulUrgentlyDesignation");

        public static DesignationDef FinishOff => finishOff ??= DefDatabase<DesignationDef>.GetNamed("FinishOffDesignation");

        public static JobDef FinishOffJob => finishOffJob ??= DefDatabase<JobDef>.GetNamed("FinishOffPawn");

        public static WorkGiverDef FinishOffGiver => finishOffGiver ??= DefDatabase<WorkGiverDef>.GetNamed("FinishOff");

        public static bool ShiftHeld => Event.current != null ? Event.current.shift : Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        public static Texture2D Icon(string name)
        {
            return ContentFinder<Texture2D>.Get(TexturePath + name);
        }

        public static bool Has(Thing thing, DesignationDef def)
        {
            return thing.MapHeld != null && thing.MapHeld.designationManager.DesignationOn(thing, def) != null;
        }

        public static void Add(Thing thing, DesignationDef def)
        {
            if (!Has(thing, def))
            {
                thing.Map.designationManager.AddDesignation(new Designation(thing, def));
            }
        }

        public static bool Friendly(Thing thing)
        {
            return thing is Pawn pawn && pawn.Faction != null && (pawn.IsPrisonerOfColony || !pawn.Faction.HostileTo(Faction.OfPlayer));
        }

        public static CellRect VisibleRect()
        {
            return Find.CameraDriver.CurrentViewRect;
        }

        public static void DrawMouseLabel(string text)
        {
            if (text.NullOrEmpty())
            {
                return;
            }

            Vector2 mouse = Event.current.mousePosition;
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(mouse.x + 8f, mouse.y + 52f, 260f, 9999f), text);
        }

        // 체크 표시가 붙은 우클릭 메뉴 항목. 누르면 값을 뒤집는다.
        public static FloatMenuOption Checkmark(string label, System.Func<bool> getter, System.Action<bool> setter)
        {
            return new FloatMenuOption(label, () => setter(!getter()), MenuOptionPriority.Default, null, null, 34f, rect =>
            {
                Widgets.CheckboxDraw(rect.x + 10f, rect.y + rect.height / 2f - 12f, getter(), false);
                return false;
            });
        }

        public static void Report(int count, string successKey, string failKey)
        {
            if (count > 0)
            {
                Messages.Message(successKey.Translate(count), MessageTypeDefOf.SilentInput, false);
            }
            else
            {
                Messages.Message(failKey.Translate(), MessageTypeDefOf.RejectInput, false);
            }
        }

        // 도구가 받아 주는 물건을 맵 전체(또는 조건에 맞는 것만)에서 한 번에 지정한다.
        public static int DesignateAll(Designator designator, Map map, ThingRequestGroup group, System.Predicate<Thing> filter = null)
        {
            int count = 0;
            List<Thing> things = new List<Thing>(map.listerThings.ThingsInGroup(group));
            foreach (Thing thing in things)
            {
                if (thing.def == null || !thing.Spawned || thing.Position.Fogged(map) || (filter != null && !filter(thing)))
                {
                    continue;
                }

                if (designator.CanDesignateThing(thing).Accepted)
                {
                    designator.DesignateThing(thing);
                    count++;
                }
            }

            return count;
        }
    }

    // 세이브마다 저장하는 설정과, 긴급 운반 대상 목록.
    public class GameComponent_OrderTools : GameComponent
    {
        private const int HaulRefreshTicks = 60;

        public static GameComponent_OrderTools Instance;

        public bool huntFinishOff = true;

        public bool huntDesignatedOnly;

        public bool huntUnforbid;

        public int stripSpacingX = 5;

        public int stripSpacingZ = 5;

        private HashSet<int> partyHunters = new HashSet<int>();

        private readonly Dictionary<int, List<Thing>> urgentByMap = new Dictionary<int, List<Thing>>();

        private readonly Dictionary<int, int> urgentTick = new Dictionary<int, int>();

        private readonly List<Designation> stale = new List<Designation>();

        public GameComponent_OrderTools(Game game)
        {
            Instance = this;
        }

        public bool IsPartyHunting(Pawn pawn)
        {
            return partyHunters.Count > 0 && partyHunters.Contains(pawn.thingIDNumber);
        }

        public void SetPartyHunting(Pawn pawn, bool on)
        {
            if (on)
            {
                partyHunters.Add(pawn.thingIDNumber);
            }
            else
            {
                partyHunters.Remove(pawn.thingIDNumber);
            }
        }

        public void ForgetUrgent(Map map)
        {
            urgentTick.Remove(map.uniqueID);
        }

        // 긴급 운반 지정이 붙어 있고 아직 옮길 필요가 있는 물건. 더 옮길 필요가 없어진 물건의 지정은 여기서 지운다.
        public List<Thing> UrgentHaulables(Map map)
        {
            int id = map.uniqueID;
            int tick = Find.TickManager.TicksGame;
            if (!urgentByMap.TryGetValue(id, out List<Thing> list))
            {
                list = new List<Thing>();
                urgentByMap[id] = list;
            }

            if (urgentTick.TryGetValue(id, out int last) && tick - last < HaulRefreshTicks && tick >= last)
            {
                return list;
            }

            urgentTick[id] = tick;
            list.Clear();
            DesignationDef def = OrderToolsUtility.HaulUrgently;
            if (!map.designationManager.AnySpawnedDesignationOfDef(def))
            {
                return list;
            }

            ICollection<Thing> haulables = map.listerHaulables.ThingsPotentiallyNeedingHauling();
            stale.Clear();
            foreach (Designation designation in map.designationManager.SpawnedDesignationsOfDef(def))
            {
                Thing thing = designation.target.Thing;
                if (thing != null && thing.Spawned && haulables.Contains(thing))
                {
                    list.Add(thing);
                }
                else
                {
                    stale.Add(designation);
                }
            }

            foreach (Designation designation in stale)
            {
                map.designationManager.RemoveDesignation(designation);
            }

            stale.Clear();
            return list;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref huntFinishOff, "huntFinishOff", true);
            Scribe_Values.Look(ref huntDesignatedOnly, "huntDesignatedOnly");
            Scribe_Values.Look(ref huntUnforbid, "huntUnforbid");
            Scribe_Values.Look(ref stripSpacingX, "stripSpacingX", 5);
            Scribe_Values.Look(ref stripSpacingZ, "stripSpacingZ", 5);
            Scribe_Collections.Look(ref partyHunters, "partyHunters", LookMode.Value);
            partyHunters ??= new HashSet<int>();
        }
    }

    // 드래그한 칸 안의 물건마다 지정을 거는 도구의 공통 부분.
    public abstract class Designator_Things : Designator
    {
        public override DrawStyleCategoryDef DrawStyleCategory => DrawStyleCategoryDefOf.FilledRectangle;

        public override bool Visible => OrderToolsUtility.Active;

        protected Designator_Things(string key, string icon)
        {
            defaultLabel = ("Yuudong2.OrderTools." + key).Translate();
            defaultDesc = ("Yuudong2.OrderTools." + key + ".Desc").Translate();
            this.icon = OrderToolsUtility.Icon(icon);
            soundDragSustain = SoundDefOf.Designate_DragStandard;
            soundDragChanged = SoundDefOf.Designate_DragStandard_Changed;
            useMouseIcon = true;
        }

        public override AcceptanceReport CanDesignateCell(IntVec3 c)
        {
            if (!c.InBounds(Map) || c.Fogged(Map))
            {
                return false;
            }

            List<Thing> things = c.GetThingList(Map);
            for (int i = 0; i < things.Count; i++)
            {
                if (CanDesignateThing(things[i]).Accepted)
                {
                    return true;
                }
            }

            return false;
        }

        public override void DesignateSingleCell(IntVec3 c)
        {
            List<Thing> things = new List<Thing>(c.GetThingList(Map));
            foreach (Thing thing in things)
            {
                if (CanDesignateThing(thing).Accepted)
                {
                    DesignateThing(thing);
                }
            }
        }

        public override void SelectedUpdate()
        {
            GenUI.RenderMouseoverBracket();
        }
    }

    public class Designator_HaulUrgently : Designator_Things
    {
        protected override DesignationDef Designation => OrderToolsUtility.HaulUrgently;

        public Designator_HaulUrgently() : base("HaulUrgently", "haulUrgently")
        {
            soundSucceeded = SoundDefOf.Designate_Haul;
        }

        public override IEnumerable<FloatMenuOption> RightClickFloatMenuOptions
        {
            get
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.HaulUrgently.Visible".Translate(), () =>
                {
                    CellRect view = OrderToolsUtility.VisibleRect();
                    OrderToolsUtility.Report(OrderToolsUtility.DesignateAll(this, Find.CurrentMap, ThingRequestGroup.HaulableEver, t => !t.def.designateHaulable && view.Contains(t.Position)),
                        "Yuudong2.OrderTools.HaulUrgently.Done", "Yuudong2.OrderTools.HaulUrgently.None");
                });
                yield return new FloatMenuOption("Yuudong2.OrderTools.HaulUrgently.All".Translate(), () =>
                {
                    OrderToolsUtility.Report(OrderToolsUtility.DesignateAll(this, Find.CurrentMap, ThingRequestGroup.HaulableEver, t => !t.def.designateHaulable),
                        "Yuudong2.OrderTools.HaulUrgently.Done", "Yuudong2.OrderTools.HaulUrgently.None");
                });
            }
        }

        public override AcceptanceReport CanDesignateThing(Thing t)
        {
            return t.def != null && t.Spawned && !t.Position.Fogged(t.Map) && (t.def.alwaysHaulable || t.def.EverHaulable)
                && !t.IsInValidBestStorage() && !OrderToolsUtility.Has(t, Designation);
        }

        public override void DesignateThing(Thing t)
        {
            if (t.def.designateHaulable)
            {
                OrderToolsUtility.Add(t, DesignationDefOf.Haul);
            }

            OrderToolsUtility.Add(t, Designation);
            t.SetForbidden(false, false);
            GameComponent_OrderTools.Instance?.ForgetUrgent(t.Map);
        }

        // Shift를 누른 채 지정하면 정착민들이 하던 일을 바로 다시 고른다.
        protected override void FinalizeDesignationSucceeded()
        {
            base.FinalizeDesignationSucceeded();
            if (!OrderToolsUtility.ShiftHeld)
            {
                return;
            }

            foreach (Pawn pawn in Find.CurrentMap.mapPawns.FreeColonistsSpawned)
            {
                pawn.jobs.CheckForJobOverride();
            }
        }
    }

    public class WorkGiver_HaulUrgently : WorkGiver_Scanner
    {
        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            return !OrderToolsUtility.Active || GameComponent_OrderTools.Instance == null || GameComponent_OrderTools.Instance.UrgentHaulables(pawn.Map).Count == 0;
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            List<Thing> things = GameComponent_OrderTools.Instance.UrgentHaulables(pawn.Map);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i].Spawned && HaulAIUtility.PawnCanAutomaticallyHaulFast(pawn, things[i], false))
                {
                    yield return things[i];
                }
            }
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            return HaulAIUtility.HaulToStorageJob(pawn, t, forced);
        }
    }
}
