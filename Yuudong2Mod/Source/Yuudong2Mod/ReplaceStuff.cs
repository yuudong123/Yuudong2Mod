using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    // Replace Stuff의 재질 교체 기능만 포팅. 건물을 해체하지 않고 그 자리에서 재질만 바꾼다.
    // 원본과 달리 모든 예약 메서드를 패치하지 않고, 교체 중 판정은 대응표로 바로 찾는다.
    public class ReplaceFrame : Frame
    {
        private const float MaxDeconstructWork = 3000f;

        public Thing oldThing;
        public ThingDef oldStuff;

        // 벽 교체(다른 벽으로 바꾸거나 환풍벽 방향을 바꾸는 경우)일 때 원래 벽의 Def. 재질만 바꾸거나 예전 저장 파일이면 null이다.
        public ThingDef oldDef;

        public bool IsWallSwap => oldDef != null;

        public float WorkToReplace => def.entityDefToBuild.GetStatValueAbstract(StatDefOf.WorkToBuild, Stuff);

        public float WorkToDeconstruct => ReplaceStuffUtility.WorkToDeconstruct(IsWallSwap ? oldDef : def.entityDefToBuild, oldStuff);

        public float TotalWork => WorkToDeconstruct + WorkToReplace;

        public override string Label
        {
            get
            {
                string text = def.entityDefToBuild.label + "Yuudong2.Replace.Tag".Translate();
                return Stuff != null ? Stuff.label + " " + text : text;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref oldThing, "oldThing");
            Scribe_Defs.Look(ref oldStuff, "oldStuff");
            Scribe_Defs.Look(ref oldDef, "oldDef");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                // 맵을 불러올 때 기존 건물과 프레임이 서로를 지우지 않도록 스폰 전에 등록한다.
                ReplaceStuffUtility.Register(this);
            }
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            ReplaceStuffUtility.Register(this);
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            ReplaceStuffUtility.Unregister(this);
            base.DeSpawn(mode);
        }

        public int TotalStuffNeeded()
        {
            return ReplaceStuffUtility.StuffCountFor(def.entityDefToBuild, Stuff);
        }

        public void CompleteReplace(Pawn worker)
        {
            if (IsWallSwap && oldThing != null && oldThing.Spawned)
            {
                WallSwapUtility.FinalizeSwap(this, worker);
                return;
            }

            if (oldThing != null && oldThing.Spawned)
            {
                ReplaceStuffUtility.FinalizeReplace(oldThing, Stuff, worker);
                resourceContainer.ClearAndDestroyContents();
                Destroy();
                if (worker != null)
                {
                    worker.records.Increment(RecordDefOf.ThingsConstructed);
                }
            }
            else
            {
                // 수정: 기존 건물이 어떤 이유로든 사라졌으면 재료를 떨구지 않고 새 재질로 건물을 지어 마무리한다.
                Log.Warning("[Yuudong2Mod] 재질 교체 대상 건물이 사라져서 새 재질로 새로 지었습니다: " + LabelEntityToBuild);
                Map map = Map;
                IntVec3 position = Position;
                Rot4 rotation = Rotation;
                Faction faction = Faction;
                resourceContainer.ClearAndDestroyContents();
                Destroy();
                if (def.entityDefToBuild is ThingDef builtDef)
                {
                    Thing built = ThingMaker.MakeThing(builtDef, Stuff);
                    built.SetFactionDirect(faction);
                    CompQuality quality = built.TryGetComp<CompQuality>();
                    if (quality != null && worker != null)
                    {
                        quality.SetQuality(QualityUtility.GenerateQualityCreatedByPawn(worker, SkillDefOf.Construction), ArtGenerationContext.Colony);
                    }

                    GenSpawn.Spawn(built, position, map, rotation, WipeMode.FullRefund);
                }
            }
        }

        public void FailReplace(Pawn worker)
        {
            float deconstructWork = WorkToDeconstruct;
            workDone = Mathf.Min(workDone, deconstructWork);
            if (workDone >= deconstructWork)
            {
                GenLeaving.DoLeavingsFor(this, Map, DestroyMode.FailConstruction);
                MoteMaker.ThrowText(DrawPos, Map, "TextMote_ConstructionFail".Translate());
                if (Faction == Faction.OfPlayer && WorkToReplace > 1400f)
                {
                    Messages.Message("MessageConstructionFailed".Translate(LabelEntityToBuild, worker.LabelShort, worker.Named("WORKER")),
                        new TargetInfo(Position, Map), MessageTypeDefOf.NegativeEvent);
                }
            }
        }

        public override string GetInspectString()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("ContainedResources".Translate() + ":");
            foreach (ThingDefCountClass cost in ReplaceStuffUtility.MaterialCost(this))
            {
                builder.AppendLine(cost.thingDef.LabelCap + ": " + resourceContainer.TotalStackCountOfDef(cost.thingDef) + " / " + cost.count);
            }

            builder.Append("WorkLeft".Translate() + ": " + WorkLeft.ToStringWorkAmount());
            return builder.ToString();
        }

        public static float MaxDeconstruct => MaxDeconstructWork;
    }

    internal static class ReplaceStuffUtility
    {
        private const string FrameDefPrefix = "Yuudong2_ReplaceFrame_";

        private static readonly Dictionary<ThingDef, ThingDef> frameDefs = new Dictionary<ThingDef, ThingDef>();
        private static readonly ConditionalWeakTable<Thing, ReplaceFrame> framesByOldThing = new ConditionalWeakTable<Thing, ReplaceFrame>();
        private static readonly Dictionary<(BuildableDef, ThingDef), List<ThingDefCountClass>> costCache = new Dictionary<(BuildableDef, ThingDef), List<ThingDefCountClass>>();

        private static readonly Func<Thing, DestroyMode, Func<int, int>> leaveCalculator =
            AccessTools.MethodDelegate<Func<Thing, DestroyMode, Func<int, int>>>(AccessTools.Method(typeof(GenLeaving), "GetBuildingResourcesLeaveCalculator"));

        private static readonly AccessTools.FieldRef<StatDef, StatWorker> statWorker = AccessTools.FieldRefAccess<StatDef, StatWorker>("workerInt");
        private static readonly FieldInfo temporaryStatCache = AccessTools.Field(typeof(StatWorker), "temporaryStatCache");
        private static readonly FieldInfo immutableStatCache = AccessTools.Field(typeof(StatWorker), "immutableStatCache");

        // ---------- 프레임 Def 생성 (바닐라 암시적 Def 생성 단계에서 호출) ----------

        public static void GenerateFrameDefs(bool hotReload)
        {
            if (hotReload)
            {
                return;
            }

            ModContentPack content = LoadedModManager.GetMod<Yuudong2ModSettingsMod>()?.Content;
            foreach (ThingDef def in new List<ThingDef>(DefDatabase<ThingDef>.AllDefsListForReading))
            {
                if (def.designationCategory == null || !def.IsBuildingArtificial || def.IsFrame || def.IsBlueprint
                    || (!def.MadeFromStuff && !WallSwapUtility.GloomyWalls.Contains(def.defName)))
                {
                    continue;
                }

                ThingDef frame = NewFrameDef(def, content);
                frameDefs[def] = frame;
                DefGenerator.AddImpliedDef(frame);
            }
        }

        private static ThingDef NewFrameDef(ThingDef def, ModContentPack content)
        {
            ThingDef frame = new ThingDef
            {
                defName = FrameDefPrefix + def.defName,
                label = def.label + "Yuudong2.Replace.Tag".Translate(),
                description = def.description,
                isFrameInt = true,
                category = ThingCategory.Building,
                thingClass = typeof(ReplaceFrame),
                altitudeLayer = AltitudeLayer.BuildingOnTop,
                useHitPoints = true,
                selectable = true,
                drawerType = DrawerType.RealtimeOnly,
                building = new BuildingProperties { isEdifice = false },
                scatterableOnMapGen = false,
                leaveResourcesWhenKilled = true,
                size = def.size,
                fillPercent = 0.2f,
                pathCost = 10,
                passability = def.passability,
                rotatable = def.rotatable,
                constructEffect = def.constructEffect,
                constructionSkillPrerequisite = def.constructionSkillPrerequisite,
                artisticSkillPrerequisite = def.artisticSkillPrerequisite,
                clearBuildingArea = false,
                stuffCategories = def.stuffCategories,
                entityDefToBuild = def,
                modContentPack = content,
            };
            // 게임은 암시적 Def의 이름 해시를 나중에 매긴다. 해시셋·사전에 넣거나 찾을 때 어긋나지 않게 바로 매긴다.
            frame.ResolveDefNameHash();
            frame.comps.Add(new CompProperties_Forbiddable());
            frame.SetStatBaseValue(StatDefOf.MaxHitPoints, def.BaseMaxHitPoints * 0.25f);
            frame.SetStatBaseValue(StatDefOf.Beauty, -8f);
            return frame;
        }

        // 수정: 예전에는 만든 프레임 Def를 해시셋에서 찾았는데, 넣을 때 Def 이름 해시가 아직 0이라 늘 못 찾았다.
        // 그래서 교체 프레임과 원래 건물이 서로를 지우지 않는 판정(SpawningWipes)이 듣지 않아, 중력부양선이 내릴 때 둘 중 하나가 지워졌다.
        public static bool IsReplaceFrameDef(BuildableDef def)
        {
            return def is ThingDef thingDef && thingDef.thingClass == typeof(ReplaceFrame);
        }

        // ---------- 교체 중 판정 ----------

        public static void Register(ReplaceFrame frame)
        {
            if (frame.oldThing == null)
            {
                return;
            }

            framesByOldThing.AddOrUpdate(frame.oldThing, frame);
        }

        public static void Unregister(ReplaceFrame frame)
        {
            if (frame.oldThing != null && framesByOldThing.TryGetValue(frame.oldThing, out ReplaceFrame current) && current == frame)
            {
                framesByOldThing.Remove(frame.oldThing);
            }
        }

        // 교체 작업이 시작된 건물은 작업대·포탑으로 쓰지 않는다.
        public static bool IsBeingReplaced(Thing thing)
        {
            return thing != null && framesByOldThing.TryGetValue(thing, out ReplaceFrame frame) && frame.Spawned && frame.workDone > 0f;
        }

        // 이미 교체 프레임이 있으면 건물 대신 그 프레임을 바꾼다.
        public static bool HasReplaceFrame(Thing thing)
        {
            return framesByOldThing.TryGetValue(thing, out ReplaceFrame frame) && frame.Spawned;
        }

        // ---------- 비용과 작업량 ----------

        public static int StuffCountFor(BuildableDef def, ThingDef stuff)
        {
            return Mathf.Max(1, Mathf.RoundToInt(def.costStuffCount / stuff.VolumePerUnit));
        }

        public static List<ThingDefCountClass> MaterialCost(ReplaceFrame frame)
        {
            if (frame.IsWallSwap)
            {
                return frame.def.entityDefToBuild.CostListAdjusted(frame.Stuff);
            }

            (BuildableDef, ThingDef) key = (frame.def.entityDefToBuild, frame.Stuff);
            if (!costCache.TryGetValue(key, out List<ThingDefCountClass> cost))
            {
                cost = new List<ThingDefCountClass> { new ThingDefCountClass(frame.Stuff, StuffCountFor(key.Item1, key.Item2)) };
                costCache[key] = cost;
            }

            return cost;
        }

        public static float WorkToDeconstruct(BuildableDef built, ThingDef oldStuff)
        {
            return Mathf.Min(built.GetStatValueAbstract(StatDefOf.WorkToBuild, oldStuff), ReplaceFrame.MaxDeconstruct);
        }

        // ---------- 교체 가능 여부와 실행 ----------

        public static bool CanReplaceStuffFor(ThingDef stuff, Thing thing, BuildableDef matchDef = null)
        {
            if (stuff == null || (thing.Faction != Faction.OfPlayer && thing.Faction != null))
            {
                return false;
            }

            BuildableDef built = GenConstruct.BuiltDefOf(thing.def);
            if (built == null || (matchDef != null && built != matchDef))
            {
                return false;
            }

            if (thing is Blueprint blueprint)
            {
                if (blueprint is Blueprint_Install || blueprint.EntityToBuildStuff() == stuff)
                {
                    return false;
                }
            }
            else if (thing is Frame frame)
            {
                if (frame.EntityToBuildStuff() == stuff)
                {
                    return false;
                }
            }
            else if (!frameDefs.ContainsKey(thing.def) || thing.Stuff == stuff || HasReplaceFrame(thing))
            {
                return false;
            }

            if (!GenConstruct.CanBuildOnTerrain(built, thing.Position, thing.Map, thing.Rotation, thing, stuff))
            {
                return false;
            }

            foreach (ThingDef allowed in GenStuff.AllowedStuffsFor(built))
            {
                if (allowed == stuff)
                {
                    return true;
                }
            }

            return false;
        }

        public static Thing FindReplaceable(IntVec3 cell, Map map, ThingDef stuff, BuildableDef matchDef = null, Rot4? rotation = null)
        {
            Thing fallback = null;
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                Thing thing = things[i];
                if (thing.Position != cell || (rotation.HasValue && thing.Rotation != rotation.Value && !RotationIrrelevant(thing.def)))
                {
                    continue;
                }

                if (!CanReplaceStuffFor(stuff, thing, matchDef))
                {
                    continue;
                }

                // 청사진이나 건설 중인 프레임이 있으면 그쪽을 먼저 바꾼다.
                if (thing is Blueprint_Build || thing is Frame)
                {
                    return thing;
                }

                fallback = fallback ?? thing;
            }

            return fallback;
        }

        public static bool RotationIrrelevant(ThingDef def)
        {
            ThingDef built = GenConstruct.BuiltDefOf(def) as ThingDef ?? def;
            return !built.rotatable || typeof(Building_Door).IsAssignableFrom(built.thingClass);
        }

        // 단일 건설과 묶음 복제가 같은 배치 판정에 맞춰 같은 교체 경로를 사용한다.
        internal static bool TryReplaceAt(ThingDef def, ThingDef stuff, IntVec3 cell, Map map, Rot4 rotation)
        {
            if (stuff == null || !def.MadeFromStuff || DebugSettings.godMode || def.GetStatValueAbstract(StatDefOf.WorkToBuild, stuff) == 0f)
            {
                return false;
            }
            if (typeof(Building_Door).IsAssignableFrom(def.thingClass))
            {
                rotation = DoorUtility.DoorRotationAt(cell, map, def.building.preferConnectingToFences);
            }
            Thing replaceable = FindReplaceable(cell, map, stuff, def, rotation);
            if (replaceable == null)
            {
                return false;
            }
            DoReplace(replaceable, stuff);
            return true;
        }

        public static void DoReplace(Thing thing, ThingDef stuff)
        {
            IntVec3 position = thing.Position;
            Rot4 rotation = thing.Rotation;
            Map map = thing.Map;
            CellRect rect = GenAdj.OccupiedRect(position, rotation, thing.def.size);

            if (thing is ReplaceFrame replaceFrame)
            {
                Thing target = replaceFrame.oldThing;
                float progress = Mathf.Min(replaceFrame.workDone, replaceFrame.WorkToDeconstruct);
                replaceFrame.Destroy(DestroyMode.Cancel);
                ThingDef swapTo = replaceFrame.IsWallSwap ? replaceFrame.def.entityDefToBuild as ThingDef : null;
                if (target != null && target.Spawned && (swapTo != null || target.Stuff != stuff))
                {
                    ReplaceFrame newFrame = PlaceReplaceFrame(target, stuff, swapTo, replaceFrame.Rotation);
                    if (newFrame != null)
                    {
                        newFrame.workDone = progress;
                    }
                }
            }
            else if (thing is Blueprint_Build || thing is Frame)
            {
                BuildableDef built = thing.def.entityDefToBuild;
                var blueprint = thing as Blueprint_Build;
                var frame = thing as Frame;
                var source = thing.StyleSourcePrecept;
                var style = thing.StyleDef;
                var color = blueprint?.glowerColorOverride ?? frame?.glowerColorOverride;
                var storage = thing as IStorageGroupMember;
                var settings = storage?.ThingStoreSettings;
                var group = storage?.Group;
                if (group != null)
                {
                    storage.SetStorageGroup(null, removeIfEmpty: false);
                }
                var component = RebuildBillsComponent.For(map);
                var bills = component?.Take(thing);
                thing.Destroy(DestroyMode.Cancel);
                Blueprint_Build replacement = GenConstruct.PlaceBlueprintForBuild(built, position, map, rotation, Faction.OfPlayer, stuff, source, style);
                component?.Store(replacement, bills);
                replacement.glowerColorOverride = color;
                if (blueprint != null)
                {
                    replacement.selectedStyleDef = blueprint.selectedStyleDef;
                    replacement.styleOverridden = blueprint.styleOverridden;
                }
                if (replacement is Blueprint_Storage next)
                {
                    if (settings != null)
                    {
                        next.settings.CopyFrom(settings);
                    }
                    next.SetStorageGroup(group);
                }
            }
            else if (DebugSettings.godMode)
            {
                FinalizeReplace(thing, stuff);
            }
            else
            {
                PlaceReplaceFrame(thing, stuff);
            }

            FleckMaker.ThrowMetaPuffs(rect, map);
        }

        // targetDef가 있으면 벽 교체(다른 벽으로 바꾸기), 없으면 같은 건물의 재질 교체다.
        public static ReplaceFrame PlaceReplaceFrame(Thing oldThing, ThingDef stuff, ThingDef targetDef = null, Rot4? rotation = null)
        {
            ThingDef built = targetDef ?? oldThing.def;
            if (!frameDefs.TryGetValue(built, out ThingDef frameDef))
            {
                return null;
            }

            ReplaceFrame frame = (ReplaceFrame)ThingMaker.MakeThing(frameDef, built.MadeFromStuff ? stuff : null);
            frame.SetFactionDirect(Faction.OfPlayer);
            oldThing.SetFaction(Faction.OfPlayer);
            frame.oldThing = oldThing;
            frame.oldStuff = oldThing.Stuff;
            bool swap = targetDef != null && (targetDef != oldThing.def || (rotation.HasValue && rotation.Value != oldThing.Rotation));
            frame.oldDef = swap ? oldThing.def : null;
            Map map = oldThing.Map;
            SpawnWithoutWipe(frame, oldThing.Position, map, rotation ?? oldThing.Rotation, false);
            if (!oldThing.Spawned)
            {
                Log.Error("[Yuudong2Mod] 교체 프레임을 놓는 중에 " + oldThing.LabelCap + "이(가) 사라졌습니다. 이 로그를 알려 주세요.");
            }

            return frame;
        }

        // GenSpawn.Spawn과 같지만 그 칸의 기존 물건을 지우는 판정(SpawningWipes)을 거치지 않는다.
        // 수정: 교체 프레임을 놓는 순간 기존 건물이 지워지던 문제. 판정 패치가 어떤 경로로든 우회되면 건물이 사라지므로 판정 자체를 쓰지 않는다.
        public static void SpawnWithoutWipe(Thing thing, IntVec3 position, Map map, Rot4 rotation, bool respawningAfterLoad)
        {
            thing.Rotation = rotation;
            thing.Position = position;
            thing.holdingOwner?.Remove(thing);
            thing.SpawnSetup(map, respawningAfterLoad);
        }

        // 교체 대상으로 등록된 건물인가 (프레임이 아직 스폰 전이어도, 불러오기 중이어도).
        public static bool IsReplaceTarget(Thing thing)
        {
            return thing != null && framesByOldThing.TryGetValue(thing, out ReplaceFrame _);
        }

        public static bool HasFrameDefFor(ThingDef def)
        {
            return frameDefs.ContainsKey(def);
        }

        public static ReplaceFrame FrameFor(Thing thing)
        {
            return framesByOldThing.TryGetValue(thing, out ReplaceFrame frame) && frame.Spawned ? frame : null;
        }

        public static void FinalizeReplace(Thing thing, ThingDef stuff, Pawn worker = null)
        {
            DropOldStuff(thing);
            thing.SetStuffDirect(stuff);
            RemoveFromStatCaches(thing);
            thing.HitPoints = thing.MaxHitPoints;
            thing.Notify_ColorChanged();
            if (worker != null)
            {
                CompQuality quality = thing.TryGetComp<CompQuality>();
                if (quality != null)
                {
                    quality.SetQuality(QualityUtility.GenerateQualityCreatedByPawn(worker, SkillDefOf.Construction), ArtGenerationContext.Colony);
                    QualityUtility.SendCraftNotification(thing, worker);
                }
            }
        }

        // 해체할 때처럼 기존 재질 일부를 돌려준다.
        private static void DropOldStuff(Thing oldThing)
        {
            if (Current.ProgramState != ProgramState.Playing || oldThing.Stuff == null || !GenLeaving.CanBuildingLeaveResources(oldThing, DestroyMode.Deconstruct))
            {
                return;
            }

            int count = leaveCalculator(oldThing, DestroyMode.Deconstruct)(StuffCountFor(oldThing.def, oldThing.Stuff));
            if (count <= 0)
            {
                return;
            }

            Thing refund = ThingMaker.MakeThing(oldThing.Stuff);
            refund.stackCount = count;
            GenDrop.TryDropSpawn(refund, oldThing.Position, oldThing.Map, ThingPlaceMode.Near, out Thing _);
        }

        private static void RemoveFromStatCaches(Thing thing)
        {
            foreach (StatDef stat in DefDatabase<StatDef>.AllDefsListForReading)
            {
                StatWorker worker = statWorker(stat);
                if (worker == null)
                {
                    continue;
                }

                (temporaryStatCache?.GetValue(worker) as IDictionary)?.Remove(thing);
                (immutableStatCache?.GetValue(worker) as IDictionary)?.Remove(thing);
            }
        }
    }
}
