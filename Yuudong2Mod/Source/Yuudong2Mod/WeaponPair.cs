using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    public enum WeaponPairMode
    {
        Auto,
        Melee,
        Ranged,
    }

    // 정착민별 무기 고정 설정(자동은 저장하지 않는다)과, 누가 어떤 무기를 보조 무기로 넣어 두었는지.
    // 보조 무기를 따로 적어 두어야 운반하려고 소지품에 담은 무기를 꺼내 들지 않는다.
    public class GameComponent_WeaponPair : GameComponent
    {
        public static GameComponent_WeaponPair Instance;

        private Dictionary<string, int> modes = new Dictionary<string, int>();

        private Dictionary<int, int> sidearmOwners = new Dictionary<int, int>();

        private bool sidearmsTracked;

        // 장비 탭에서 보조 무기를 직접 내려놓은 정착민. 다시 직접 무기를 장착할 때까지 알아서 보조 무기를 찾지 않는다.
        private HashSet<int> noAutoSidearm = new HashSet<int>();

        private readonly Dictionary<int, int> nextSidearmSearchTick = new Dictionary<int, int>();

        // 틱과 폰 ID는 세이브마다 다르다. 이전 게임의 대기 시간을 이어받지 않는다.
        private readonly Dictionary<int, int> lastSwapTick = new Dictionary<int, int>();

        internal bool OnCooldown(Pawn pawn, int tick, int cooldown)
        {
            return lastSwapTick.TryGetValue(pawn.thingIDNumber, out int last) && tick >= last && tick - last < cooldown;
        }

        internal void RecordSwap(Pawn pawn, int tick) => lastSwapTick[pawn.thingIDNumber] = tick;

        public GameComponent_WeaponPair(Game game)
        {
            Instance = this;
        }

        public bool IsSidearmOf(Pawn pawn, Thing thing)
        {
            return sidearmOwners.TryGetValue(thing.thingIDNumber, out int owner) && owner == pawn.thingIDNumber;
        }

        // resumeAuto: 플레이어가 장비 탭에서 보조 무기를 내려놓아 꺼 둔 자동 찾기를 다시 켤지. 수선에서 돌려줄 때는 그대로 둔다.
        public void MarkSidearm(Pawn pawn, Thing thing, bool resumeAuto = true)
        {
            sidearmOwners[thing.thingIDNumber] = pawn.thingIDNumber;
            if (resumeAuto)
            {
                noAutoSidearm.Remove(pawn.thingIDNumber);
            }
        }

        public void StopAutoSidearm(Pawn pawn)
        {
            noAutoSidearm.Add(pawn.thingIDNumber);
        }

        public bool AutoSidearmAllowed(Pawn pawn)
        {
            return !noAutoSidearm.Contains(pawn.thingIDNumber);
        }

        public void SearchSidearmNow(Pawn pawn)
        {
            nextSidearmSearchTick.Remove(pawn.thingIDNumber);
        }

        public bool SidearmSearchDue(Pawn pawn, int tick)
        {
            if (nextSidearmSearchTick.TryGetValue(pawn.thingIDNumber, out int next) && tick < next)
            {
                return false;
            }

            nextSidearmSearchTick[pawn.thingIDNumber] = tick + WeaponPairUtility.SidearmSearchInterval + pawn.thingIDNumber % 600;
            return true;
        }

        public override void StartedNewGame()
        {
            sidearmsTracked = true;
        }

        // 이 기록이 없던 때의 세이브에서는 소지품 속 무기를 보조 무기로 본다.
        public override void FinalizeInit()
        {
            if (sidearmsTracked)
            {
                return;
            }

            sidearmsTracked = true;
            foreach (Pawn pawn in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction)
            {
                if (pawn.inventory == null || !WeaponPairUtility.Eligible(pawn))
                {
                    continue;
                }

                foreach (Thing thing in pawn.inventory.innerContainer)
                {
                    if (WeaponPairUtility.IsWeapon(thing))
                    {
                        MarkSidearm(pawn, thing);
                    }
                }
            }
        }

        public WeaponPairMode ModeOf(Pawn pawn)
        {
            return modes.Count > 0 && modes.TryGetValue(pawn.GetUniqueLoadID(), out int mode) ? (WeaponPairMode)mode : WeaponPairMode.Auto;
        }

        public void SetMode(Pawn pawn, WeaponPairMode mode)
        {
            if (mode == WeaponPairMode.Auto)
            {
                modes.Remove(pawn.GetUniqueLoadID());
            }
            else
            {
                modes[pawn.GetUniqueLoadID()] = (int)mode;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref modes, "modes", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref sidearmOwners, "sidearmOwners", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref sidearmsTracked, "sidearmsTracked");
            Scribe_Collections.Look(ref noAutoSidearm, "noAutoSidearm", LookMode.Value);
            noAutoSidearm ??= new HashSet<int>();
            modes ??= new Dictionary<string, int>();
            sidearmOwners ??= new Dictionary<int, int>();
        }
    }

    // 정착민이 근접 무기와 원거리 무기를 하나씩 함께 지닌다. 손에 들지 않은 쪽은 소지품에 있다.
    // 주기적으로 검사하지 않고, 근접 공격을 시작할 때와 사격할 무기를 고를 때만 바꿔 든다.
    public static class WeaponPairUtility
    {
        private const int SwapCooldownTicks = 30;

        public const int SidearmSearchInterval = 2500;

        private static bool unloadRetry;

        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.WeaponPair);

        public static bool IsWeapon(Thing thing)
        {
            ThingDef def = thing.def;
            return def.equipmentType == EquipmentType.Primary && (def.IsRangedWeapon || def.IsMeleeWeapon) && thing is ThingWithComps;
        }

        public static bool Eligible(Pawn pawn)
        {
            return pawn.inventory != null && pawn.equipment != null && pawn.Faction != null && pawn.Faction.IsPlayer && pawn.RaceProps.Humanlike;
        }

        public static ThingWithComps Stowed(Pawn pawn, bool ranged)
        {
            GameComponent_WeaponPair tracker = GameComponent_WeaponPair.Instance;
            ThingOwner<Thing> held = pawn.inventory.innerContainer;
            for (int i = 0; tracker != null && i < held.Count; i++)
            {
                Thing thing = held[i];
                if (thing.def.IsRangedWeapon == ranged && IsWeapon(thing) && tracker.IsSidearmOf(pawn, thing))
                {
                    return (ThingWithComps)thing;
                }
            }

            return null;
        }

        // 손에 든 무기와 종류가 다른, 소지품 속 무기 하나. 바닐라의 소지품 내려놓기에서 지킨다.
        public static bool IsKeptSidearm(Pawn pawn, Thing thing)
        {
            if (!IsWeapon(thing) || !Eligible(pawn))
            {
                return false;
            }

            ThingWithComps primary = pawn.equipment.Primary;
            if (primary != null && IsWeapon(primary) && primary.def.IsRangedWeapon == thing.def.IsRangedWeapon)
            {
                return false;
            }

            return Stowed(pawn, thing.def.IsRangedWeapon) == thing;
        }

        public static WeaponPairMode ModeOf(Pawn pawn)
        {
            return GameComponent_WeaponPair.Instance?.ModeOf(pawn) ?? WeaponPairMode.Auto;
        }

        public static bool Swap(Pawn pawn, ThingWithComps stowed, bool ignoreCooldown = false)
        {
            int tick = Find.TickManager.TicksGame;
            GameComponent_WeaponPair tracker = GameComponent_WeaponPair.Instance;
            if (!ignoreCooldown && tracker?.OnCooldown(pawn, tick, SwapCooldownTicks) == true)
            {
                return false;
            }

            if (!EquipmentUtility.CanEquip(stowed, pawn, out string _, false))
            {
                return false;
            }

            ThingWithComps current = pawn.equipment.Primary;
            if (current != null && !pawn.equipment.TryTransferEquipmentToContainer(current, pawn.inventory.innerContainer))
            {
                return false;
            }

            if (current != null)
            {
                GameComponent_WeaponPair.Instance?.MarkSidearm(pawn, current);
            }

            pawn.inventory.innerContainer.Remove(stowed);
            pawn.equipment.AddEquipment(stowed);
            tracker?.RecordSwap(pawn, tick);
            return true;
        }

        private static bool HostileAdjacent(Pawn pawn)
        {
            Map map = pawn.Map;
            IntVec3 position = pawn.Position;
            for (int i = 0; i < 8; i++)
            {
                IntVec3 c = position + GenAdj.AdjacentCells[i];
                if (!c.InBounds(map))
                {
                    continue;
                }

                List<Thing> things = map.thingGrid.ThingsListAtFast(c);
                for (int j = 0; j < things.Count; j++)
                {
                    if (things[j] is Pawn other && !other.Downed && other.HostileTo(pawn))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // 근접 공격을 시작하기 직전: 손에 총을 들고 있고 소지품에 근접 무기가 있으면 바꿔 든다.
        public static bool DrawMelee(Pawn pawn)
        {
            if (pawn.inventory == null || pawn.inventory.innerContainer.Count == 0 || !Eligible(pawn))
            {
                return false;
            }

            ThingWithComps primary = pawn.equipment.Primary;
            if ((primary != null && !primary.def.IsRangedWeapon) || ModeOf(pawn) == WeaponPairMode.Ranged)
            {
                return false;
            }

            ThingWithComps melee = Stowed(pawn, false);
            return melee != null && Swap(pawn, melee);
        }

        // 사격할 무기를 고르기 직전: 손에 근접 무기를 들고 있고, 붙어 있는 적이 없고, 소지품에 원거리 무기가 있으면 바꿔 든다.
        public static bool DrawRanged(Pawn pawn, Thing target)
        {
            if (pawn.inventory == null || pawn.inventory.innerContainer.Count == 0 || !Eligible(pawn) || !pawn.Spawned)
            {
                return false;
            }

            ThingWithComps primary = pawn.equipment.Primary;
            if ((primary != null && primary.def.IsRangedWeapon) || pawn.stances.FullBodyBusy || ModeOf(pawn) == WeaponPairMode.Melee)
            {
                return false;
            }

            ThingWithComps ranged = Stowed(pawn, true);
            if (ranged == null || (target != null && target.Spawned && pawn.Position.AdjacentTo8WayOrInside(target.Position)) || HostileAdjacent(pawn))
            {
                return false;
            }

            return Swap(pawn, ranged);
        }

        public static void SetMode(Pawn pawn, WeaponPairMode mode)
        {
            GameComponent_WeaponPair.Instance?.SetMode(pawn, mode);
            if (mode == WeaponPairMode.Auto)
            {
                return;
            }

            bool wantRanged = mode == WeaponPairMode.Ranged;
            ThingWithComps primary = pawn.equipment.Primary;
            if (primary != null && IsWeapon(primary) && primary.def.IsRangedWeapon == wantRanged)
            {
                return;
            }

            ThingWithComps stowed = Stowed(pawn, wantRanged);
            if (stowed != null)
            {
                Swap(pawn, stowed, true);
            }
        }

        // 근접·원거리로 나눠 적고, 지금 손에 든 쪽을 표시한다.
        private static string CommandDesc(Thing primary, Thing other)
        {
            Thing melee = primary != null && primary.def.IsMeleeWeapon ? primary : (other.def.IsMeleeWeapon ? other : null);
            Thing ranged = primary != null && primary.def.IsRangedWeapon ? primary : (other.def.IsRangedWeapon ? other : null);
            return "Yuudong2.WeaponPair.CommandDesc".Translate(WeaponLine(melee, primary), WeaponLine(ranged, primary));
        }

        private static string WeaponLine(Thing weapon, Thing primary)
        {
            if (weapon == null)
            {
                return "-";
            }

            return weapon == primary ? "Yuudong2.WeaponPair.InHand".Translate(weapon.LabelCap).ToString() : weapon.LabelCap;
        }

        public static string ModeLabel(WeaponPairMode mode)
        {
            return ("Yuudong2.WeaponPair.Mode." + mode).Translate();
        }

        public static IEnumerable<Gizmo> Gizmos(Pawn pawn)
        {
            ThingWithComps primary = pawn.equipment.Primary;
            ThingWithComps other = primary != null && IsWeapon(primary) ? Stowed(pawn, !primary.def.IsRangedWeapon) : Stowed(pawn, true) ?? Stowed(pawn, false);
            if (other == null)
            {
                yield break;
            }

            WeaponPairMode mode = ModeOf(pawn);
            yield return new Command_WeaponPair
            {
                pawns = new List<Pawn> { pawn },
                defaultLabel = "Yuudong2.WeaponPair.Command".Translate(ModeLabel(mode)),
                defaultDesc = CommandDesc(primary, other),
                icon = other.def.uiIcon,
                iconAngle = other.def.uiIconAngle,
                defaultIconColor = other.DrawColor,
            };
        }

        // 다른 종류의 무기를 새로 들 때: 들고 있던 무기를 떨어뜨리지 않고 소지품에 넣는다. 같은 종류를 이미 지니고 있으면 바닐라대로 떨어뜨린다.
        public static bool StowInsteadOfDrop(Pawn pawn, ThingWithComps incoming)
        {
            ThingWithComps primary = pawn.equipment.Primary;
            if (primary == null || !Eligible(pawn) || !IsWeapon(primary) || !IsWeapon(incoming) || primary.def.IsRangedWeapon == incoming.def.IsRangedWeapon)
            {
                return false;
            }

            if (Stowed(pawn, primary.def.IsRangedWeapon) != null)
            {
                return false;
            }

            if (!pawn.equipment.TryTransferEquipmentToContainer(primary, pawn.inventory.innerContainer))
            {
                return false;
            }

            GameComponent_WeaponPair.Instance?.MarkSidearm(pawn, primary);
            return true;
        }

        // 정착민이 한가할 때: 근접·원거리 무기를 하나씩 지니도록, 없는 종류 중 가장 좋은 무기를 찾아 장착하러 간다.
        // 맨손인데 소지품에 무기가 있으면 먼저 꺼내 든다. 새로 든 무기와 종류가 다른 무기는 소지품으로 들어간다(StowInsteadOfDrop).
        public static Job AutoArmJob(Pawn pawn)
        {
            GameComponent_WeaponPair tracker = GameComponent_WeaponPair.Instance;
            // 무기를 작업대에 맡겨 둔 동안에는 다른 무기를 찾아 들지 않는다.
            if (tracker == null || !CanArmItself(pawn) || ApparelRepairUtility.IsRepairingWeapons(pawn) || !tracker.AutoSidearmAllowed(pawn) || !tracker.SidearmSearchDue(pawn, Find.TickManager.TicksGame))
            {
                return null;
            }

            bool meleeFirst = ModeOf(pawn) == WeaponPairMode.Melee || !CanShoot(pawn);
            if (pawn.equipment.Primary == null)
            {
                ThingWithComps stowed = Stowed(pawn, !meleeFirst) ?? Stowed(pawn, meleeFirst);
                if (stowed != null)
                {
                    Swap(pawn, stowed, true);
                }
            }

            foreach (bool ranged in meleeFirst ? new[] { false, true } : new[] { true, false })
            {
                if (Carries(pawn, ranged) || (ranged && !CanShoot(pawn)))
                {
                    continue;
                }

                Thing best = BestWeapon(pawn, ranged);
                if (best != null)
                {
                    return JobMaker.MakeJob(JobDefOf.Equip, best);
                }
            }

            return null;
        }

        private static bool CanArmItself(Pawn pawn)
        {
            return pawn.Spawned && pawn.IsColonist && Eligible(pawn) && pawn.Map.IsPlayerHome && !pawn.Drafted && !pawn.InMentalState && !pawn.IsQuestLodger()
                && !pawn.WorkTagIsDisabled(WorkTags.Violent) && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation);
        }

        // 난투가는 총을 들면 기분이 나빠지므로 원거리 무기를 지니지 않는다.
        private static bool CanShoot(Pawn pawn)
        {
            return !pawn.WorkTagIsDisabled(WorkTags.Shooting) && (pawn.story == null || !pawn.story.traits.HasTrait(TraitDefOf.Brawler));
        }

        // 그 종류의 무기를 손에 들었거나 소지품에 넣어 두었는지.
        private static bool Carries(Pawn pawn, bool ranged)
        {
            ThingWithComps primary = pawn.equipment.Primary;
            return (primary != null && IsWeapon(primary) && primary.def.IsRangedWeapon == ranged) || Stowed(pawn, ranged) != null;
        }

        private static Thing BestWeapon(Pawn pawn, bool ranged)
        {
            Thing best = null;
            float bestScore = 0f;
            List<Thing> weapons = pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon);
            for (int i = 0; i < weapons.Count; i++)
            {
                Thing thing = weapons[i];
                if (!thing.Spawned || thing.def.IsRangedWeapon != ranged || !IsWeapon(thing) || !AutoPickable(thing.def) || thing.IsForbidden(pawn) || thing.IsBurning())
                {
                    continue;
                }

                float score = WeaponScore(thing, ranged);
                if (score > bestScore && AutoEquippable(pawn, thing))
                {
                    best = thing;
                    bestScore = score;
                }
            }

            return best;
        }

        // 알아서 찾아 드는 것은 의류 정책 창에 나오는 무기(무기 분류 아래)뿐이다. 모드가 들 수 있게 만든 목재·맥주잔 같은 것은 고르지 않는다.
        public static bool AutoPickable(ThingDef def)
        {
            return PolicyWeaponsUtility.InScope(def);
        }

        private static float WeaponScore(Thing thing, bool ranged)
        {
            return ranged ? thing.MarketValue : thing.GetStatValue(StatDefOf.MeleeWeapon_AverageDPS);
        }

        // 유대 무기는 고르지 않는다. 장착하면 그 정착민에게 묶여 되돌릴 수 없다.
        private static bool AutoEquippable(Pawn pawn, Thing thing)
        {
            if (thing.TryGetComp<CompBladelinkWeapon>() != null || MassUtility.WillBeOverEncumberedAfterPickingUp(pawn, thing, 1))
            {
                return false;
            }

            if (PolicyWeaponsUtility.Active && !PolicyWeaponsUtility.AllowsPickup(pawn, thing))
            {
                return false;
            }

            if (pawn.Ideo != null && pawn.Ideo.GetDispositionForWeapon(thing.def) == IdeoWeaponDisposition.Despised)
            {
                return false;
            }

            return EquipmentUtility.CanEquip(thing, pawn, out string _, false) && pawn.CanReserveAndReach(thing, PathEndMode.ClosestTouch, pawn.NormalMaxDanger());
        }

        // 장비 목록이 탭을 마지막으로 연 폰과 이전 게임을 붙들지 않게 한다.
        private static readonly ConditionalWeakTable<Pawn, List<Thing>> equipmentRows = new();
        private static readonly ConditionalWeakTable<Pawn, List<Thing>> inventoryRows = new();

        private static bool ShownAsEquipment(Pawn pawn, Thing thing)
        {
            GameComponent_WeaponPair tracker = GameComponent_WeaponPair.Instance;
            return tracker != null && IsWeapon(thing) && tracker.IsSidearmOf(pawn, thing);
        }

        // 장비 탭: 보조 무기는 소지품이 아니라 장비 칸에 보여 준다.
        public static List<Thing> EquipmentForGearTab(Pawn_EquipmentTracker equipment)
        {
            List<Thing> gearTabEquipment = equipmentRows.GetOrCreateValue(equipment.pawn);
            gearTabEquipment.Clear();
            gearTabEquipment.AddRange(equipment.AllEquipmentListForReading);
            Pawn pawn = equipment.pawn;
            if (Eligible(pawn))
            {
                foreach (Thing thing in pawn.inventory.innerContainer)
                {
                    if (ShownAsEquipment(pawn, thing))
                    {
                        gearTabEquipment.Add(thing);
                    }
                }
            }

            return gearTabEquipment;
        }

        public static List<Thing> InventoryForGearTab(Pawn_InventoryTracker inventory)
        {
            List<Thing> gearTabInventory = inventoryRows.GetOrCreateValue(inventory.pawn);
            gearTabInventory.Clear();
            Pawn pawn = inventory.pawn;
            bool eligible = Eligible(pawn);
            foreach (Thing thing in inventory.innerContainer)
            {
                if (!eligible || !ShownAsEquipment(pawn, thing))
                {
                    gearTabInventory.Add(thing);
                }
            }

            return gearTabInventory;
        }

        // 지키는 보조 무기가 "내려놓을 물건"으로 뽑혔으면 잠깐 빼고 다시 물어 다음 물건을 받는다.
        public static void SkipSidearm(Pawn_InventoryTracker inventory, ref ThingCount result)
        {
            Thing thing = result.Thing;
            if (unloadRetry || thing == null || !IsKeptSidearm(inventory.pawn, thing))
            {
                return;
            }

            inventory.innerContainer.Remove(thing);
            try
            {
                unloadRetry = true;
                try
                {
                    result = inventory.FirstUnloadableThing;
                }
                finally
                {
                    unloadRetry = false;
                }

                SkipSidearm(inventory, ref result);
            }
            finally
            {
                inventory.innerContainer.TryAdd(thing, false);
            }
        }
    }
}
