using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Yuudong2Mod;
using Yuudong2Mod.OrderTools;
using Yuudong2Mod.SurgeryManager;

namespace Yuudong2Test
{
    // 기능별 검사. 새 기능을 넣으면 여기에 항목을 더한다. 각 항목은 보고서의 한 절이 된다.
    public static class Probes
    {
        public static readonly List<(string, Action<StringBuilder>)> All = new List<(string, Action<StringBuilder>)>
        {
            ("features", Features_),
            ("save compatibility", SaveCompatibilityProbe),
            ("surgery reservations", SurgeryReservationsProbe),
            ("surgery manager", Surgery),
            ("shelves", ShelvesProbe),
            ("surgery crafting", SurgeryCraftingProbe),
            ("order tools", OrderToolsProbe),
            ("gravship no range", GravshipNoRange),
            ("sleep limits", Sleep),
            ("installed parts count", InstalledParts),
            ("roofed scanning", RoofedScanning),
            ("no floor infestation", FloorInfestation),
            ("egg sac targeting", EggSacTargeting),
            ("bench apparel repair", BenchApparelRepair),
            ("bench weapon repair", BenchWeaponRepair),
            ("repair diagnosis", RepairDiagnosis),
            ("power diagnosis", PowerDiagnosis),
            ("litter decay", LitterDecay),
            ("multi haul", MultiHaul),
            ("multi load", MultiLoad),
            ("ingredient place fix", IngredientPlace),
            ("repair bill count", RepairBillCount),
            ("weapon pair", WeaponPair),
            ("ratkin shield", RatkinShield),
            ("dragonborn genes", DragonbornGenes),
            ("enemy bases", EnemyBases),
            ("enemy gravship", EnemyGravship),
            ("two gravships", TwoGravships),
            ("no beacon alert", NoBeaconAlert),
            ("no emp brain shock", NoEmpBrainShock),
            ("land over wall lamps", LandOverWallLamps),
            ("stack limit", StackLimit),
            ("quality durability", QualityDurability),
            ("policy weapons", PolicyWeapons),
            ("pulse minigun", PulseMinigun),
            ("pulse minigun shield break", PulseMinigunShieldBreakProbe),
            ("omnialloy", OmnialloyProbe),
            ("ratkin low shield", RatkinLowShieldProbe),
            ("uranium stock", UraniumStockProbe),
            ("mining expedition", MiningExpeditionProbe),
            ("gravship land adjacent", GravshipLandAdjacentProbe),
            ("space quests", SpaceQuestsProbe),
            ("close threat first", CloseThreatFirstProbe),
            ("weapon auto equip", WeaponAutoEquip),
            ("trader request cooldown", TraderRequestCooldownProbe),
            ("gravship sites", GravshipSitesProbe),
            ("faction war", FactionWar),
            ("insult raid", InsultRaid),
            ("shuttle traders", ShuttleTradersProbe),
            ("space support", SpaceSupportProbe),
            ("workbench link", WorkbenchLinkProbe),
            ("ingredient batch", IngredientBatchProbe),
            ("bill tools", BillToolsProbe),
            ("faction tech", FactionTechProbe),
            ("space raids", SpaceRaidsProbe),
            // 맵을 바꾸므로 항상 마지막에 둔다.
            ("gravship replace stuff", GravshipReplace),
        };

        private static void SaveCompatibilityProbe(StringBuilder sb)
        {
            var pawns = Find.Maps.SelectMany(m => m.mapPawns.FreeColonistsSpawned).ToList();
            var pawn = pawns.FirstOrDefault(p => p.GetComp<Yuudong2Mod.Rpg.CompRpgLevel>()?.level > 0);
            int bad = 0;
            void Check(bool ok, string description)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + description);
                if (!ok) bad++;
            }
            if (pawn != null)
            {
                int level = pawn.GetComp<Yuudong2Mod.Rpg.CompRpgLevel>().level;
                Check(Scribe.saver.DebugOutputFor(pawn).Contains($"<FP_RSLUM_level>{level}</FP_RSLUM_level>"),
                    $"level {level} survives serialization");
            }
            else sb.AppendLine("skipped: no leveled pawn");
            var benches = Find.Maps.SelectMany(m => m.listerBuildings.allBuildingsColonist).OfType<Building_WorkTable>().ToList();
            var repair = benches.FirstOrDefault(b => b.TryGetComp<CompApparelRepair>() != null);
            if (repair != null)
            {
                Check(Scribe.saver.DebugOutputFor(repair).Contains("yuudong2RepairContainer"),
                    "workbench storage survives serialization");
            }
            else sb.AppendLine("skipped: no repair bench");
            var bill = benches.SelectMany(b => b.billStack.Bills).OfType<Bill_Production>()
                .FirstOrDefault(b => BillToolsUtility.AlsoCount(b) != null);
            if (bill != null)
                Check(Scribe.saver.DebugOutputFor(bill).Contains("productFilter"), "also-count filter survives serialization");
            else sb.AppendLine("skipped: no existing also-count filter");
            if (GenCommandLine.CommandLineArgPassed("y2fixture"))
            {
                Check(pawn != null && repair != null, "test save has levels and repair benches");
                Check(Find.Maps.Any(m => m.listerThings.ThingsOfDef(ThingDefOf.Steel).Any(t => t.thingIDNumber == 990001234 && t.stackCount == 7)),
                    "deactivating repair returned the test stack to the map");
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 바닐라 점령 기록에는 맵에 있는 정착민이 필요하다.
        private static void EnsureAssaultParticipant(Map map)
        {
            if (map.mapPawns.FreeColonists.Count > 0) return;
            if (!CellFinder.TryFindRandomCell(map, c => c.Standable(map) && !c.Fogged(map), out IntVec3 spot))
                throw new InvalidOperationException("no safe tile for the test colonist");
            GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer), spot, map);
        }

        private static void SurgeryReservationsProbe(StringBuilder sb)
        {
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("InstallBionicHeart");
            if (recipe == null) { sb.AppendLine("skipped: no heart recipe"); return; }
            var map = Find.AnyPlayerHomeMap;
            Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p =>
                WorkGiver_DoBill.GetMedicalCareCategory(p).AllowsMedicine(ThingDefOf.MedicineIndustrial));
            if (pawn == null) { sb.AppendLine("skipped: no patient allowing industrial medicine"); return; }
            // 기존 재고 중 부품 2개와 약 2개만 가용하다고 가정한다.
            var med = ThingDefOf.MedicineIndustrial;
            var used = recipe.ingredients.SelectMany(i => i.filter.AllowedThingDefs).Distinct()
                .ToDictionary(d => d, d => SurgeryPlanner.CountOnMap(map, d));
            foreach (var ingredient in recipe.ingredients.Where(i => i.IsFixedIngredient))
                used[ingredient.FixedIngredient] -= 2 * (int)Math.Ceiling(ingredient.GetBaseCount());
            used[med] -= 2;
            var reserve = AccessTools.Method(typeof(SurgeryPlanner), "ReserveIngredients");
            bool TryReserve() => (bool)reserve.Invoke(null, new object[] { pawn, recipe, used, null });
            bool first = TryReserve();
            var snapshot = used.ToDictionary(kv => kv.Key, kv => kv.Value);
            bool second = TryReserve();
            bool unchanged = used.Count == snapshot.Count && snapshot.All(kv => used[kv.Key] == kv.Value);
            bool conflict = (bool)AccessTools.Method(typeof(SurgeryPlanner), "Conflict").Invoke(null, new object[]
                { DefDatabase<RecipeDef>.GetNamedSilentFail("InstallBionicArm"), DefDatabase<RecipeDef>.GetNamedSilentFail("InstallArchotechArm") });
            sb.AppendLine($"one dose for two surgeries: first {first}, second {second}, failed reservation unchanged {unchanged}, two replacement arms conflict {conflict}");
            sb.AppendLine(first && !second && unchanged && conflict ? "PASS" : "FAIL: reservations");
        }

        // 교체 프레임이 지워지면 누가 지웠는지 남긴다.
        private static readonly List<string> frameDestroyStacks = new List<string>();

        private static void OnFrameDestroy(Frame __instance, DestroyMode mode)
        {
            if (__instance is ReplaceFrame && frameDestroyStacks.Count < 2)
            {
                frameDestroyStacks.Add($"{__instance} mode={mode}" + Environment.NewLine + string.Join(Environment.NewLine, Environment.StackTrace.Split('\n').Skip(2).Take(6)));
            }
        }

        // 이륙 준비(GenerateGravship) 도중에 기판 판정을 다시 계산하게 만드는 호출을 남긴다. 그때 바닐라가 "Collection was modified"로 죽는다.
        private static bool watchSubstructureDirty;
        private static readonly List<string> substructureDirtyStacks = new List<string>();

        private static void OnSubstructureDirty()
        {
            if (watchSubstructureDirty && substructureDirtyStacks.Count < 3)
            {
                substructureDirtyStacks.Add(string.Join(Environment.NewLine, Environment.StackTrace.Split('\n').Skip(2).Take(10)));
            }
        }

        // 중력부양선 위 건물에 재질 교체를 예약하고 이륙·착륙(같은 자리)을 두 번 한 뒤 프레임과 원래 건물이 그대로 있는지 본다.
        // 착륙 때는 프레임과 건물 중 먼저 놓인 쪽을 나중 것이 지우면 안 된다(SpawningWipes가 양쪽 모두 false여야 한다).
        private static void GravshipReplace(StringBuilder sb)
        {
            Map map = Find.Maps.FirstOrDefault(m => GravshipUtility.GetPlayerGravEngine_NewTemp(m) != null);
            Building_GravEngine engine = map == null ? null : GravshipUtility.GetPlayerGravEngine_NewTemp(map);
            if (engine == null || !Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.ReplaceStuff))
            {
                sb.AppendLine("skipped: no grav engine or feature off");
                return;
            }

            Type util = AccessTools.TypeByName("Yuudong2Mod.ReplaceStuffUtility");
            MethodInfo hasFrameDef = AccessTools.Method(util, "HasFrameDefFor");
            MethodInfo place = AccessTools.Method(util, "PlaceReplaceFrame");
            MethodInfo frameFor = AccessTools.Method(util, "FrameFor");
            MethodInfo postSwap = AccessTools.Method(typeof(GravshipPlacementUtility), "PostSwapMap");
            new Harmony("yuudong2.yuudong2test.gravship").Patch(AccessTools.Method(typeof(Frame), nameof(Frame.Destroy)),
                prefix: new HarmonyMethod(typeof(Probes), nameof(OnFrameDestroy)));
            new Harmony("yuudong2.yuudong2test.gravship").Patch(AccessTools.Method(typeof(Building_GravEngine), nameof(Building_GravEngine.ForceSubstructureDirty)),
                prefix: new HarmonyMethod(typeof(Probes), nameof(OnSubstructureDirty)));

            engine.ForceSubstructureDirty();
            HashSet<IntVec3> substructure = new HashSet<IntVec3>(engine.ValidSubstructure);
            List<Thing> targets = map.listerBuildings.allBuildingsColonist
                .Where(b => b.def.MadeFromStuff && b.OccupiedRect().All(substructure.Contains)
                    && (bool)hasFrameDef.Invoke(null, new object[] { b.def }) && GenStuff.AllowedStuffsFor(b.def).Any(s => s != b.Stuff))
                .OrderByDescending(b => b.def.building.isWall || b.def.Fillage == FillCategory.Full).ThenBy(b => b.Position.x).ThenBy(b => b.Position.z)
                .Take(6).Cast<Thing>().ToList();
            var pairs = new List<(Thing target, ReplaceFrame frame, IntVec3 cell)>();
            for (int i = 0; i < targets.Count; i++)
            {
                Thing target = targets[i];
                ThingDef stuff = GenStuff.AllowedStuffsFor(target.def).First(s => s != target.Stuff);
                ReplaceFrame frame = (ReplaceFrame)place.Invoke(null, new object[] { target, stuff, null, null });
                if (frame != null && i % 2 == 1)
                {
                    frame.workDone = 10f;
                }

                pairs.Add((target, frame, target.Position));
            }

            int bad = 0;
            if (pairs.Count > 0 && pairs[0].frame != null)
            {
                ThingDef targetDef = pairs[0].target.def, frameDef = pairs[0].frame.def;
                bool wipeFrame = GenSpawn.SpawningWipes(targetDef, frameDef), wipeTarget = GenSpawn.SpawningWipes(frameDef, targetDef);
                bad += wipeFrame || wipeTarget ? 1 : 0;
                sb.AppendLine($"{(wipeFrame || wipeTarget ? "FAIL" : "ok  ")} SpawningWipes(building over frame)={wipeFrame} (frame over building)={wipeTarget}");
            }

            sb.AppendLine($"engine at {engine.Position}, substructure {substructure.Count} cells, frames placed {pairs.Count(p => p.frame != null)}");
            int errorsBefore = TestRunner.TickErrors.Count, warningsBefore = TestRunner.TickWarnings.Count;
            TestRunner.ticking = true;
            for (int cycle = 1; cycle <= 2; cycle++)
            {
                // 들고 있는 물건을 내려놓는 중에 기판 판정이 다시 계산되면 바닐라가 예외를 낸다. 실제 이륙 전처럼 미리 내려놓게 한다.
                foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                {
                    if (pawn.carryTracker?.CarriedThing != null)
                    {
                        pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out Thing _);
                        // 하던 일도 끝낸다. 남겨 두면 빈손으로 나르기를 이어 가다 바닐라가 "들고 있는 게 없다" 오류를 낸다.
                        pawn.jobs?.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
                    }
                }

                // 게임에서는 매 틱 구역과 방이 갱신된다. 갱신이 밀린 채로 이륙을 흉내 내면 수집 도중에 시설 연결이 다시 계산되어 기판 목록이 바뀐다.
                map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
                engine.ForceSubstructureDirty();
                _ = engine.ValidSubstructure;
                Gravship gravship;
                substructureDirtyStacks.Clear();
                watchSubstructureDirty = true;
                try
                {
                    gravship = GravshipUtility.GenerateGravship(engine);
                }
                catch (InvalidOperationException)
                {
                    // 생성자 첫머리의 정상 호출 하나를 뺀 나머지가 범인이다.
                    foreach (string stack in substructureDirtyStacks)
                    {
                        sb.AppendLine("substructure dirtied during capture by:" + Environment.NewLine + stack);
                    }

                    throw;
                }
                finally
                {
                    watchSubstructureDirty = false;
                }

                map.powerNetManager.UpdatePowerNetsAndConnections_First(); // 비행 중 지나가는 틱 대신 전력망 정리
                List<Thing> carried = gravship.Things.ToList();
                sb.AppendLine($"cycle {cycle}: gravship carries {carried.Count} things, frames carried {pairs.Count(p => carried.Contains(p.frame))}, targets carried {pairs.Count(p => carried.Contains(p.target))}");
                GravshipPlacementUtility.PlaceGravshipInMap(gravship, gravship.originalPosition, map, out List<Thing> spawned);
                postSwap.Invoke(null, new object[] { gravship, spawned });
                Current.Game.Gravship = null;
                foreach (string stack in frameDestroyStacks)
                {
                    sb.AppendLine("    frame destroyed: " + stack);
                }

                frameDestroyStacks.Clear();
            }

            foreach ((Thing target, ReplaceFrame frame, IntVec3 cell) in pairs)
            {
                ReplaceFrame registered = frameFor.Invoke(null, new object[] { target }) as ReplaceFrame;
                bool ok = frame != null && target.Spawned && frame.Spawned && frame.Position == target.Position && frame.oldThing == target && registered == frame;
                bad += ok ? 0 : 1;
                string others = target.Spawned ? string.Join(", ", target.Position.GetThingList(map).Select(t => t.def.defName)) : "-";
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {target.def.defName}({target.Stuff?.defName}) {cell}: target spawned={target.Spawned} pos={target.PositionHeld}; frame spawned={frame?.Spawned} pos={frame?.Position} work={frame?.workDone} registered={registered == frame}; cell now [{others}]");
            }

            TestRunner.ticking = false;
            foreach (string message in TestRunner.TickErrors.Skip(errorsBefore).Concat(TestRunner.TickWarnings.Skip(warningsBefore)))
            {
                sb.AppendLine("    log: " + message.Split('\n')[0]);
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 스캐너 세 종류는 지붕 아래에 지을 수 있고(설치 제한 없음) 지붕 경고 대상이 아니어야 한다. 지붕 아래 있는 스캐너는 쓸 수 있어야 한다.
        private static void FloorInfestation(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.NoFloorInfestation))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            MethodInfo score = AccessTools.Method(typeof(InfestationCellFinder), "GetScoreAt");
            MethodInfo canSpawn = AccessTools.Method(typeof(CompSpawnerHives), "CanSpawnHiveAt");
            int bad = 0;
            foreach (Map map in Find.Maps)
            {
                List<IntVec3> floors = map.AllCells.Where(c => FloorInfestationUtility.HasFloor(c, map)).ToList();

                // TryFindCell이 이 맵의 점수용 격자를 계산해 두므로 먼저 부른다.
                int picks = 0;
                int picksOnFloor = 0;
                for (int i = 0; i < 30; i++)
                {
                    if (InfestationCellFinder.TryFindCell(out IntVec3 cell, map))
                    {
                        picks++;
                        picksOnFloor += FloorInfestationUtility.HasFloor(cell, map) ? 1 : 0;
                    }
                }

                int scored = floors.Count(c => (float)score.Invoke(null, new object[] { c, map }) > 0f);
                int hiveAllowed = floors.Count(c => (bool)canSpawn.Invoke(null, new object[] { c, map, c, ThingDefOf.Hive, 0f, true }));
                int mapBad = picksOnFloor + scored + hiveAllowed;
                bad += mapBad;
                sb.AppendLine($"{(mapBad == 0 ? "ok  " : "FAIL")} {map}: floor cells={floors.Count}, scored floor cells={scored}, hive allowed on floor={hiveAllowed}, infestation picks={picks} (on floor {picksOnFloor})");
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void EggSacTargeting(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.EggSacTargeting))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("EggSac");
            Map map = Find.CurrentMap ?? Find.Maps.FirstOrDefault();
            if (def == null || map == null || Faction.OfInsects == null)
            {
                sb.AppendLine($"skipped: egg sac def={def != null}, map={map != null}, insects={Faction.OfInsects != null}");
                return;
            }

            int bad = 0;
            bool classOk = def.thingClass == typeof(Building_EggSac);
            bad += classOk ? 0 : 1;
            sb.AppendLine($"{(classOk ? "ok  " : "FAIL")} thingClass={def.thingClass}");

            if (!CellFinder.TryFindRandomCell(map, c => c.Standable(map) && c.GetEdifice(map) == null && !c.Fogged(map), out IntVec3 spot))
            {
                sb.AppendLine("FAIL: no free cell");
                return;
            }

            // 알주머니 투사체처럼 놓은 뒤 던진 쪽 세력을 준다. 지울 때는 유충이 나오지 않게 DeSpawn만 한다.
            foreach (Faction faction in new[] { Faction.OfInsects, null })
            {
                Thing sac = GenSpawn.Spawn(ThingMaker.MakeThing(def), spot, map);
                if (faction != null)
                {
                    sac.SetFaction(faction);
                }

                bool targeted = sac is Verse.AI.IAttackTarget target && map.attackTargetsCache.TargetsHostileToColony.Contains(target);
                bool ok = targeted == (faction != null);
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} faction={faction?.Name ?? "none"}: hostile target for colony={targeted}");
                sac.DeSpawn();
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 재봉대 종류에 컴프가 붙었는지 보고, 정착민 한 명의 옷을 깎아 잡 발급부터 맡기기, 수선, 다시 입기까지 돌려 본다.
        private static void BenchApparelRepair(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.BenchApparelRepair))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            List<ThingDef> benchDefs = ApparelRepairUtility.BenchDefs;
            sb.AppendLine($"bench defs ({benchDefs.Count}): {string.Join(", ", benchDefs.Select(d => d.defName))}");
            RepairKind? KindOf(ThingDef def) => def?.GetCompProperties<CompProperties_ApparelRepair>()?.kind;
            foreach (string name in new[] { "HandTailoringBench", "ElectricTailoringBench" })
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                Check(def != null && benchDefs.Contains(def) && KindOf(def) == RepairKind.Apparel, $"{name} repairs apparel");
            }
            foreach (string name in new[] { "FueledSmithy", "ElectricSmithy", "TableMachining" })
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                Check(def != null && benchDefs.Contains(def) && KindOf(def) == RepairKind.Weapon, $"{name} repairs weapons");
            }
            foreach (string name in new[] { "CraftingSpot", "FabricationBench", "TableButcher", "TableStonecutter" })
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                Check(def != null && !benchDefs.Contains(def), $"{name} is not a repair bench");
            }

            ThinkTreeDef tree = DefDatabase<ThinkTreeDef>.GetNamedSilentFail("MainColonistBehaviorCore");
            Check(tree != null && tree.thinkRoot.ThisAndChildrenRecursive.Any(n => n is JobGiver_RepairApparel), "job giver is in MainColonistBehaviorCore");
            Check(ApparelRepairDefOf.Yuudong2_RepairApparel != null, "job def exists");

            // 테스트 틱 동안 정착민이 스스로 쓰고 있던 재봉대는 여기서 상태가 보인다.
            foreach (Map m in Find.Maps.Where(x => x.IsPlayerHome))
            {
                foreach (Thing bench in benchDefs.SelectMany(d => m.listerThings.ThingsOfDef(d)))
                {
                    CompApparelRepair c = bench.TryGetComp<CompApparelRepair>();
                    Pawn worker = m.mapPawns.FreeColonistsSpawned.FirstOrDefault(x => x.CurJobDef == ApparelRepairDefOf.Yuudong2_RepairApparel && x.CurJob.targetA.Thing == bench);
                    sb.AppendLine($"{m}: {bench.def.defName} state={c?.State.ToString() ?? "no comp"} user={c?.User?.LabelShort ?? "none"} progress={c?.Progress.ToStringPercent()} holds={c?.GetDirectlyHeldThings().ContentsString}; at work: {(worker == null ? "nobody" : worker.LabelShort + " (" + worker.jobs.curDriver.GetReport() + ")")}");
                    if (c != null && worker == null && c.State == ApparelRepairState.Idle && c.GetDirectlyHeldThings().Count > 0)
                    {
                        Check(false, "materials left in an idle bench that nobody is using");
                    }
                }
            }

            CompApparelRepair anyBench = null;
            Thing tempBench = null;
            Pawn pawn = null;
            Apparel target = null;
            foreach (Pawn candidate in Colonists)
            {
                // 이미 재봉대에 옷을 맡긴 정착민은 그 재봉대로 돌아가는 잡을 받으므로 고르지 않는다.
                if (!candidate.Spawned || candidate.Downed || candidate.apparel == null || ApparelRepairUtility.BenchHolding(candidate) != null)
                {
                    continue;
                }
                CompApparelRepair bench = benchDefs.SelectMany(d => candidate.Map.listerThings.ThingsOfDef(d))
                    .Where(t => t.Faction == Faction.OfPlayer)
                    .Select(t => t.TryGetComp<CompApparelRepair>())
                    .FirstOrDefault(c => c != null && c.Kind == RepairKind.Apparel && c.State == ApparelRepairState.Idle && c.GetDirectlyHeldThings().Count == 0);
                Apparel worn = candidate.apparel.WornApparel.FirstOrDefault(a => a.def.useHitPoints && a.MaxHitPoints >= 10 && !candidate.apparel.IsLocked(a)
                    && a.def.CostListAdjusted(a.Stuff, false).Any(c => c.thingDef != null && c.count > 0 && !ApparelRepairUtility.IsExcludedMaterial(c.thingDef)));
                // 재봉대가 모두 쓰이는 중이면 임시 수동 재봉대를 놓고 돌린다.
                ThingDef handDef = DefDatabase<ThingDef>.GetNamedSilentFail("HandTailoringBench");
                if (bench == null && worn != null && handDef != null)
                {
                    Map benchMap = candidate.Map;
                    if (CellFinder.TryFindRandomCellNear(candidate.Position, benchMap, 40, c => GenAdj.OccupiedRect(c, Rot4.North, handDef.size).ExpandedBy(1).Cells
                        .All(x => x.InBounds(benchMap) && x.Standable(benchMap) && x.GetEdifice(benchMap) == null), out IntVec3 benchSpot))
                    {
                        tempBench = GenSpawn.Spawn(ThingMaker.MakeThing(handDef, GenStuff.DefaultStuffFor(handDef)), benchSpot, benchMap, Rot4.North);
                        tempBench.SetFaction(Faction.OfPlayer);
                        bench = tempBench.TryGetComp<CompApparelRepair>();
                        sb.AppendLine($"info: all benches busy, temporary HandTailoringBench placed at {benchSpot}");
                    }
                }
                if (bench != null && worn != null)
                {
                    anyBench = bench;
                    pawn = candidate;
                    target = worn;
                    break;
                }
            }
            if (pawn == null)
            {
                foreach (Map m in Find.Maps.Where(x => x.IsPlayerHome))
                {
                    var tables = m.listerBuildings.allBuildingsColonist.OfType<Building_WorkTable>().GroupBy(t => t.def)
                        .Select(g => $"{g.Key.defName} x{g.Count()} (apparel recipes {g.Key.AllRecipes.Count(r => r.ProducedThingDef != null && r.ProducedThingDef.IsApparel)}/{g.Key.AllRecipes.Count(r => r.ProducedThingDef != null)})");
                    sb.AppendLine($"{m}: work tables: {string.Join(", ", tables)}");
                    int repairable = m.mapPawns.FreeColonistsSpawned.Count(c => c.apparel != null && c.apparel.WornApparel.Any(a => a.def.useHitPoints && !c.apparel.IsLocked(a)
                        && a.def.CostListAdjusted(a.Stuff, false).Any(x => x.thingDef != null && x.count > 0 && !ApparelRepairUtility.IsExcludedMaterial(x.thingDef))));
                    sb.AppendLine($"{m}: colonists {m.mapPawns.FreeColonistsSpawnedCount}, with repairable apparel {repairable}, worn apparel defs: {string.Join(", ", m.mapPawns.FreeColonistsSpawned.SelectMany(c => c.apparel.WornApparel).Select(a => a.def.defName).Distinct().Take(30))}");
                }
                sb.AppendLine("skipped run: no colonist with repairable apparel on a map with an idle tailoring bench");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            Map map = pawn.Map;
            JobGiver_RepairApparel giver = new JobGiver_RepairApparel();
            target.HitPoints = Mathf.Max(1, Mathf.FloorToInt(target.MaxHitPoints * 0.85f));
            bool above = !ApparelRepairUtility.NeedsRepair(pawn, target);
            target.HitPoints = Mathf.Max(1, target.MaxHitPoints / 2);
            Check(above && ApparelRepairUtility.NeedsRepair(pawn, target), $"{pawn.LabelShort}: {target.LabelShort} is left alone at 85% and needs repair at 50%");
            // 테스트 틱 동안 이 정착민이 재료가 없어 한 번 미뤄 뒀을 수 있다. 미룬 것을 지우고 본다.
            JobGiver_RepairApparel.RetryTicks?.Remove(pawn.thingIDNumber);
            Check(giver.GetPriority(pawn) > 0f, "job giver priority is above zero");

            Dictionary<ThingDef, int> need = new Dictionary<ThingDef, int>();
            List<Thing> plan = ApparelRepairUtility.PlanRepair(pawn, RepairKind.Apparel, _ => int.MaxValue / 2, need);
            Check(plan.Contains(target), $"plan has {plan.Count} apparel, materials: {string.Join(", ", need.Select(n => n.Key.defName + " x" + n.Value))}");

            List<Thing> materials = new List<Thing>();
            foreach (KeyValuePair<ThingDef, int> entry in need.ToList())
            {
                int left = entry.Value;
                while (left > 0)
                {
                    Thing stack = ThingMaker.MakeThing(entry.Key);
                    stack.stackCount = Mathf.Min(left, entry.Key.stackLimit);
                    left -= stack.stackCount;
                    if (GenPlace.TryPlaceThing(stack, pawn.Position, map, ThingPlaceMode.Near, out Thing placed))
                    {
                        materials.Add(placed);
                    }
                }
            }

            CompApparelRepair free = ApparelRepairUtility.FindFreeBench(pawn, RepairKind.Apparel);
            if (free == null)
            {
                sb.AppendLine("info: no bench the colonist can reserve and reach right now, job check skipped");
            }
            else
            {
                Job job = (Job)AccessTools.Method(typeof(JobGiver_RepairApparel), "TryGiveJob").Invoke(giver, new object[] { pawn });
                Check(job != null && job.def == ApparelRepairDefOf.Yuudong2_RepairApparel && job.targetA.Thing == free.parent && !job.GetTargetQueue(TargetIndex.B).NullOrEmpty(),
                    $"job issued for {free.parent.def.defName} with {job?.GetTargetQueue(TargetIndex.B)?.Count ?? 0} material stacks queued");
            }

            CompApparelRepair comp = free ?? anyBench;
            foreach (Thing stack in materials.Where(m => m.Spawned).ToList())
            {
                stack.DeSpawn();
                comp.GetDirectlyHeldThings().TryAdd(stack);
            }

            bool started = comp.TryStartRepair(pawn);
            Check(started && comp.State == ApparelRepairState.Working && !pawn.apparel.WornApparel.Contains(target) && comp.GetDirectlyHeldThings().Contains(target)
                && ApparelRepairUtility.BenchHolding(pawn) == comp, $"apparel handed over, bench holds {comp.GetDirectlyHeldThings().Count} things, usable={comp.Usable}");

            SkillRecord crafting = pawn.skills?.GetSkill(SkillDefOf.Crafting);
            int levelBefore = crafting?.Level ?? 0;
            float xpBefore = crafting?.xpSinceLastLevel ?? 0f;
            comp.DoWork(100, pawn);
            bool partial = comp.State == ApparelRepairState.Working || !comp.Usable;
            if (crafting != null && !crafting.TotallyDisabled && comp.Usable)
            {
                Check(crafting.Level > levelBefore || crafting.xpSinceLastLevel > xpBefore,
                    $"crafting xp gained in 100 ticks of repair: level {levelBefore} -> {crafting.Level}, xp in level {xpBefore:F1} -> {crafting.xpSinceLastLevel:F1}");
            }
            comp.DoWork(10000000);
            if (!comp.Usable)
            {
                comp.FinishRepair();
            }
            Check(partial && comp.State == ApparelRepairState.Done && target.HitPoints == target.MaxHitPoints, $"repair finished, hit points {target.HitPoints}/{target.MaxHitPoints}");

            comp.RetrieveFor(pawn);
            Check(comp.State == ApparelRepairState.Idle && comp.GetDirectlyHeldThings().Count == 0 && pawn.apparel.WornApparel.Contains(target)
                && ApparelRepairUtility.BenchHolding(pawn) == null, "apparel worn again and bench empty");

            foreach (Thing stack in materials.Where(m => !m.Destroyed))
            {
                stack.Destroy();
            }
            if (tempBench != null && !tempBench.Destroyed)
            {
                tempBench.Destroy();
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 전력망 갱신이 매 프레임 터질 때: 설정(props)이 빈 전력 컴프와, 걸려 있는 전력망 대기 작업을 적는다(진단).
        private static void PowerDiagnosis(StringBuilder sb)
        {
            foreach (Map map in Find.Maps)
            {
                int comps = 0;
                foreach (Thing thing in map.listerThings.AllThings)
                {
                    if (!(thing is ThingWithComps twc))
                    {
                        continue;
                    }
                    foreach (ThingComp comp in twc.AllComps)
                    {
                        if (!(comp is CompPower power))
                        {
                            continue;
                        }
                        comps++;
                        if (power.props == null || power.parent == null)
                        {
                            sb.AppendLine($"FAIL {map}: {thing} ({thing.def.defName}) at {thing.Position} has a {comp.GetType().Name} with props {(power.props == null ? "null" : power.props.GetType().Name)}, parent {(power.parent == null ? "null" : "ok")}");
                        }
                    }
                }
                IList pending = Traverse.Create(map.powerNetManager).Field("delayedActions").GetValue<IList>();
                sb.AppendLine($"info: {map}: {comps} power comps, {pending?.Count ?? 0} pending power net actions");
                if (pending != null)
                {
                    foreach (object action in pending)
                    {
                        Traverse a = Traverse.Create(action);
                        CompPower power = a.Field("compPower").GetValue<CompPower>();
                        sb.AppendLine($"  pending {a.Field("type").GetValue()} at {a.Field("position").GetValue()}: {power?.parent?.ToString() ?? "null parent"} spawned {power?.parent?.Spawned} props {(power?.props == null ? "null" : "ok")}");
                    }
                }
                try
                {
                    map.powerNetManager.UpdatePowerNetsAndConnections_First();
                    sb.AppendLine($"ok   {map}: power net update runs");
                }
                catch (Exception e)
                {
                    sb.AppendLine($"FAIL {map}: power net update throws {e.GetType().Name}: {e.Message} | {e.StackTrace}");
                }
            }
        }

        // 실제 세이브의 정착민마다 수선하러 가지 않는 이유를 적는다(검사가 아니라 진단). 아무것도 바꾸기 전에 먼저 돈다.
        private static void RepairDiagnosis(StringBuilder sb)
        {
            Dictionary<int, int> waits = JobGiver_RepairApparel.RetryTicks;
            JobGiver_RepairApparel giver = new JobGiver_RepairApparel();
            int now = Find.TickManager.TicksGame;
            foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
            {
                foreach (Thing bench in ApparelRepairUtility.BenchDefs.SelectMany(d => map.listerThings.ThingsOfDef(d)))
                {
                    CompApparelRepair c = bench.TryGetComp<CompApparelRepair>();
                    sb.AppendLine($"bench {map}: {bench.def.defName} at {bench.Position} kind {c?.Kind} state {c?.State} usable {c?.Usable} faction {bench.Faction?.Name} forbidden {bench.IsForbidden(Faction.OfPlayer)}");
                }
                Pawn sample = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed);
                foreach (ThingDef mat in new[] { ThingDefOf.Steel, ThingDefOf.Plasteel, ThingDefOf.Uranium })
                {
                    List<Thing> all = map.listerThings.ThingsOfDef(mat);
                    sb.AppendLine($"material {mat.defName}: stacks {all.Count}, total {all.Sum(x => x.stackCount)}, spawned {all.Where(x => x.Spawned).Sum(x => x.stackCount)}, forbidden {all.Where(x => x.IsForbidden(Faction.OfPlayer)).Sum(x => x.stackCount)}"
                        + (sample == null ? "" : $", usable by {sample.LabelShort} {all.Where(x => ApparelRepairUtility.CanUseMaterial(sample, x)).Sum(x => x.stackCount)}, reservable {all.Where(x => sample.CanReserve(x)).Sum(x => x.stackCount)}, reachable {all.Where(x => sample.CanReach(x, Verse.AI.PathEndMode.ClosestTouch, Danger.Some)).Sum(x => x.stackCount)}")
                        + $", in holders: {string.Join(", ", all.Where(x => !x.Spawned).Select(x => x.ParentHolder?.GetType().Name).Distinct())}, resource counter {map.resourceCounter.GetCount(mat)}");
                }
                foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
                {
                    List<string> lowest = pawn.apparel?.WornApparel.OrderBy(a => ApparelRepairUtility.HitPointsFraction(a)).Take(2)
                        .Select(a => $"{a.def.defName} {a.HitPoints}/{a.MaxHitPoints} needs {ApparelRepairUtility.NeedsRepair(pawn, a)}").ToList() ?? new List<string>();
                    bool apparel = ApparelRepairUtility.AnyNeedsRepair(pawn, RepairKind.Apparel);
                    bool weapon = ApparelRepairUtility.AnyNeedsRepair(pawn, RepairKind.Weapon);
                    int wait = waits != null && waits.TryGetValue(pawn.thingIDNumber, out int next) ? next - now : 0;
                    float priority = giver.GetPriority(pawn);
                    CompApparelRepair freeApparel = ApparelRepairUtility.FindFreeBench(pawn, RepairKind.Apparel);
                    string plan = "-";
                    if (apparel && freeApparel != null)
                    {
                        Dictionary<ThingDef, int> need = new Dictionary<ThingDef, int>();
                        List<Thing> items = ApparelRepairUtility.PlanRepair(pawn, RepairKind.Apparel, d => freeApparel.CountContained(d) + map.listerThings.ThingsOfDef(d).Where(x => ApparelRepairUtility.CanUseMaterial(pawn, x)).Sum(x => x.stackCount), need);
                        plan = $"{items.Count} item(s), materials {string.Join(", ", need.Select(n => n.Key.defName + " x" + n.Value))}";
                    }
                    sb.AppendLine($"{pawn.LabelShort}: job {pawn.CurJobDef?.defName}, apparel needs {apparel}, weapons need {weapon}, waiting {wait} ticks, priority {priority}, holding {ApparelRepairUtility.BenchHolding(pawn)?.parent.def.defName ?? "none"}, free apparel bench {freeApparel?.parent.def.defName ?? "none"}, plan {plan} | worst: {string.Join("; ", lowest)}");
                }
            }
        }

        // 무기 수선: 단조대·기계 작업대에서 든 무기와 보조 무기를 고치고, 든 무기는 다시 손에, 보조 무기는 소지품에 돌려준다. 맡긴 동안 다른 무기를 찾아 들지 않는다.
        private static void BenchWeaponRepair(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.BenchApparelRepair))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Pawn pawn = Colonists.FirstOrDefault(c => c.Spawned && !c.Downed && c.equipment?.Primary != null && ApparelRepairUtility.IsRepairableWeapon(c.equipment.Primary.def)
                && ApparelRepairUtility.BenchHolding(c) == null && c.equipment.Primary.TryGetComp<CompBladelinkWeapon>() == null
                && c.equipment.Primary.def.CostListAdjusted(c.equipment.Primary.Stuff, false).Any(x => x.thingDef != null && x.count > 0 && !ApparelRepairUtility.IsExcludedMaterial(x.thingDef)));
            if (pawn == null)
            {
                sb.AppendLine("skipped: no colonist holding a repairable weapon");
                return;
            }
            Map map = pawn.Map;
            ThingDef smithyDef = DefDatabase<ThingDef>.GetNamedSilentFail("FueledSmithy");
            Thing tempBench = null;
            CompApparelRepair comp = ApparelRepairUtility.BenchDefs.SelectMany(d => map.listerThings.ThingsOfDef(d)).Where(b => b.Faction == Faction.OfPlayer)
                .Select(b => b.TryGetComp<CompApparelRepair>()).FirstOrDefault(c => c != null && c.Kind == RepairKind.Weapon && c.State == ApparelRepairState.Idle && c.GetDirectlyHeldThings().Count == 0);
            if (comp == null && smithyDef != null && CellFinder.TryFindRandomCellNear(pawn.Position, map, 40, c => GenAdj.OccupiedRect(c, Rot4.North, smithyDef.size).ExpandedBy(1).Cells
                .All(x => x.InBounds(map) && x.Standable(map) && x.GetEdifice(map) == null), out IntVec3 spot))
            {
                tempBench = GenSpawn.Spawn(ThingMaker.MakeThing(smithyDef, GenStuff.DefaultStuffFor(smithyDef)), spot, map, Rot4.North);
                tempBench.SetFaction(Faction.OfPlayer);
                comp = tempBench.TryGetComp<CompApparelRepair>();
                sb.AppendLine($"info: temporary FueledSmithy placed at {spot}");
            }
            if (comp == null)
            {
                sb.AppendLine("skipped: no idle weapon bench and no room for a temporary one");
                return;
            }

            ThingWithComps weapon = pawn.equipment.Primary;
            Thing sidearm = ApparelRepairUtility.Items(pawn, RepairKind.Weapon).FirstOrDefault(t => t != weapon);
            int weaponHp = weapon.HitPoints;
            int sidearmHp = sidearm?.HitPoints ?? 0;
            try
            {
            weapon.HitPoints = Mathf.Max(1, weapon.MaxHitPoints / 2);
            if (sidearm != null)
            {
                sidearm.HitPoints = Mathf.Max(1, sidearm.MaxHitPoints / 2);
            }
            Check(ApparelRepairUtility.NeedsRepair(pawn, weapon) && ApparelRepairUtility.AnyNeedsRepair(pawn, RepairKind.Weapon), $"{pawn.LabelShort}: {weapon.LabelShort} at 50% needs repair");
            Dictionary<ThingDef, int> need = new Dictionary<ThingDef, int>();
            List<Thing> plan = ApparelRepairUtility.PlanRepair(pawn, RepairKind.Weapon, _ => int.MaxValue / 2, need);
            Check(plan.Contains(weapon) && (sidearm == null || plan.Contains(sidearm)), $"plan has {plan.Count} weapon(s){(sidearm != null ? " including the stowed " + sidearm.LabelShort : "")}, materials: {string.Join(", ", need.Select(n => n.Key.defName + " x" + n.Value))}");
            foreach (KeyValuePair<ThingDef, int> entry in need)
            {
                int left = entry.Value;
                while (left > 0)
                {
                    Thing stack = ThingMaker.MakeThing(entry.Key);
                    stack.stackCount = Mathf.Min(left, entry.Key.stackLimit);
                    left -= stack.stackCount;
                    comp.GetDirectlyHeldThings().TryAdd(stack);
                }
            }

            bool started = comp.TryStartRepair(pawn);
            Check(started && pawn.equipment.Primary == null && comp.GetDirectlyHeldThings().Contains(weapon) && (sidearm == null || !pawn.inventory.innerContainer.Contains(sidearm)),
                $"weapon(s) handed over to {comp.parent.def.defName}: holds {comp.GetDirectlyHeldThings().ContentsString}");
            Check(WeaponPairUtility.AutoArmJob(pawn) == null, "while the weapon is at the bench the colonist does not go for another one");
            comp.DoWork(10000000, pawn);
            if (comp.State == ApparelRepairState.Working)
            {
                comp.FinishRepair();
            }
            Check(comp.State == ApparelRepairState.Done && weapon.HitPoints == weapon.MaxHitPoints, $"repair finished, {weapon.HitPoints}/{weapon.MaxHitPoints}");
            comp.RetrieveFor(pawn);
            Check(pawn.equipment.Primary == weapon, $"repaired weapon is back in hand: {pawn.equipment.Primary?.LabelShort ?? "nothing"}");
            if (sidearm != null)
            {
                Check(pawn.inventory.innerContainer.Contains(sidearm) && GameComponent_WeaponPair.Instance.IsSidearmOf(pawn, sidearm) && sidearm.HitPoints == sidearm.MaxHitPoints,
                    $"stowed weapon is back in the inventory as the sidearm: {sidearm.HitPoints}/{sidearm.MaxHitPoints}");
            }
            Check(comp.State == ApparelRepairState.Idle && comp.GetDirectlyHeldThings().Count == 0, "bench is empty again");
            }
            finally
            {
                // 중간에 실패해도 무기를 돌려주고 작업대를 비운다.
                if (comp.State != ApparelRepairState.Idle)
                {
                    comp.FinishRepair();
                    comp.RetrieveFor(pawn);
                }
                if (comp.State != ApparelRepairState.Idle || comp.GetDirectlyHeldThings().Count > 0)
                {
                    comp.EjectContents(comp.parent.MapHeld);
                }
                weapon.HitPoints = weaponHp;
                if (sidearm != null)
                {
                    sidearm.HitPoints = sidearmHp;
                }
                if (tempBench != null && !tempBench.Destroyed)
                {
                    tempBench.Destroy();
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 세력 전쟁: 출병과 전투 결과, 새 세력, 내 정착지 습격과 스토리텔러 습격 건너뛰기, 하루 요약 편지를 직접 돌려 본다.
        private static void FactionWar(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.FactionWar))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            WorldComponent_FactionWar comp = FactionWarUtility.Comp;
            Check(comp != null && FactionWarDefOf.Yuudong2_WarArmy != null, "world component and army def exist");
            if (comp == null)
            {
                sb.AppendLine("FAIL: 1");
                return;
            }

            int errorsBefore = TestRunner.TickErrors.Count;
            List<Faction> factions = comp.SyncFactions();
            int SettlementCount(Faction f) => Find.WorldObjects.Settlements.Count(x => x.Faction == f);
            sb.AppendLine($"war factions ({factions.Count}): " + string.Join(", ", factions.OrderByDescending(comp.PowerOf)
                .Select(f => $"{f.Name}[{f.def.defName}] power {comp.PowerOf(f):F0}, settlements {SettlementCount(f)}{(f.HostileTo(Faction.OfPlayer) ? ", hostile to player" : "")}")));
            sb.AppendLine($"armies already on the map: {comp.Armies.Count()}");

            bool declared = comp.TryDeclareWar(factions);
            sb.AppendLine($"info: war declared between two non-hostile factions: {declared}");

            int battles = 0;
            foreach (Faction attacker in factions.OrderByDescending(comp.PowerOf).ToList())
            {
                if (battles >= 4)
                {
                    break;
                }
                Settlement target = Find.WorldObjects.Settlements.Where(x => x.Faction != null && x.Faction != attacker && FactionWarUtility.IsWarFaction(x.Faction)
                    && attacker.HostileTo(x.Faction) && !x.HasMap && x.questTags.NullOrEmpty() && FactionWarUtility.OnSurface(x)).InRandomOrder().FirstOrDefault();
                if (target == null || SettlementCount(attacker) == 0)
                {
                    continue;
                }

                Faction defender = target.Faction;
                PlanetTile tile = target.Tile;
                string place = target.Label;
                float attackerPower = comp.PowerOf(attacker);
                WorldObject_WarArmy army = comp.TryLaunchArmy(attacker, target);
                if (army == null)
                {
                    sb.AppendLine($"info: {attacker.Name} cannot reach {place}");
                    continue;
                }

                Check(army.Spawned && army.path.Count >= 2 && army.path[0] == army.Tile && army.path[army.path.Count - 1] == tile && army.strength > 0f
                    && comp.PowerOf(attacker) < attackerPower, $"{attacker.Name} -> {place} ({defender.Name}): path {army.path.Count} tiles, strength {army.strength:F0}, arrives in {army.TicksToArrival / 60000f:F1} days");
                if (battles == 0)
                {
                    // 첫 군대는 틱을 실제로 돌려 경로를 따라 걷게 한다.
                    int pathTiles = army.path.Count;
                    int calls = 0;
                    int limit = pathTiles * WorldObject_WarArmy.TicksPerTile + 5000;
                    bool movedMidway = false;
                    while (!army.Destroyed && calls < limit)
                    {
                        army.DoTick();
                        calls++;
                        if (!movedMidway && army.pathIndex >= 1 && !army.AtDestination)
                        {
                            Vector3 pos = army.DrawPos;
                            movedMidway = army.Tile == army.path[army.pathIndex] && !float.IsNaN(pos.x) && pos != Vector3.zero;
                        }
                    }
                    Check(army.Destroyed && (movedMidway || pathTiles <= 2) && calls >= (pathTiles - 1) * WorldObject_WarArmy.TicksPerTile * 0.9f,
                        $"army walked {pathTiles} tiles by ticking and arrived after {calls} ticks ({calls / 60000f:F1} days)");
                }
                else
                {
                    army.pathIndex = army.path.Count - 1;
                    army.Tile = tile;
                    comp.ArmyArrived(army);
                }

                string outcome = target.Destroyed && Find.WorldObjects.DestroyedSettlementAt(tile) != null ? "razed"
                    : !target.Destroyed && target.Faction == attacker ? "captured"
                    : !target.Destroyed && target.Faction == defender ? "repelled" : null;
                Check(army.Destroyed && outcome != null, $"battle resolved: {outcome ?? "inconsistent state"}; {defender.Name} now has {SettlementCount(defender)} settlements, defeated={defender.defeated}");
                battles++;
            }
            if (battles == 0)
            {
                sb.AppendLine("info: no hostile pair of factions within reach, battle check skipped");
            }

            int factionsBefore = Find.FactionManager.AllFactionsListForReading.Count;
            Faction added = comp.TryAddFaction();
            Check(added != null && Find.FactionManager.AllFactionsListForReading.Count == factionsBefore + 1 && SettlementCount(added) >= 1
                && Find.FactionManager.AllFactionsListForReading.All(f => f == added || added.RelationWith(f, true) != null),
                $"new faction: {added?.Name} [{added?.def.defName}], settlements {(added == null ? 0 : SettlementCount(added))}, hostile to player={added?.HostileTo(Faction.OfPlayer)}");

            factions = comp.SyncFactions();
            sb.AppendLine($"info: peace made between two hostile factions: {comp.TryMakePeace(factions)}");

            // 행군 중인 적 군대 기습: 전투 맵을 열고, 물러나면 군대가 줄고, 다 물리치면 군대가 사라진다.
            Faction ambushed = factions.FirstOrDefault(f => f.HostileTo(Faction.OfPlayer) && comp.PowerOf(f) > 0f && f.def.humanlikeFaction);
            Settlement ambushTarget = ambushed == null ? null : Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction != ambushed && !x.Faction.IsPlayer && x.Faction.HostileTo(ambushed) && FactionWarUtility.OnSurface(x));
            WorldObject_WarArmy marching = ambushed == null || ambushTarget == null ? null : comp.TryLaunchArmy(ambushed, ambushTarget);
            if (marching == null)
            {
                sb.AppendLine("info: no hostile army could be launched, ambush check skipped");
            }
            else
            {
                Check(!ArmyAttackUtility.CanAttack(marching, marching.Tile).Accepted && ArmyAttackUtility.StartBattle(marching, marching.Tile) == null, "no battle opens on the settlement tile the army starts from");
                if (marching.path.Count > 2)
                {
                    marching.pathIndex = 1;
                    marching.Tile = marching.path[1];
                }
                Gizmo command = marching.GetGizmos().OfType<Command_Action>().FirstOrDefault(g => g.icon == ArmyAttackUtility.AttackTex);
                Check(command != null && command.Disabled && ArmyAttackUtility.CanAttack(marching, marching.Tile).Accepted,
                    $"ambush command on {marching.Label}: {(command == null ? "missing" : command.Disabled ? "disabled - " + command.disabledReason : "enabled")}");
                float strength = marching.strength;
                PlanetTile at = marching.Tile;
                WorldObject_ArmyBattle fight = ArmyAttackUtility.StartBattle(marching, at);
                TestRunner.ticking = false;
                Map field = GetOrGenerateMapUtility.GetOrGenerateMap(fight.Tile, ArmyAttackUtility.MapSize, null);
                TestRunner.ticking = true;
                List<Pawn> soldiers = field.mapPawns.SpawnedPawnsInFaction(ambushed).ToList();
                Check(field.Parent == fight && soldiers.Count == Mathf.RoundToInt(strength) && fight.initialEnemies == soldiers.Count && soldiers.All(p => Verse.AI.Group.LordUtility.GetLord(p) != null),
                    $"battle map {field.Size.x}x{field.Size.z}: {soldiers.Count} soldiers for an army showing strength {Mathf.RoundToInt(strength)}, lord {(soldiers.Count > 0 ? Verse.AI.Group.LordUtility.GetLord(soldiers[0]) : null)?.LordJob.GetType().Name}");
                Pawn scout = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                GenSpawn.Spawn(scout, CellFinder.RandomEdgeCell(field), field);
                // 병사들이 정찰병을 잡아 전투가 먼저 끝나면 군대가 다시 움직여서, 이 확인 동안은 병사들을 묶어 둔다.
                foreach (Pawn soldier in soldiers)
                {
                    soldier.stances.stunner.StunFor(WorldObject_WarArmy.TicksPerTile + 200, null, false, false);
                }
                int tileBefore = marching.pathIndex;
                for (int i = 0; i < WorldObject_WarArmy.TicksPerTile + 100; i++)
                {
                    Find.TickManager.DoSingleTick();
                }
                Check(marching.Engaged && marching.pathIndex == tileBefore && !fight.won, $"army holds still during the battle (path index {marching.pathIndex}), battle not won while {soldiers.Count(p => !p.Downed && !p.Dead)} soldiers stand");
                int half = soldiers.Count / 2;
                foreach (Pawn p in soldiers.Take(half))
                {
                    p.Destroy();
                }
                foreach (Pawn p in soldiers.Skip(half))
                {
                    p.jobs.StopAll();
                }
                scout.Destroy();
                for (int i = 0; i < 300 && !fight.Destroyed; i++)
                {
                    Find.TickManager.DoSingleTick();
                }
                Check(fight.Destroyed && !marching.Destroyed && marching.battle == null && marching.strength < strength && marching.strength > 0f,
                    $"left without winning with {soldiers.Count - half} of {soldiers.Count} standing: battle removed {fight.Destroyed}, army strength {strength:F0} -> {marching.strength:F0}");

                if (!marching.Destroyed)
                {
                    WorldObject_ArmyBattle second = ArmyAttackUtility.StartBattle(marching, marching.Tile);
                    TestRunner.ticking = false;
                    Map field2 = GetOrGenerateMapUtility.GetOrGenerateMap(second.Tile, ArmyAttackUtility.MapSize, null);
                    TestRunner.ticking = true;
                    Pawn witness = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                    GenSpawn.Spawn(witness, CellFinder.RandomEdgeCell(field2), field2);
                    foreach (Pawn p in field2.mapPawns.SpawnedPawnsInFaction(ambushed).ToList())
                    {
                        p.Destroy();
                    }
                    for (int i = 0; i < 120; i++)
                    {
                        Find.TickManager.DoSingleTick();
                    }
                    Check(second.won && marching.Destroyed, $"all soldiers gone with a colonist on the map: battle won {second.won}, army destroyed {marching.Destroyed}");
                    witness.Destroy();
                    for (int i = 0; i < 300 && !second.Destroyed; i++)
                    {
                        Find.TickManager.DoSingleTick();
                    }
                    sb.AppendLine($"info: battle site removed after the last colonist left: {second.Destroyed}");
                }
            }

            Settlement home = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == Faction.OfPlayer && x.HasMap && x.Map.IsPlayerHome && FactionWarUtility.OnSurface(x));
            WorldObject_WarArmy raidArmy = null;
            if (home != null)
            {
                foreach (Faction enemy in factions.Where(f => f.HostileTo(Faction.OfPlayer) && comp.PowerOf(f) > 0f)
                    .OrderBy(f => Find.WorldObjects.Settlements.Where(x => x.Faction == f).Min(x => Find.WorldGrid.ApproxDistanceInTiles(x.Tile, home.Tile))))
                {
                    raidArmy = comp.TryLaunchArmy(enemy, home);
                    if (raidArmy != null)
                    {
                        break;
                    }
                }
            }
            if (raidArmy == null)
            {
                sb.AppendLine($"info: no hostile faction can reach a player settlement (home found={home != null}), raid check skipped");
            }
            else
            {
                Map map = home.Map;
                Faction enemy = raidArmy.Faction;
                HashSet<int> thingsBefore = new HashSet<int>(map.listerThings.AllThings.Select(t => t.thingIDNumber));
                int creditBefore = comp.RaidCredit;
                sb.AppendLine($"{enemy.Name} -> {home.Label}: path {raidArmy.path.Count} tiles, arrives in {raidArmy.TicksToArrival / 60000f:F1} days");
                raidArmy.pathIndex = raidArmy.path.Count - 1;
                raidArmy.Tile = home.Tile;
                comp.ArmyArrived(raidArmy);

                List<Thing> arrived = map.listerThings.AllThings.Where(t => !thingsBefore.Contains(t.thingIDNumber) && ((t is Pawn p && p.Faction == enemy) || t is Skyfaller)).ToList();
                int expectedCredit = Yuudong2Settings.Current.factionWarReplaceRaids ? Mathf.Min(creditBefore + 1, 3) : creditBefore;
                Check(raidArmy.Destroyed && arrived.Count > 0 && comp.RaidCredit == expectedCredit,
                    $"raid on the player settlement: {arrived.Count(t => t is Pawn)} raiders spawned, {arrived.Count(t => t is Skyfaller)} incoming pods, raid credit {creditBefore} -> {comp.RaidCredit}");

                if (comp.RaidCredit > 0)
                {
                    int credit = comp.RaidCredit;
                    int thingsMid = map.listerThings.AllThings.Count;
                    FiringIncident fi = new FiringIncident(IncidentDefOf.RaidEnemy, Find.Storyteller.storytellerComps.First(), StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map));
                    bool fired = Find.Storyteller.TryFire(fi);
                    Check(!fired && comp.RaidCredit == credit - 1 && map.listerThings.AllThings.Count == thingsMid, $"storyteller raid skipped once: fired={fired}, raid credit {credit} -> {comp.RaidCredit}");
                }

                foreach (Thing thing in arrived.Where(t => !t.Destroyed))
                {
                    thing.Destroy();
                }
            }

            // 동맹 합세: 한 세력을 동맹으로 만들고, 적대 정착지 맵을 만든 뒤 동맹 군대를 도착시킨다.
            Faction ally = factions.Where(f => !f.HostileTo(Faction.OfPlayer) && Faction.OfPlayer.CanChangeGoodwillFor(f, 1) && SettlementCount(f) > 0)
                .OrderByDescending(comp.PowerOf).FirstOrDefault();
            WorldObject_WarArmy allyArmy = null;
            Settlement enemyBase = null;
            if (ally != null)
            {
                Faction.OfPlayer.TryAffectGoodwillWith(ally, 200, canSendMessage: false, canSendHostilityLetter: false);
                List<Settlement> allySettlements = Find.WorldObjects.Settlements.Where(x => x.Faction == ally).ToList();
                foreach (Settlement candidate in Find.WorldObjects.Settlements.Where(x => FactionWarUtility.IsWarFaction(x.Faction) && x.Faction.HostileTo(Faction.OfPlayer)
                    && ally.HostileTo(x.Faction) && !x.HasMap && x.questTags.NullOrEmpty() && FactionWarUtility.OnSurface(x))
                    .OrderBy(x => allySettlements.Min(o => Find.WorldGrid.ApproxDistanceInTiles(o.Tile, x.Tile))).Take(6))
                {
                    allyArmy = comp.TryLaunchArmy(ally, candidate);
                    if (allyArmy != null)
                    {
                        enemyBase = candidate;
                        break;
                    }
                }
            }
            if (allyArmy == null)
            {
                sb.AppendLine($"info: no ally with a reachable enemy of the player (ally candidate={ally?.Name ?? "none"}), join check skipped");
            }
            else
            {
                Faction defender = enemyBase.Faction;
                PlanetTile baseTile = enemyBase.Tile;
                Check(ally.PlayerRelationKind == FactionRelationKind.Ally && FactionWarUtility.CanJoinPlayer(ally, defender)
                    && allyArmy.sizeFactor >= 0.39f && allyArmy.sizeFactor <= 1.01f,
                    $"ally {ally.Name} marches on {enemyBase.Label} ({defender.Name}): strength {allyArmy.strength:F0}, size x{allyArmy.sizeFactor:F2} of a garrison");
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                Map battleMap = GetOrGenerateMapUtility.GetOrGenerateMap(baseTile, null);
                long mapMs = watch.ElapsedMilliseconds;
                watch.Restart();
                float sizeFactor = allyArmy.sizeFactor;
                float allyPoints = comp.AllyPoints(allyArmy, defender, battleMap);
                allyArmy.pathIndex = allyArmy.path.Count - 1;
                allyArmy.Tile = baseTile;
                comp.ArmyArrived(allyArmy);
                int allies = battleMap.mapPawns.SpawnedPawnsInFaction(ally).Count;
                int defenders = battleMap.mapPawns.SpawnedPawnsInFaction(defender).Count(x => x.RaceProps.Humanlike);
                float headRatio = defenders > 0 ? (float)allies / defenders : 0f;
                // 머릿수 비율이 군대 크기 배수에서 크게 벗어나지 않아야 한다(병사 값 추정 오차 허용).
                Check(allyArmy.Destroyed && allies > 0 && headRatio <= sizeFactor * 1.4f + 0.05f && headRatio >= sizeFactor * 0.5f,
                    $"allied army joined the battle: {allies} allied pawns against {defenders} defenders (x{headRatio:F2}, target x{sizeFactor:F2}; {allyPoints:F0} points, average raid pawn cost {WorldComponent_FactionWar.AverageRaidPawnCost(ally):F0}; map {mapMs} ms, allies {watch.ElapsedMilliseconds} ms)");

                SettlementDefeatUtility.CheckDefeated(enemyBase);
                Check(!enemyBase.Destroyed && enemyBase.Faction == defender, "settlement still held while defenders stand");

                foreach (Pawn pawn in battleMap.mapPawns.SpawnedPawnsInFaction(defender).ToList())
                {
                    pawn.Destroy();
                }
                EnsureAssaultParticipant(battleMap);
                int lettersAtCapture = Find.LetterStack.LettersListForReading.Count;
                SettlementDefeatUtility.CheckDefeated(enemyBase);
                if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.SettlementConquest))
                {
                    Check(!enemyBase.Destroyed && enemyBase.Faction == ally && Find.WorldObjects.DestroyedSettlementAt(baseTile) == null
                        && Find.LetterStack.LettersListForReading.Count == lettersAtCapture + 1, $"defenders gone: settlement captured by the ally, owner now {enemyBase.Faction?.Name}");
                    SettlementDefeatUtility.CheckDefeated(enemyBase);
                    Check(!enemyBase.Destroyed && enemyBase.Faction == ally && Find.LetterStack.LettersListForReading.Count == lettersAtCapture + 1, "captured settlement is left alone afterwards");
                }
                else
                {
                    ChoiceLetter_SettlementDefeated letter = Find.LetterStack.LettersListForReading.LastOrDefault() as ChoiceLetter_SettlementDefeated;
                    Check(enemyBase.Destroyed && battleMap.Parent is DestroyedSettlement && letter != null && letter.ally == ally
                        && Find.LetterStack.LettersListForReading.Count == lettersAtCapture + 1, "defenders gone: settlement destroyed, one choice letter with the ally option");
                    if (letter != null)
                    {
                        sb.AppendLine($"--- {letter.Label}");
                        sb.AppendLine(letter.Text.ToString());
                        sb.AppendLine("options: " + string.Join(" | ", letter.Choices.Select(DescribeOption)));
                        sb.AppendLine("---");
                        Settlement given = SettlementConquestUtility.GiveToAlly(letter);
                        Check(given != null && given.Faction == ally && battleMap.Parent == given && Find.WorldObjects.DestroyedSettlementAt(baseTile) == null
                            && !Find.LetterStack.LettersListForReading.Contains(letter), $"handed over: {given?.Label} now belongs to {given?.Faction?.Name}");
                        if (given != null)
                        {
                            SettlementDefeatUtility.CheckDefeated(given);
                            Check(!given.Destroyed && given.Faction == ally, "handed-over settlement is left alone afterwards");
                        }
                    }
                }
                Current.Game.DeinitAndRemoveMap(battleMap, false);
            }

            PlanetTile ruinTile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, null);
            if (ruinTile.Valid)
            {
                DestroyedSettlement oldRuins = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(ruinTile.LayerDef.DestroyedSettlementWorldObjectDef);
                oldRuins.Tile = ruinTile;
                Find.WorldObjects.Add(oldRuins);
                int ruinDays = Mathf.Max(1, Yuudong2Settings.Current.factionWarRuinDays);
                oldRuins.creationGameTicks = Find.TickManager.TicksGame - ruinDays * GenDate.TicksPerDay + 10;
                int removedEarly = comp.RemoveOldRuins(ruinDays);
                Check(!oldRuins.Destroyed, $"destroyed settlement younger than {ruinDays} days stays ({removedEarly} older ones removed)");
                oldRuins.creationGameTicks -= 10;
                comp.RemoveOldRuins(ruinDays);
                Check(oldRuins.Destroyed && !Find.WorldObjects.DestroyedSettlements.Contains(oldRuins), $"destroyed settlement is removed after {ruinDays} days");

                AbandonedSettlement abandoned = (AbandonedSettlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.AbandonedSettlement);
                abandoned.Tile = ruinTile;
                abandoned.SetFaction(Faction.OfPlayer);
                Find.WorldObjects.Add(abandoned);
                abandoned.creationGameTicks = Find.TickManager.TicksGame - ruinDays * GenDate.TicksPerDay + 10;
                comp.RemoveOldRuins(ruinDays);
                bool keptYoung = !abandoned.Destroyed;
                abandoned.creationGameTicks -= 10;
                comp.RemoveOldRuins(ruinDays);
                Check(keptYoung && abandoned.Destroyed, $"abandoned settlement stays before {ruinDays} days and is removed after");
                if (!abandoned.Destroyed)
                {
                    abandoned.Destroy();
                }
                if (!oldRuins.Destroyed)
                {
                    oldRuins.Destroy();
                }
            }
            else
            {
                sb.AppendLine("no free tile for the destroyed settlement check");
            }

            int lettersBefore = Find.LetterStack.LettersListForReading.Count;
            comp.DailyUpdate();
            Letter last = Find.LetterStack.LettersListForReading.LastOrDefault();
            Check(Find.LetterStack.LettersListForReading.Count > lettersBefore && last is ChoiceLetter, "daily summary letter sent");
            if (last is ChoiceLetter summary)
            {
                sb.AppendLine($"--- {summary.Label}");
                sb.AppendLine(summary.Text.ToString());
                sb.AppendLine("---");
            }
            sb.AppendLine($"armies on the map after the daily update: {comp.Armies.Count()}");

            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            foreach (IGrouping<string, string> group in errors.GroupBy(m => m.Split('\n')[0]).Take(15))
            {
                sb.AppendLine($"error x{group.Count()}: {group.Key}");
            }
            bad += errors.Count;
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 금지된 장비를 저장 구역 밖에 놓고, 바닐라 부패 처리를 하루 치씩 돌려 본다.
        public static string cutsceneReport = "not run";
        private static DateTime cutsceneStart;

        private static Faction GravshipRaider()
        {
            return Find.FactionManager.AllFactionsVisible
                .Where(f => !f.IsPlayer && !f.defeated && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && (int)f.def.techLevel >= (int)TechLevel.Industrial)
                .RandomElementWithFallback();
        }

        private static IncidentParms GravshipRaidParms(Map map, Faction faction)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = faction;
            parms.points = 1500f;
            return parms;
        }

        // 컷신은 여러 프레임에 걸쳐 진행되므로 러너가 시작과 끝을 따로 부른다.
        public static bool BeginGravshipCutscene()
        {
            if (!EnemyGravshipUtility.Active)
            {
                cutsceneReport = "skipped: feature not applied";
                return false;
            }

            if (GenCommandLine.CommandLineArgPassed("headless"))
            {
                cutsceneReport = "skipped: nothing renders without a window, run GameTest.ps1 -Windowed";
                return false;
            }

            Map map = Find.AnyPlayerHomeMap;
            Faction faction = GravshipRaider();
            if (map == null || faction == null || !ShipLibrary.WaitForScan(180000))
            {
                cutsceneReport = $"skipped: home map {map != null}, hostile industrial faction {faction != null}, designs {ShipLibrary.Count}";
                return false;
            }

            DebugViewSettings.saveGravshipRenders = true;
            cutsceneStart = DateTime.UtcNow;
            bool started = EnemyGravshipUtility.TryStartRaid((IncidentWorker_Raid)IncidentDefOf.RaidEnemy.Worker, GravshipRaidParms(map, faction), true);
            cutsceneReport = started ? "started as " + EnemyGravshipLanding.lastMode + "; " + EnemyGravshipUtility.lastReport : "FAIL: could not start";
            return started && EnemyGravshipLanding.Active;
        }

        public static void EndGravshipCutscene(bool timedOut)
        {
            DebugViewSettings.saveGravshipRenders = false;
            cutsceneReport = $"{(timedOut ? "FAIL: still running; " : "")}mode {EnemyGravshipLanding.lastMode}, stage {EnemyGravshipLanding.stage}, took {(DateTime.UtcNow - cutsceneStart).TotalSeconds:F1}s, "
                + $"cutscene flag {WorldComponent_GravshipController.CutsceneInProgress}, screenshot mode {Find.ScreenshotModeHandler.Active}, travelling {Find.GravshipController.IsGravshipTravelling}; {EnemyGravshipUtility.lastReport}";
        }

        private static void EnemyGravship(StringBuilder sb)
        {
            if (!EnemyGravshipUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Check(!cutsceneReport.StartsWith("FAIL") && !WorldComponent_GravshipController.CutsceneInProgress && !Find.ScreenshotModeHandler.Active, "cutscene landing: " + cutsceneReport);
            Check(ShipLibrary.WaitForScan(180000), $"design scan finished: {ShipLibrary.Count} files hold a gravship");
            int sampled = 0;
            System.Diagnostics.Stopwatch loadTimer = System.Diagnostics.Stopwatch.StartNew();
            List<string> shapes = new List<string>();
            foreach (string file in ShipLibrary.Files.Take(40))
            {
                sampled++;
                ShipDesign d = ShipLibrary.TryLoad(file);
                if (d != null)
                {
                    shapes.Add($"{d.size.x}x{d.size.z} {d.cells.Count}c {d.things.Count}t {d.floors.Count}f");
                }
            }
            Check(shapes.Count > 0, $"{shapes.Count} of {sampled} sampled files give a whole ship (read in {loadTimer.ElapsedMilliseconds} ms): {string.Join(", ", shapes.Take(14))}");

            Map map = Find.AnyPlayerHomeMap;
            Faction faction = GravshipRaider();
            if (map == null || faction == null)
            {
                sb.AppendLine("info: no home map or no hostile industrial faction, raid check skipped");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            foreach (float points in new[] { 300f, 1500f, 5000f, 10000f })
            {
                bool planned = EnemyGravshipUtility.TryPlan(map, points, out ShipDesign plan, out IntVec3 at);
                sb.AppendLine($"info: {points} points aims at {EnemyGravshipUtility.TargetCells(points)} cells -> {(planned ? $"{plan.size.x}x{plan.size.z} {plan.cells.Count} cells at {at}" : EnemyGravshipUtility.lastReport)}");
            }

            List<string> picks = new List<string>();
            for (int i = 0; i < 8; i++)
            {
                if (EnemyGravshipUtility.TryPlan(map, 20000f, out ShipDesign pick, out _))
                {
                    picks.Add(pick.source);
                }
            }

            bool repeated = Enumerable.Range(1, Math.Max(0, picks.Count - 1)).Any(i => picks[i] == picks[i - 1]);
            int bigTarget = EnemyGravshipUtility.TargetCells(20000f);
            List<ShipDesign> bigFits = ShipLibrary.Files.Select(ShipLibrary.TryLoad).Where(d => d != null && d.cells.Count <= bigTarget * 1.25f && d.cells.Count >= bigTarget * 0.5f).ToList();
            int bigPlaceable = bigFits.Count(d => EnemyGravshipUtility.TryFindSite(map, d, out _));
            sb.AppendLine($"info: designs of {bigTarget / 2}-{bigTarget * 5 / 4} cells: {bigFits.Count}, with a landing site on this map: {bigPlaceable}");
            Check(picks.Count < 2 || (!repeated && picks.Distinct().Count() > 2), $"8 plans at 20000 points pick {picks.Distinct().Count()} different ships, same ship twice in a row: {repeated}");

            int errorsBefore = TestRunner.TickErrors.Count;
            TestRunner.ticking = true;
            HashSet<Pawn> before = new HashSet<Pawn>(map.mapPawns.AllPawnsSpawned);
            int lordsBefore = map.lordManager.lords.Count;
            IncidentParms parms = GravshipRaidParms(map, faction);
            bool started = EnemyGravshipUtility.TryStartRaid((IncidentWorker_Raid)IncidentDefOf.RaidEnemy.Worker, parms, false);
            Check(started && EnemyGravshipLanding.lastMode.StartsWith("instant"), $"raid by {faction.Name} started without cutscene: {EnemyGravshipUtility.lastReport}");
            if (started)
            {
                List<IntVec3> cells = EnemyGravshipUtility.lastShipCells;
                HashSet<IntVec3> ship = new HashSet<IntVec3>(cells);
                Building_GravEngine engine = cells.Select(c => c.GetEdifice(map)).OfType<Building_GravEngine>().FirstOrDefault();
                Check(engine != null && engine.Faction == faction, $"grav engine aboard, owned by {engine?.Faction?.Name ?? "nobody"}");
                Check(cells.All(c => map.terrainGrid.FoundationAt(c)?.IsSubstructure == true), $"all {cells.Count} ship cells have substructure");
                List<Thing> buildings = cells.SelectMany(c => c.GetThingList(map)).Where(t => t is Building).Distinct().ToList();
                Check(buildings.Count >= 3 && buildings.Where(b => b.def.CanHaveFaction).All(b => b.Faction == faction),
                    $"{buildings.Count} buildings aboard: {string.Join(", ", buildings.GroupBy(b => b.def.defName).OrderByDescending(g => g.Count()).Take(10).Select(g => g.Key + " x" + g.Count()))}");
                int aboardItems = cells.Count(c => c.GetFirstItem(map) != null);
                Check(aboardItems == 0, $"items left under the ship: {aboardItems}");
                if (engine != null)
                {
                    sb.AppendLine($"info: engine supports {engine.ValidSubstructure.Count} of {cells.Count} cells, claimable by player: {engine.ClaimableBy(Faction.OfPlayer)}");
                }

                List<Pawn> raiders = map.mapPawns.AllPawnsSpawned.Where(p => !before.Contains(p) && p.Faction == faction).ToList();
                Check(raiders.Count > 0 && raiders.All(p => ship.Contains(p.Position)), $"{raiders.Count} raiders spawned, {raiders.Count(p => ship.Contains(p.Position))} of them aboard");
                Check(parms.raidArrivalMode == EnemyGravshipDefOf.Yuudong2_GravshipLanding && map.lordManager.lords.Count > lordsBefore,
                    $"arrival mode {parms.raidArrivalMode?.defName}, lord {map.lordManager.lords.LastOrDefault()?.LordJob?.GetType().Name}");
                for (int i = 0; i < 900; i++)
                {
                    Find.TickManager.DoSingleTick();
                }
                // 내린 뒤 바로 사살되는 경우가 있어, 서 있는 습격자가 배 안에 남아 있지 않으면 통과로 본다.
                int outside = raiders.Count(p => p.Spawned && !ship.Contains(p.Position));
                int standingAboard = raiders.Count(p => p.Spawned && !p.Dead && !p.Downed && ship.Contains(p.Position));
                Check(outside > 0 || standingAboard == 0, $"after 900 ticks {outside} of {raiders.Count} raiders have left the ship ({raiders.Count(p => p.Dead)} dead, {standingAboard} standing aboard)");
            }

            TestRunner.ticking = false;
            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            Check(errors.Count == 0, $"errors during the raid: {errors.Count}" + (errors.Count > 0 ? " - " + string.Join(" | ", errors.Take(4).Select(e => e.Split('\n')[0])) : ""));
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 플레이어 소유 배 두 척을 한 맵에 놓고, 시설이 자기 배의 엔진에만 연결되고 켜지는지 본다.
        private static void NoBeaconAlert(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            bool patched = HarmonyLib.Harmony.GetPatchInfo(HarmonyLib.AccessTools.Method(typeof(Alert_ShuttleLandingBeaconUnusable), "GetReport"))?.Prefixes.Any(x => x.owner.Contains("uudong")) == true;
            bool active = new Alert_ShuttleLandingBeaconUnusable().GetReport().active;
            Check(patched && !active, $"unusable beacon alert: patched {patched}, active {active}");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // EMP에 반응하는 뇌 이식물을 가진 정착민에게 EMP 반응을 일으켜, 뇌충격류 상태가 붙지 않는지 본다.
        private static void NoEmpBrainShock(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            Map map = Find.CurrentMap;
            HediffComp_ReactOnDamage comp = null;
            foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
            {
                comp = p.health.hediffSet.hediffs.Select(h => h.TryGetComp<HediffComp_ReactOnDamage>()).FirstOrDefault(c => c != null && c.Props.damageDefIncoming == DamageDefOf.EMP && Yuudong2Mod.HediffComp_ReactOnDamage_Notify_PawnPostApplyDamage_Patch.IsBrainShock(c.Props.createHediff));
                if (comp != null)
                {
                    break;
                }
            }
            if (comp == null)
            {
                Pawn p = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                HediffDef def = DefDatabase<HediffDef>.AllDefs.FirstOrDefault(d => d.comps != null && d.comps.OfType<HediffCompProperties_ReactOnDamage>().Any(c => c.damageDefIncoming == DamageDefOf.EMP && Yuudong2Mod.HediffComp_ReactOnDamage_Notify_PawnPostApplyDamage_Patch.IsBrainShock(c.createHediff)));
                BodyPartRecord brain = p?.health.hediffSet.GetBrain();
                if (p != null && def != null && brain != null)
                {
                    comp = p.health.AddHediff(def, brain).TryGetComp<HediffComp_ReactOnDamage>();
                }
            }
            if (comp == null)
            {
                sb.AppendLine("skipped: no EMP-reacting implant");
                return;
            }

            Pawn pawn = comp.parent.pawn;
            HediffDef made = comp.Props.createHediff;
            int before = pawn.health.hediffSet.hediffs.Count(h => h.def == made);
            comp.Notify_PawnPostApplyDamage(new DamageInfo(DamageDefOf.EMP, 10f), 10f);
            int after = pawn.health.hediffSet.hediffs.Count(h => h.def == made);
            Check(after == before, $"{pawn.LabelShort} {comp.parent.def.defName} hit by EMP: {made.defName} {before} -> {after}");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 벽 앞에 벽등을 달고, 그 칸을 덮는 자리에 왕복선 착륙이 허용되는지, 실제로 놓았을 때 벽등이 남는지 본다.
        private static void LandOverWallLamps(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            Map map = Find.CurrentMap;
            ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamedSilentFail("PassengerShuttle") ?? ThingDefOf.Shuttle;
            ThingDef lampDef = DefDatabase<ThingDef>.GetNamed("WallLamp");
            Rot4 rot = shuttleDef.defaultPlacingRot;
            IntVec3 found = IntVec3.Invalid;
            foreach (IntVec3 c in map.AllCells.InRandomOrder().Take(30000))
            {
                if (!(c + IntVec3.North * 2).InBounds(map) || RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere(c, map, shuttleDef, rot).Accepted == false)
                {
                    continue;
                }
                CellRect rect = GenAdj.OccupiedRect(c, rot, shuttleDef.size);
                if (rect.Cells.All(x => !x.Roofed(map)) && rect.Contains(c))
                {
                    found = c;
                    break;
                }
            }
            if (!found.IsValid)
            {
                sb.AppendLine("skipped: no landing spot");
                return;
            }

            CellRect occupied = GenAdj.OccupiedRect(found, rot, shuttleDef.size);
            IntVec3 lampCell = new IntVec3(occupied.minX, 0, occupied.maxZ);
            IntVec3 wallCell = lampCell + IntVec3.North;
            Thing wall = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), wallCell, map, WipeMode.Vanish);
            Thing lamp = GenSpawn.Spawn(ThingMaker.MakeThing(lampDef), lampCell, map, Rot4.North, WipeMode.Vanish);
            AcceptanceReport report = RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere(found, map, shuttleDef, rot);
            Check(report.Accepted, $"shuttle landing over a wall lamp at {lampCell}: {(report.Accepted ? "accepted" : report.Reason)}");

            ShipLandingArea area = new ShipLandingArea(occupied, map);
            area.beacons.Add(new CompShipLandingBeacon { props = new CompProperties_ShipLandingBeacon() });
            area.RecalculateBlockingThing();
            Check(area.FirstBlockingThing != lamp, $"beacon landing area blocked by: {area.FirstBlockingThing?.LabelShort ?? "nothing"}");

            Thing shuttle = GenSpawn.Spawn(ThingMaker.MakeThing(shuttleDef), found, map, rot, WipeMode.Vanish);
            Check(!lamp.Destroyed && lamp.Spawned, $"wall lamp after the shuttle spawned: {(lamp.Destroyed ? "destroyed" : "kept")}");
            shuttle.Destroy();
            if (!lamp.Destroyed)
            {
                lamp.Destroy();
            }
            if (!wall.Destroyed)
            {
                wall.Destroy();
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 배수를 3으로 바꿔 다시 곱하고, 강철·식사는 3배, 무기는 그대로인지, 실제로 한 칸에 그만큼 쌓이는지 본다.
        private static void StackLimit(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.StackLimit))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            int saved = Yuudong2Settings.Current.stackLimitMultiplier;
            ThingDef rifle = DefDatabase<ThingDef>.GetNamed("Gun_AssaultRifle");
            Yuudong2Settings.Current.stackLimitMultiplier = 3;
            StackLimitUtility.Apply();
            int steelOriginal = StackLimitUtility.OriginalLimit(ThingDefOf.Steel);
            Check(ThingDefOf.Steel.stackLimit == steelOriginal * 3, $"steel x3: {steelOriginal} -> {ThingDefOf.Steel.stackLimit}");
            Check(ThingDefOf.MealSimple.stackLimit == StackLimitUtility.OriginalLimit(ThingDefOf.MealSimple) * 3, $"simple meal x3: {ThingDefOf.MealSimple.stackLimit}");
            Check(rifle.stackLimit == 1, $"assault rifle stays {rifle.stackLimit}");

            Thing a = ThingMaker.MakeThing(ThingDefOf.Steel);
            a.stackCount = steelOriginal * 2;
            Thing b = ThingMaker.MakeThing(ThingDefOf.Steel);
            b.stackCount = steelOriginal;
            bool absorbed = a.TryAbsorbStack(b, true);
            Check(absorbed && a.stackCount == steelOriginal * 3, $"one stack holds {a.stackCount} steel after merging");

            Yuudong2Settings.Current.stackLimitMultiplier = 1;
            StackLimitUtility.Apply();
            Check(ThingDefOf.Steel.stackLimit == steelOriginal, $"back to x1: steel {ThingDefOf.Steel.stackLimit}");
            Yuudong2Settings.Current.stackLimitMultiplier = saved;
            StackLimitUtility.Apply();
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 불러온 정책이 무기를 허용하는지, 무기를 뺀 정책을 주면 내려놓는 일을 주는지, 직접 장착시킨 무기는 두는지 본다.
        private static void PolicyWeapons(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            if (!PolicyWeaponsUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            ThingFilter global = (ThingFilter)HarmonyLib.AccessTools.Property(typeof(Dialog_ManageApparelPolicies), "ApparelGlobalFilter").GetValue(null);
            ThingDef rifle = DefDatabase<ThingDef>.GetNamed("Gun_AssaultRifle");
            Check(global.Allows(rifle), "policy window lists weapons");
            List<ApparelPolicy> policies = Current.Game.outfitDatabase.AllOutfits;
            sb.AppendLine($"info: policies allowing the assault rifle: {policies.Count(p => p.filter.Allows(rifle))}/{policies.Count}");

            Pawn pawn = Find.CurrentMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.equipment?.Primary != null && !p.Drafted && !p.InMentalState);
            if (pawn == null)
            {
                sb.AppendLine("skipped: no armed colonist");
                return;
            }
            ThingWithComps weapon = pawn.equipment.Primary;
            ApparelPolicy before = pawn.outfits.CurrentApparelPolicy;
            ApparelPolicy test = Current.Game.outfitDatabase.MakeNewOutfit();
            Check(test.filter.Allows(weapon.def), "a new policy allows weapons");
            test.filter.SetAllow(weapon.def, false);
            pawn.outfits.CurrentApparelPolicy = test;
            bool wasForced = GameComponent_PolicyWeapons.Instance.IsForced(weapon);
            GameComponent_PolicyWeapons.Instance.SetForced(weapon, false);
            Verse.AI.Job job = PolicyWeaponsUtility.DropJob(pawn);
            Check(job != null && job.def == JobDefOf.DropEquipment && job.targetA.Thing == weapon, $"{pawn.LabelShort} drops {weapon.LabelShort} left out of the policy: {job?.def.defName ?? "no job"}");
            GameComponent_PolicyWeapons.Instance.SetForced(weapon, true);
            job = PolicyWeaponsUtility.DropJob(pawn);
            Check(job == null, $"a weapon equipped by order is kept: {job?.def.defName ?? "no job"}");
            Check(!PolicyWeaponsUtility.AllowsPickup(pawn, weapon), "the weapon is not picked up on its own");

            GameComponent_PolicyWeapons.Instance.SetForced(weapon, wasForced);
            pawn.outfits.CurrentApparelPolicy = before;
            Current.Game.outfitDatabase.TryDelete(test);
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 랫킨 모드가 있을 때 파동 미니건과 광폭쥐 프로젝트가 읽혔는지, 연결과 수치, 랫킨 정착민이 장착해 쏠 수 있는지 본다.
        // 가까운 적 먼저 쏘기: 방금 쏘던 먼 적(+40)보다 5칸 앞까지 온 적의 점수가 높아야 한다.
        private static void CloseThreatFirstProbe(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.CloseThreatFirst))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Map map = Find.AnyPlayerHomeMap;
            Pawn shooter = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.equipment?.Primary != null && p.equipment.Primary.def.IsRangedWeapon);
            Faction enemy = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction);
            if (shooter == null || enemy == null)
            {
                sb.AppendLine("skipped: no colonist with a gun or no hostile faction");
                return;
            }
            bool Open(IntVec3 c) => c.InBounds(map) && c.Standable(map) && c.GetFirstPawn(map) == null;
            IntVec3 near = GenRadial.RadialCellsAround(shooter.Position, 5f, true).Where(c => c.DistanceTo(shooter.Position) >= 4.5f && Open(c)).FirstOrDefault();
            IntVec3 far = GenRadial.RadialCellsAround(shooter.Position, 30f, true).Where(c => c.DistanceTo(shooter.Position) >= 28f && Open(c)).FirstOrDefault();
            if (!near.IsValid || !far.IsValid)
            {
                sb.AppendLine("skipped: no open cells at 5 and 30 cells");
                return;
            }
            Pawn closeOne = (Pawn)GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Villager, enemy), near, map);
            Pawn farOne = (Pawn)GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Villager, enemy), far, map);
            try
            {
                shooter.mindState.lastAttackTargetTick = Find.TickManager.TicksGame;
                shooter.mindState.lastAttackedTarget = farOne;
                MethodInfo score = AccessTools.Method(typeof(AttackTargetFinder), "GetShootingTargetScore");
                Verb verb = shooter.CurrentEffectiveVerb;
                float closeScore = (float)score.Invoke(null, new object[] { closeOne, shooter, verb });
                float farScore = (float)score.Invoke(null, new object[] { farOne, shooter, verb });
                Check(closeScore > farScore, $"enemy 5 cells away {closeScore:F0} beats the far one just shot at {farScore:F0}");
                float enemyView = CloseThreatFirstUtility.Bonus(shooter, closeOne);
                Check(enemyView == 0f, $"enemies choosing targets get no bonus: {enemyView}");
            }
            finally
            {
                closeOne.Destroy();
                farOne.Destroy();
                shooter.mindState.lastAttackedTarget = null;
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 파동 미니건 탄이 저각 보호막에 막히면 EMP처럼 보호막이 꺼지고(무력화), 보통 탄은 그대로 막힌다.
        // 만능합금: 모든 재료 종류에 들고, 깎는 수치가 없고, 천상비늘(미호 모드)보다는 약하며, 벽에 미관·청결을 더한다.
        private static void OmnialloyProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            ThingDef alloy = DefDatabase<ThingDef>.GetNamedSilentFail("Y2_Omnialloy");
            if (alloy == null)
            {
                sb.AppendLine("FAIL: Y2_Omnialloy not loaded");
                sb.AppendLine("FAIL: 1");
                return;
            }
            string[] cats = { "Metallic", "Stony", "Woody", "Fabric", "Leathery" };
            Check(cats.All(c => alloy.stuffProps.categories.Any(sc => sc.defName == c)), $"usable as {string.Join(", ", alloy.stuffProps.categories.Select(c => c.defName))}");
            StuffProperties sp = alloy.stuffProps;
            Check(sp.statFactors.GetStatFactorFromList(StatDefOf.WorkToMake) <= 1f && sp.statFactors.GetStatFactorFromList(StatDefOf.WorkToBuild) <= 1f
                && sp.statFactors.GetStatFactorFromList(StatDefOf.Flammability) == 0f && sp.statFactors.GetStatFactorFromList(StatDefOf.MeleeWeapon_CooldownMultiplier) <= 1f,
                "no penalties: work x1, flammability 0, melee cooldown under x1");

            StatDef[] bases = { StatDefOf.StuffPower_Armor_Sharp, StatDefOf.StuffPower_Armor_Blunt, StatDefOf.StuffPower_Armor_Heat, StatDefOf.StuffPower_Insulation_Cold, StatDefOf.StuffPower_Insulation_Heat, StatDefOf.SharpDamageMultiplier, StatDefOf.BluntDamageMultiplier };
            StatDef[] factors = { StatDefOf.MaxHitPoints, StatDefOf.Beauty };
            ThingDef scale = DefDatabase<ThingDef>.GetNamedSilentFail("Miho_CelestialScale");
            foreach (StatDef stat in bases)
            {
                float mine = alloy.GetStatValueAbstract(stat);
                float theirs = scale?.GetStatValueAbstract(stat) ?? float.NaN;
                Check(scale == null || mine < theirs, $"{stat.defName}: omnialloy {mine:0.##} / celestial scale {theirs:0.##}");
            }
            foreach (StatDef stat in factors)
            {
                float mine = sp.statFactors.GetStatFactorFromList(stat);
                float theirs = scale?.stuffProps.statFactors.GetStatFactorFromList(stat) ?? float.NaN;
                Check(scale == null || mine < theirs, $"{stat.defName} factor: omnialloy x{mine:0.##} / celestial scale x{theirs:0.##}");
            }
            if (scale == null)
            {
                sb.AppendLine("info: Miho mod not loaded, no comparison");
            }
            else
            {
                foreach (StatDef stat in new[] { StatDefOf.Beauty, StatDefOf.Cleanliness })
                {
                    float mine = sp.statOffsets.GetStatOffsetFromList(stat);
                    float theirs = scale.stuffProps.statOffsets.GetStatOffsetFromList(stat);
                    Check(theirs >= mine, $"{stat.defName} offset: omnialloy +{mine:0.##} / celestial scale +{theirs:0.##} (patched)");
                }
            }

            Thing wall = ThingMaker.MakeThing(ThingDefOf.Wall, alloy);
            Thing steelWall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel);
            float wallBeauty = wall.GetStatValue(StatDefOf.Beauty);
            float wallClean = wall.GetStatValue(StatDefOf.Cleanliness);
            Check(wallClean >= 0.59f && wallBeauty >= steelWall.GetStatValue(StatDefOf.Beauty) + 29f, $"omnialloy wall: beauty {wallBeauty:0.##} (steel wall {steelWall.GetStatValue(StatDefOf.Beauty):0.##}), cleanliness {wallClean:0.##}, hit points {wall.MaxHitPoints} (steel {steelWall.MaxHitPoints})");
            Check(ThingDefOf.Wall.stuffCategories.Any(c => sp.categories.Contains(c)), "walls accept it");

            TerrainDef tile = DefDatabase<TerrainDef>.GetNamedSilentFail("Y2_OmnialloyTile");
            Check(tile != null && tile.GetStatValueAbstract(StatDefOf.Cleanliness) >= 0.6f && tile.BuildableByPlayer, $"omnialloy tile: cleanliness {tile?.GetStatValueAbstract(StatDefOf.Cleanliness):0.##}, beauty {tile?.GetStatValueAbstract(StatDefOf.Beauty):0.##}");

            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("Y2_Make_Omnialloy");
            ThingDef bench = DefDatabase<ThingDef>.GetNamedSilentFail("FabricationBench");
            Check(recipe != null && bench != null && bench.AllRecipes.Contains(recipe) && recipe.products.Any(p => p.thingDef == alloy),
                $"fabrication bench makes it from {string.Join(", ", recipe?.ingredients.Select(i => i.Summary) ?? Enumerable.Empty<string>())}");
            Check(alloy.label == "만능합금" || alloy.label == "omnialloy", $"label {alloy.label}");
            string[] textures = { "a", "b", "c" };
            Check(textures.All(s => ContentFinder<Texture2D>.Get("Yuudong2/Things/Omnialloy/Omnialloy_" + s, false) != null), "item textures a, b, c load");
            Color celestialColor = scale?.stuffProps.color ?? new Color32(254, 254, 254, 255);
            Check(Mathf.Abs(sp.color.r - celestialColor.r) < 0.01f && Mathf.Abs(sp.color.g - celestialColor.g) < 0.01f && Mathf.Abs(sp.color.b - celestialColor.b) < 0.01f,
                $"stuff color {sp.color} matches the celestial scale {celestialColor}; an omnialloy wall draws in {wall.DrawColor}");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 랫킨 에너지 방패 능력: 사이링크·초집중 없이 저각 보호막을 펼치고 12시간 쿨타임이 돈다.
        private static void RatkinLowShieldProbe(StringBuilder sb)
        {
            AbilityDef def = DefDatabase<AbilityDef>.GetNamedSilentFail(RatkinShieldLowShieldUtility.AbilityName);
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.RatkinShieldLowShield) || def == null)
            {
                sb.AppendLine("skipped: feature not applied or no ratkin energy shield ability");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Check(def.comps.Count == 1 && def.comps[0] is CompProperties_AbilityDeployLowShield, $"ability comps: {string.Join(", ", def.comps.Select(c => c.GetType().Name))}");
            Check(def.PsyfocusCost == 0f && def.EntropyGain == 0f, $"no psyfocus ({def.PsyfocusCost}) or neural heat ({def.EntropyGain})");
            Check(def.cooldownTicksRange.min == RatkinShieldLowShieldUtility.CooldownTicks, $"cooldown {def.cooldownTicksRange.min} ticks; label '{def.label}'");
            ThingDef shieldDef = DefDatabase<ThingDef>.GetNamedSilentFail("RK_EnergyShield");
            Check(shieldDef?.apparel?.abilities?.Contains(def) == true, "the energy shield still grants the ability");

            Map map = Find.AnyPlayerHomeMap;
            Pawn pawn = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.psychicEntropy?.Psylink == null)
                ?? map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed);
            foreach (Pawn wearer in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists)
            {
                Apparel worn = wearer.apparel?.WornApparel.FirstOrDefault(a => a.def == shieldDef);
                if (worn != null)
                {
                    Ability saved = worn.AllAbilitiesForReading.FirstOrDefault(a => a.def == def);
                    sb.AppendLine($"info: {wearer.LabelShort} wears an energy shield; its saved ability uses {string.Join(", ", saved?.comps?.Select(c => c.GetType().Name) ?? Enumerable.Empty<string>())}");
                }
            }
            if (pawn == null)
            {
                sb.AppendLine("skipped cast: no colonist");
            }
            else
            {
                Ability ability = AbilityUtility.MakeAbility(def, pawn);
                bool wasDrafted = pawn.Drafted;
                if (pawn.drafter != null)
                {
                    pawn.drafter.Drafted = true;
                }
                bool canCast = !ability.GizmoDisabled(out string reason);
                if (pawn.drafter != null)
                {
                    pawn.drafter.Drafted = wasDrafted;
                }
                Check(canCast, $"{pawn.LabelShort} (psylink {pawn.psychicEntropy?.Psylink != null}) can cast it: {reason}");
                ability.Activate(pawn, pawn);
                FollowingLowShield shield = map.listerThings.ThingsOfDef(RatkinShieldLowShieldUtility.ShieldDef).OfType<FollowingLowShield>().FirstOrDefault(s => s.Target == pawn);
                CompProjectileInterceptor comp = shield?.TryGetComp<CompProjectileInterceptor>();
                Check(shield != null && shield.Position == pawn.Position && comp != null && comp.Props.radius > 4f && !comp.Props.interceptOutgoingProjectiles,
                    $"a low shield came up on {pawn.LabelShort} at {shield?.Position} (radius {comp?.Props.radius}, lets bullets out {comp?.Props.interceptOutgoingProjectiles == false}, burnout {shield?.TryGetComp<CompDestroyAfterDelay>()?.Props.delayTicks} ticks)");
                Check(ability.CooldownTicksRemaining == RatkinShieldLowShieldUtility.CooldownTicks, $"cooldown left {ability.CooldownTicksRemaining} ticks");
                Check(PulseMinigunShieldBreakUtility.IsLowShield(RatkinShieldLowShieldUtility.ShieldDef), "the pulse minigun treats it as a low shield");
                if (shield != null)
                {
                    // 정착민을 옆 칸으로 옮기고 보호막이 한 틱 뒤 따라오는지 본다.
                    IntVec3 start = pawn.Position;
                    IntVec3 start0 = pawn.Position;
                    IntVec3 next = CellFinder.TryFindRandomCellNear(start0, map, 6, c => c != start0 && c.Standable(map) && c.GetFirstPawn(map) == null, out IntVec3 found) ? found : IntVec3.Invalid;
                    if (next.IsValid)
                    {
                        pawn.jobs?.StopAll();
                        pawn.pather?.StopDead();
                        pawn.Position = next;
                        pawn.Notify_Teleported();
                        shield.DoTick();
                        Check(shield.Position == pawn.Position, $"after {pawn.LabelShort} moved from {start} to {next} the shield is at {shield.Position}");
                        pawn.Position = start;
                        pawn.Notify_Teleported();
                    }
                    else
                    {
                        sb.AppendLine("info: no free cell next to the colonist to test following");
                    }
                    if (!shield.Destroyed)
                    {
                        shield.Destroy();
                    }
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 채굴 원정: 왕복선 하나와 자원 소행성 하나로 보내기·도착·채굴·귀환을 끝까지 돌려 본다(도착과 채굴 시간은 앞당긴다).
        private static void MiningExpeditionProbe(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.MiningExpedition))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Check(Harmony.GetPatchInfo(AccessTools.Method(typeof(WorldSelector), "HandleWorldClicks"))?.Prefixes.Any(x => x.owner.StartsWith("yuudong2.yuudong2mod.", StringComparison.Ordinal)) == true, "world map right-click is patched");

            Map map = Find.AnyPlayerHomeMap;
            ThingDef shuttleDef = DefDatabase<ThingDef>.GetNamedSilentFail("PassengerShuttle");
            WorldObjectDef asteroidDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail("AsteroidMiningSite");
            if (map == null || shuttleDef == null || asteroidDef == null)
            {
                sb.AppendLine("skipped: no home map, passenger shuttle or asteroid def");
                return;
            }

            Building shuttle = MiningExpeditionUtility.PlayerShuttles().FirstOrDefault(s => s.Map == map && MiningExpeditionUtility.ShuttleProblem(s, map.Parent, out _, out _, out _, out _) == null);
            if (shuttle == null)
            {
                bool Fits(IntVec3 c) => GenAdj.OccupiedRect(c, shuttleDef.defaultPlacingRot, shuttleDef.size).ExpandedBy(1).Cells.All(x => x.InBounds(map) && x.Standable(map) && !x.Roofed(map) && x.GetEdifice(map) == null && x.GetFirstPawn(map) == null && !x.Fogged(map));
                IntVec3 spot = CellFinder.TryFindRandomCellNear(map.Center, map, 60, Fits, out IntVec3 found) ? found : IntVec3.Invalid;
                if (!spot.IsValid)
                {
                    sb.AppendLine("skipped: no shuttle and no open spot to build one");
                    return;
                }
                shuttle = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(shuttleDef), spot, map, shuttleDef.defaultPlacingRot);
                shuttle.SetFaction(Faction.OfPlayer);
                sb.AppendLine($"info: spawned a test passenger shuttle at {spot}");
            }
            CompRefuelable tank = shuttle.TryGetComp<CompRefuelable>();
            tank.Refuel(tank.Props.fuelCapacity - tank.Fuel);
            shuttle.TryGetComp<CompLaunchable>().lastLaunchTick = -1;

            // 집과 같은 층에서 왕복선 사거리 안(가장 먼 칸)에 우라늄 소행성을 놓는다.
            PlanetTile home = map.Tile;
            int maxDistance = shuttle.TryGetComp<CompLaunchable>().MaxLaunchDistanceAtFuelLevel(tank.Props.fuelCapacity, home.Layer);
            sb.AppendLine($"info: shuttle range on {home.Layer.Def.defName} is {maxDistance} tiles");
            PlanetTile tile = PlanetTile.Invalid;
            int best = 0;
            for (int i = 0; i < home.Layer.TilesCount; i++)
            {
                PlanetTile t = new PlanetTile(i, home.Layer);
                if (Find.WorldGrid.ApproxDistanceInTiles(home, t) > maxDistance + 2 || Find.WorldObjects.AnyWorldObjectAt(t))
                {
                    continue;
                }
                int d = Find.WorldGrid.TraversalDistanceBetween(home, t, passImpassable: true, int.MaxValue, canTraverseLayers: true);
                if (d >= 1 && d <= maxDistance && d > best)
                {
                    best = d;
                    tile = t;
                }
            }
            if (!tile.Valid)
            {
                sb.AppendLine("skipped: no free tile near home");
                return;
            }
            SpaceMapParent asteroid = (SpaceMapParent)WorldObjectMaker.MakeWorldObject(asteroidDef);
            asteroid.Tile = tile;
            asteroid.preciousResource = DefDatabase<ThingDef>.GetNamed("MineableUranium");
            Find.WorldObjects.Add(asteroid);

            MiningExpeditionUtility.Deposit deposit = MiningExpeditionUtility.DepositAt(asteroid);
            Check(deposit != null && deposit.mineable == DefDatabase<ThingDef>.GetNamed("MineableUranium") && deposit.totalCells >= 52 && deposit.totalCells <= 72, $"uranium asteroid deposit: {deposit?.totalCells} cells (vanilla 52~72)");
            List<FloatMenuOption> options = MiningExpeditionUtility.OptionsFor(asteroid);
            foreach (FloatMenuOption option in options)
            {
                sb.AppendLine($"info: option '{option.Label}' {(option.Disabled ? "(disabled)" : "")}");
            }

            Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => MiningExpeditionUtility.CanGo(p, out _));
            if (pawn == null || deposit == null)
            {
                Check(false, "a colonist who can mine and pilot");
                asteroid.Destroy();
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            Check(options.Any(o => !o.Disabled), "right-click menu offers an expedition");

            // 화학연료를 넉넉히 둔다.
            Thing fuelStock = ThingMaker.MakeThing(ThingDefOf.Chemfuel);
            fuelStock.stackCount = 150;
            GenPlace.TryPlaceThing(fuelStock, shuttle.Position, map, ThingPlaceMode.Near);
            Thing fuelStock2 = ThingMaker.MakeThing(ThingDefOf.Chemfuel);
            fuelStock2.stackCount = 150;
            GenPlace.TryPlaceThing(fuelStock2, shuttle.Position, map, ThingPlaceMode.Near);

            MiningExpeditionUtility.Plan plan = MiningExpeditionUtility.MakePlan(shuttle, pawn, asteroid, deposit);
            CompTransporter transporter = shuttle.TryGetComp<CompTransporter>();
            float capacity = transporter.MassCapacity - MiningExpeditionUtility.PawnMass(pawn);
            float oreMass = plan.units * ThingDefOf.Uranium.GetStatValueAbstract(StatDefOf.Mass);
            Check(plan.units > 0 && oreMass <= capacity + 0.01f && oreMass >= capacity - 1.01f, $"plan: {plan.units} uranium ({oreMass:0} kg) for {capacity:0} kg of room ({transporter.MassCapacity:0} capacity - {pawn.LabelShort}), {plan.cells} cells, mining {plan.miningTicks.ToStringTicksToPeriod()}, flight {plan.travelTicks.ToStringTicksToPeriod()}, fuel out {plan.outboundFuel:0} / back {plan.returnFuel:0}");

            float stockBefore = MiningExpeditionUtility.AvailableChemfuel(map);
            float tankBefore = tank.Fuel;
            int remainingBefore = MiningExpeditionUtility.RemainingCells(asteroid, deposit);
            bool sent = MiningExpeditionUtility.Send(plan);
            float stockAfter = MiningExpeditionUtility.AvailableChemfuel(map);
            Check(sent && !shuttle.Spawned && !pawn.Spawned, $"sent: shuttle and {pawn.LabelShort} left the map");
            Check(Mathf.Abs(stockBefore - stockAfter - Mathf.CeilToInt(plan.returnFuel)) < 1.5f && Mathf.Abs(tankBefore - tank.Fuel - plan.outboundFuel) < 1.5f,
                $"chemfuel: stores {stockBefore} -> {stockAfter} (carried {Mathf.CeilToInt(plan.returnFuel)}), tank {tankBefore:0} -> {tank.Fuel:0} (flight out {plan.outboundFuel:0})");
            Check(MiningExpeditionUtility.RemainingCells(asteroid, deposit) == remainingBefore - plan.cells, $"deposit left {MiningExpeditionUtility.RemainingCells(asteroid, deposit)} of {remainingBefore} cells");

            MethodInfo arrived = AccessTools.Method(typeof(TravellingTransporters), "Arrived");
            TravellingTransporters outbound = Find.WorldObjects.AllWorldObjects.OfType<TravellingTransporters>().FirstOrDefault(t => t.ContainsPawn(pawn));
            if (outbound == null)
            {
                // 이륙 연출(스카이폴러)이 아직 맵에 있으면 끝까지 돌린다.
                Skyfaller leaving = map.listerThings.AllThings.OfType<Skyfaller>().FirstOrDefault(s => s.innerContainer.Any(t => t is ActiveTransporter a && a.Contents.innerContainer.Contains(pawn)));
                for (int i = 0; i < 2000 && leaving != null && leaving.Spawned; i++)
                {
                    leaving.DoTick();
                }
                outbound = Find.WorldObjects.AllWorldObjects.OfType<TravellingTransporters>().FirstOrDefault(t => t.ContainsPawn(pawn));
            }
            Check(outbound != null && outbound.destinationTile == asteroid.Tile, $"flying to the asteroid ({outbound?.def.defName})");
            if (outbound == null)
            {
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            Traverse.Create(outbound).Field("traveledPct").SetValue(1f);
            arrived.Invoke(outbound, null);
            MiningExpeditionCamp camp = Find.WorldObjects.AllWorldObjects.OfType<MiningExpeditionCamp>().FirstOrDefault(c => c.Pawns.Contains(pawn));
            Check(camp != null && camp.Tile == asteroid.Tile && !asteroid.HasMap, $"camp set up at the asteroid without a map: {camp?.GetInspectString()?.Replace("\n", " | ")}");
            if (camp == null)
            {
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            camp.returnTick = Find.TickManager.TicksGame;
            Check(camp.TryReturn() && camp.Destroyed, "camp finished mining and launched back");
            TravellingTransporters back = Find.WorldObjects.AllWorldObjects.OfType<TravellingTransporters>().FirstOrDefault(t => t.ContainsPawn(pawn));
            Check(back != null && back.destinationTile == map.Tile, "flying back home");
            if (back != null)
            {
                Traverse.Create(back).Field("traveledPct").SetValue(1f);
                arrived.Invoke(back, null);
            }
            ThingOwner cargo = transporter.innerContainer;
            int ore = cargo.Where(t => t.def == ThingDefOf.Uranium).Sum(t => t.stackCount);
            int leftFuel = cargo.Where(t => t.def == ThingDefOf.Chemfuel).Sum(t => t.stackCount);
            TransportShip ship = shuttle.TryGetComp<CompShuttle>().shipParent;
            List<ShipJob> jobs = Traverse.Create(ship).Field("shipJobs").GetValue<List<ShipJob>>();
            ShipJob_Unload unload = jobs.Append(ship.curJob).OfType<ShipJob_Unload>().FirstOrDefault();
            Check(ore == plan.units && leftFuel == 0 && cargo.Contains(pawn), $"landed with {ore} uranium, {pawn.LabelShort} aboard, {leftFuel} chemfuel left over");
            Check(unload != null && unload.dropMode == TransportShipDropMode.All, $"the shuttle unloads everything on landing ({unload?.dropMode})");
            Check(asteroid.Spawned == (MiningExpeditionUtility.RemainingCells(asteroid, deposit) > 0), $"asteroid kept while ore remains ({MiningExpeditionUtility.RemainingCells(asteroid, deposit)} cells left, still there {asteroid.Spawned})");
            if (asteroid.Spawned)
            {
                asteroid.Destroy();
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 상인 우라늄 재고: 플라스틸을 파는 상인은 우라늄도 그만큼 판다.
        private static void UraniumStockProbe(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.UraniumStock))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            int bad = 0;
            int traders = 0;
            FieldInfo thingField = AccessTools.Field(typeof(StockGenerator_SingleDef), "thingDef");
            foreach (TraderKindDef trader in DefDatabase<TraderKindDef>.AllDefsListForReading)
            {
                List<StockGenerator_SingleDef> singles = trader.stockGenerators?.OfType<StockGenerator_SingleDef>().ToList() ?? new List<StockGenerator_SingleDef>();
                StockGenerator_SingleDef plasteel = singles.FirstOrDefault(g => thingField.GetValue(g) == ThingDefOf.Plasteel);
                if (plasteel == null)
                {
                    continue;
                }
                traders++;
                StockGenerator_SingleDef uranium = singles.FirstOrDefault(g => thingField.GetValue(g) == ThingDefOf.Uranium);
                bool ok = uranium != null && uranium.trader == trader && uranium.countRange.min >= plasteel.countRange.min && uranium.countRange.max >= plasteel.countRange.max;
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {trader.defName}: plasteel {plasteel.countRange}, uranium {uranium?.countRange.ToString() ?? "none"}");
            }
            sb.AppendLine($"info: {UraniumStockUtility.Changed} trader kinds changed out of {traders} selling plasteel");
            Map map = Find.AnyPlayerHomeMap;
            TraderKindDef orbital = DefDatabase<TraderKindDef>.GetNamedSilentFail("Orbital_BulkGoods");
            if (orbital != null && map != null)
            {
                int count = 0;
                foreach (StockGenerator gen in orbital.stockGenerators)
                {
                    if (gen.HandlesThingDef(ThingDefOf.Uranium))
                    {
                        count += gen.GenerateThings(map.Tile).Where(t => t.def == ThingDefOf.Uranium).Sum(t => t.stackCount);
                    }
                }
                bad += count > 0 ? 0 : 1;
                sb.AppendLine($"{(count > 0 ? "ok  " : "FAIL")} a bulk goods orbital trader now generates {count} uranium");
            }
            sb.AppendLine(bad == 0 && traders > 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void PulseMinigunShieldBreakProbe(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.PulseMinigunShieldBreak) || PulseMinigunShieldBreakUtility.Bullet == null)
            {
                sb.AppendLine("skipped: feature not applied or no pulse minigun (needs the Ratkin race mod)");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Map map = Find.AnyPlayerHomeMap;
            Pawn shooter = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed);
            Faction enemy = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && f.HostileTo(Faction.OfPlayer));
            ThingDef broadshield = DefDatabase<ThingDef>.GetNamedSilentFail("BroadshieldProjector");
            ThingDef plainBullet = DefDatabase<ThingDef>.GetNamedSilentFail("Bullet_Revolver");
            if (shooter == null || enemy == null || broadshield == null || plainBullet == null)
            {
                sb.AppendLine("skipped: no shooter, hostile faction, broadshield or revolver bullet");
                return;
            }
            float radius = broadshield.GetCompProperties<CompProperties_ProjectileInterceptor>().radius;
            bool Free(IntVec3 c) => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetFirstPawn(map) == null && c.GetEdifice(map) == null
                && GenRadial.RadialCellsAround(c, radius + 3f, true).All(x => x.InBounds(map) && x.Standable(map));
            if (!CellFinder.TryFindRandomCellNear(shooter.Position, map, 40, Free, out IntVec3 spot))
            {
                sb.AppendLine("skipped: no open spot for a broadshield");
                return;
            }

            // 보호막 밖에서 안으로 들어오는 탄 하나를 보호막에 직접 대어 본다.
            bool Shoot(ThingDef bulletDef, out Thing shield, out CompProjectileInterceptor comp, bool factionless = false)
            {
                shield = GenSpawn.Spawn(ThingMaker.MakeThing(broadshield), spot, map);
                if (!factionless)
                {
                    shield.SetFaction(enemy);
                }
                comp = shield.TryGetComp<CompProjectileInterceptor>();
                Traverse.Create(comp).Field("startedChargingTick").SetValue(-999999);
                IntVec3 from = spot + new IntVec3((int)radius + 2, 0, 0);
                Projectile bullet = (Projectile)GenSpawn.Spawn(ThingMaker.MakeThing(bulletDef), from, map);
                bullet.Launch(shooter, from.ToVector3Shifted(), new LocalTargetInfo(spot), new LocalTargetInfo(spot), ProjectileHitFlags.All);
                UnityEngine.Vector3 outside = spot.ToVector3Shifted() + new UnityEngine.Vector3(radius + 0.6f, 0f, 0f);
                UnityEngine.Vector3 inside = spot.ToVector3Shifted() + new UnityEngine.Vector3(radius - 0.6f, 0f, 0f);
                bool blocked = comp.CheckIntercept(bullet, outside, inside);
                if (!bullet.Destroyed)
                {
                    bullet.Destroy();
                }
                return blocked;
            }

            bool plainBlocked = Shoot(plainBullet, out Thing plainShield, out CompProjectileInterceptor plainComp);
            Check(plainBlocked && plainComp.Active, $"a revolver bullet is stopped and the low shield stays up (blocked {plainBlocked}, active {plainComp.Active})");
            if (!plainShield.Destroyed)
            {
                plainShield.Destroy();
            }
            bool pulseBlocked = Shoot(PulseMinigunShieldBreakUtility.Bullet, out Thing pulseShield, out CompProjectileInterceptor pulseComp);
            string disarmed = pulseComp.CompInspectStringExtra() ?? "";
            Check(pulseBlocked && !pulseComp.Active && !pulseShield.Destroyed, $"a pulse minigun round is stopped and disarms the low shield like an EMP (blocked {pulseBlocked}, active {pulseComp.Active}, projector still there {!pulseShield.Destroyed}): {disarmed.Replace("\n", " | ")}");
            if (!pulseShield.Destroyed)
            {
                pulseShield.Destroy();
            }

            // 저각 보호막 팩이 펼친 보호막은 세력이 없다. 원 안에 누가 있는지에 따라 깬다.
            string bystanders = "";
            void CheckAlone(bool ok, string text)
            {
                if (bystanders.Length > 0)
                {
                    sb.AppendLine($"info: skipped, pawns of the save stood inside the shield ({bystanders}): {text}");
                }
                else
                {
                    Check(ok, text);
                }
            }
            string Factionless(Pawn inside)
            {
                if (inside != null)
                {
                    GenSpawn.Spawn(inside, spot + IntVec3.North, map);
                }
                bool blocked = Shoot(PulseMinigunShieldBreakUtility.Bullet, out Thing shield, out CompProjectileInterceptor comp, factionless: true);
                // 세이브의 다른 폰(지나가던 정착민, 남아 있던 적 등)이 원 안에 들어와 있으면 결과가 달라지므로 따로 적는다.
                float radius = comp.Props.radius;
                bystanders = string.Join(", ", map.mapPawns.AllPawnsSpawned.Where(p => p != shooter && p != inside && p.Faction != null && p.Position.DistanceTo(spot) <= radius).Select(p => $"{p.LabelShort} ({(p.HostileTo(shooter) ? "hostile" : "friendly")})"));
                string result = $"blocked {blocked}, active {comp.Active}";
                if (!shield.Destroyed)
                {
                    shield.Destroy();
                }
                if (inside != null && !inside.Destroyed)
                {
                    inside.Destroy();
                }
                return result;
            }
            Pawn ally = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            string withAlly = Factionless(ally);
            CheckAlone(withAlly == "blocked True, active True", $"own pulse round through a pack shield with a colonist inside: stopped as vanilla, shield stays up ({withAlly})");
            string empty = Factionless(null);
            CheckAlone(empty == "blocked True, active True", $"own pulse round through an empty pack shield: shield stays up ({empty})");
            Pawn foe = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, enemy, forceGenerateNewPawn: true));
            string withFoe = Factionless(foe);
            CheckAlone(withFoe == "blocked True, active False", $"pulse round into a pack shield an enemy hides behind: disarmed ({withFoe})");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void PulseMinigun(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            ThingDef gun = DefDatabase<ThingDef>.GetNamedSilentFail("Y2_PulseMinigun");
            if (!ModsConfig.IsActive("Solaris.RatkinRaceMod"))
            {
                Check(gun == null, "no ratkin mod, no pulse minigun");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            ResearchProjectDef project = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("Y2_Research_BerserkRatProject");
            Check(gun != null && project != null, $"defs loaded: gun {gun != null}, research {project != null}");
            if (gun == null || project == null)
            {
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            Check(project.prerequisites != null && project.prerequisites.Any(p => p.defName == "RK_Research_AngryRatProject"), $"{project.LabelCap} follows the angry rat project, tab {project.tab?.defName}");
            RecipeDef recipe = DefDatabase<RecipeDef>.AllDefs.FirstOrDefault(r => r.ProducedThingDef == gun);
            Check(recipe != null && recipe.researchPrerequisite == project && recipe.AllRecipeUsers.Any(u => u.defName == "FabricationBench"), $"recipe {recipe?.defName} at the fabrication bench after {recipe?.researchPrerequisite?.defName}");

            ThingDef bulletDef = gun.Verbs[0].defaultProjectile;
            string gunTex = gun.graphic?.MatSingle?.mainTexture?.name;
            string bulletTex = bulletDef.graphic?.MatSingle?.mainTexture?.name;
            Check(gunTex == "PulseMinigun" && bulletTex == "PulseMinigunBullet", $"own textures loaded: gun {gunTex}, bullet {bulletTex}");
            ThingDef rifle = DefDatabase<ThingDef>.GetNamed("RK_PrototypePulseRifle");
            ThingDef minigun = DefDatabase<ThingDef>.GetNamed("Gun_Minigun");
            string Line(ThingDef d)
            {
                VerbProperties v = d.Verbs[0];
                ProjectileProperties p = v.defaultProjectile.projectile;
                float cycle = v.warmupTime + d.GetStatValueAbstract(StatDefOf.RangedWeapon_Cooldown) + (v.burstShotCount - 1) * v.ticksBetweenBurstShots / 60f;
                float dps = v.burstShotCount * p.GetDamageAmount(null) / cycle;
                return $"{d.defName}: {v.burstShotCount}x{p.GetDamageAmount(null)} AP {p.GetArmorPenetration(null):0.00}, cooldown {d.GetStatValueAbstract(StatDefOf.RangedWeapon_Cooldown)}, raw dps {dps:0.0}, accuracy medium {d.GetStatValueAbstract(StatDefOf.AccuracyMedium):0.00}";
            }
            sb.AppendLine("info: " + Line(rifle));
            sb.AppendLine("info: " + Line(minigun));
            sb.AppendLine("info: " + Line(gun));
            VerbProperties gv = gun.Verbs[0];
            Check(gv.defaultProjectile.projectile.GetArmorPenetration(null) >= 0.5f && gun.GetStatValueAbstract(StatDefOf.RangedWeapon_Cooldown) < 1f && gv.burstShotCount >= 25, "pierces like the pulse rifle, fires like the minigun, short cooldown");

            Pawn ratkin = Find.CurrentMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.def.defName.Contains("Ratkin") && p.equipment != null);
            if (ratkin == null)
            {
                sb.AppendLine("info: no ratkin colonist, equip check skipped");
            }
            else
            {
                ThingWithComps made = (ThingWithComps)ThingMaker.MakeThing(gun);
                bool can = EquipmentUtility.CanEquip(made, ratkin, out string reason);
                Check(can, $"{ratkin.LabelShort} ({ratkin.def.defName}) can equip it" + (can ? "" : ": " + reason));
                made.Destroy();
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 정착민마다 무기 상태와, 알아서 보조 무기를 찾지 않는 이유를 적는다.
        private static void WeaponAutoEquip(StringBuilder sb)
        {
            Map map = Find.CurrentMap;
            GameComponent_WeaponPair tracker = GameComponent_WeaponPair.Instance;
            List<Thing> weapons = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Where(t => t.Spawned).ToList();
            sb.AppendLine($"info: weapons lying on the map: {weapons.Count} (ranged {weapons.Count(w => w.def.IsRangedWeapon)}, melee {weapons.Count(w => w.def.IsMeleeWeapon)}), forbidden {weapons.Count(w => w.IsForbidden(Faction.OfPlayer))}");
            // 모드가 들 수 있게 만든 무기 분류 밖의 물건(목재, 맥주잔 등)은 알아서 들지 않는다.
            List<ThingDef> oddDefs = DefDatabase<ThingDef>.AllDefs.Where(d => d.equipmentType == EquipmentType.Primary && (d.IsRangedWeapon || d.IsMeleeWeapon) && !PolicyWeaponsUtility.InScope(d)).ToList();
            sb.AppendLine($"info: equippable things outside the weapon category: {oddDefs.Count}: {string.Join(", ", oddDefs.Take(15).Select(d => d.defName))}");
            int oddPickable = oddDefs.Count(d => WeaponPairUtility.AutoPickable(d));
            ThingDef revolver = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_Revolver");
            bool revolverPickable = revolver == null || WeaponPairUtility.AutoPickable(revolver);
            sb.AppendLine($"{(oddPickable == 0 && revolverPickable ? "ok  " : "FAIL")} auto equip skips them ({oddPickable} pickable) and still takes a revolver ({revolverPickable})");
            List<Thing> oddOnMap = weapons.Where(w => !PolicyWeaponsUtility.InScope(w.def)).ToList();
            sb.AppendLine($"info: of them lying on the map: {oddOnMap.Count}: {string.Join(", ", oddOnMap.Take(10).Select(w => w.LabelShort))}");
            foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
            {
                ThingWithComps primary = pawn.equipment?.Primary;
                string stowed = string.Join("/", pawn.inventory.innerContainer.Where(t => WeaponPairUtility.IsWeapon(t)).Select(t => t.LabelShort + (tracker.IsSidearmOf(pawn, t) ? "(sidearm)" : "")));
                List<string> why = new List<string>();
                if (primary == null) why.Add($"unarmed: allowed by policy and equippable - ranged {weapons.Count(w => w.def.IsRangedWeapon && !w.IsForbidden(pawn) && PolicyWeaponsUtility.AllowsPickup(pawn, w) && EquipmentUtility.CanEquip(w, pawn))}, melee {weapons.Count(w => w.def.IsMeleeWeapon && !w.IsForbidden(pawn) && PolicyWeaponsUtility.AllowsPickup(pawn, w) && EquipmentUtility.CanEquip(w, pawn))}");
                if (!tracker.AutoSidearmAllowed(pawn)) why.Add("auto sidearm stopped (dropped from gear tab)");
                if (pawn.WorkTagIsDisabled(WorkTags.Violent)) why.Add("incapable of violence");
                if (primary != null)
                {
                    bool wantRanged = !primary.def.IsRangedWeapon;
                    if (WeaponPairUtility.Stowed(pawn, wantRanged) != null) why.Add("already has the other kind");
                    if (wantRanged && pawn.WorkTagIsDisabled(WorkTags.Shooting)) why.Add("cannot shoot");
                    if (wantRanged && pawn.story != null && pawn.story.traits.HasTrait(TraitDefOf.Brawler)) why.Add("brawler");
                    List<Thing> kind = weapons.Where(w => w.def.IsRangedWeapon == wantRanged && WeaponPairUtility.IsWeapon(w) && !w.IsForbidden(pawn)).ToList();
                    int policyOk = kind.Count(w => PolicyWeaponsUtility.AllowsPickup(pawn, w));
                    int equipOk = kind.Count(w => EquipmentUtility.CanEquip(w, pawn, out string _, false));
                    int reach = kind.Count(w => pawn.CanReserveAndReach(w, Verse.AI.PathEndMode.ClosestTouch, pawn.NormalMaxDanger()));
                    why.Add($"{(wantRanged ? "ranged" : "melee")} candidates {kind.Count}: policy ok {policyOk}, can equip {equipOk}, reachable {reach}");
                }
                Verse.AI.Job job = WeaponPairUtility.AutoArmJob(pawn);
                if (job?.targetA.Thing != null && !PolicyWeaponsUtility.InScope(job.targetA.Thing.def))
                {
                    sb.AppendLine($"FAIL {pawn.LabelShort} goes to equip {job.targetA.Thing.LabelShort}, which is not in the weapon category");
                }
                sb.AppendLine($"info: {pawn.LabelShort} [{pawn.def.defName}] holds {primary?.LabelShort ?? "nothing"}; inventory weapons {(stowed.Length > 0 ? stowed : "none")}; policy {pawn.outfits?.CurrentApparelPolicy?.label}; job now: {job?.targetA.Thing?.LabelShort ?? "none"} | {string.Join("; ", why)}");
            }
        }

        // 모욕해서 부른 습격: 땅 위에서는 걸어 들어오고, 우주에서는 바닐라가 우주에서 쓸 수 있는 도착 방식을 고른다. 습격을 실제로 일으켜 걸린 시간을 잰다.
        private static void InsultRaid(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.InsultFaction))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            IncidentParms Walking(Map m, Faction f)
            {
                for (int i = 0; i < 200; i++)
                {
                    IncidentParms p = InsultFactionUtility.MakeRaidParms(m, f, out int _, out bool dropPod);
                    if (!dropPod)
                    {
                        return p;
                    }
                }
                return null;
            }

            Faction hostile = Find.FactionManager.AllFactionsVisible.Where(f => !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && !f.def.hidden && f.leader != null && f.def.humanlikeFaction)
                .OrderByDescending(f => f.def.techLevel).FirstOrDefault();
            if (hostile == null)
            {
                sb.AppendLine("skipped: no hostile faction");
                return;
            }

            Map ground = Find.Maps.FirstOrDefault(m => m.IsPlayerHome && !ShuttleTraderUtility.InSpace(m));
            if (ground != null)
            {
                Check(Walking(ground, hostile)?.raidArrivalMode == PawnsArrivalModeDefOf.EdgeWalkIn, $"ground map {ground}: raid walks in from the edge");
            }

            Map space = Find.Maps.FirstOrDefault(m => m.IsPlayerHome && ShuttleTraderUtility.InSpace(m));
            if (space == null)
            {
                sb.AppendLine("skipped space: no player map in space");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            IncidentParms parms = Walking(space, hostile);
            Check(parms != null && parms.raidArrivalMode == null, $"space map {space}: arrival mode left for vanilla to pick ({parms?.raidArrivalMode?.defName ?? "none"})");
            if (parms == null)
            {
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            float pointsBefore = parms.points;
            HashSet<Thing> thingsBefore = new HashSet<Thing>(space.listerThings.AllThings);
            // 바닐라는 위협 점수를 10000에서 자른다. 그보다 크면 누가 이 계산을 고쳤는지 남긴다.
            MethodInfo threatPoints = AccessTools.Method(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultThreatPointsNow));
            Patches threatPatches = Harmony.GetPatchInfo(threatPoints);
            string Owners(IEnumerable<Patch> list) => string.Join(", ", list.Select(pt => $"{pt.owner} ({pt.PatchMethod.DeclaringType?.FullName}.{pt.PatchMethod.Name})"));
            sb.AppendLine(threatPatches == null ? "info: threat points method has no Harmony patches"
                : $"info: threat points patches - prefix: {Owners(threatPatches.Prefixes)}; postfix: {Owners(threatPatches.Postfixes)}; transpiler: {Owners(threatPatches.Transpilers)}; finalizer: {Owners(threatPatches.Finalizers)}");
            HashSet<Pawn> before = new HashSet<Pawn>(space.mapPawns.AllPawnsSpawned);
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            bool fired = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
            long fireMs = watch.ElapsedMilliseconds;
            List<Pawn> raiders = space.mapPawns.AllPawnsSpawned.Where(p => !before.Contains(p) && p.Faction == hostile).ToList();
            sb.AppendLine($"info: raid by {hostile.Name} ({hostile.def.techLevel}), {pointsBefore:F0} -> {parms.points:F0} points (vanilla default now {StorytellerUtility.DefaultThreatPointsNow(space):F0}), arrival {parms.raidArrivalMode?.defName ?? "none"}, {raiders.Count} raiders on the map right away, fired in {fireMs} ms");
            Check(fired, "raid fired");
            Check(parms.raidArrivalMode != PawnsArrivalModeDefOf.EdgeWalkIn, $"space raid does not walk in: {parms.raidArrivalMode?.defName ?? "none"}");

            watch.Restart();
            int ticks = 600;
            for (int i = 0; i < ticks; i++)
            {
                Find.TickManager.DoSingleTick();
            }
            double tps = ticks / Math.Max(0.001, watch.Elapsed.TotalSeconds);
            List<Pawn> arrived = space.mapPawns.AllPawnsSpawned.Where(p => !before.Contains(p) && p.Faction == hostile).ToList();
            sb.AppendLine($"info: after {ticks} ticks ({watch.ElapsedMilliseconds} ms, {tps:F0} TPS) {arrived.Count} raiders on the map");
            sb.AppendLine($"info: firing took {fireMs} ms, the {ticks} ticks after it {watch.ElapsedMilliseconds} ms");

            // 습격이 가져온 것(아직 떨어지는 포드, 셔틀, 적)을 모두 지워 다음 검사가 같은 맵을 깨끗하게 쓰게 한다.
            foreach (Thing t in space.listerThings.AllThings.Where(t => !thingsBefore.Contains(t) && (t is Skyfaller || t is Pawn || t.Faction == hostile)).ToList())
            {
                if (!t.Destroyed)
                {
                    t.Destroy();
                }
            }
            foreach (Pawn p in space.mapPawns.AllPawns.Where(p => !before.Contains(p) && p.Faction == hostile).ToList())
            {
                if (!p.Destroyed)
                {
                    p.Destroy();
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 동맹 세력에게 상단·궤도 상선을 부르는 메뉴를 만들어, 줄어든 대기 시간 안팎에서 켜지고 꺼지는지, 마지막 요청 시각이 그대로인지 본다.
        private static void TraderRequestCooldownProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.OrbitalTraderFrequency))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            Map map = Find.AnyPlayerHomeMap;
            Pawn negotiator = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            Faction ally = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && f.PlayerRelationKind == FactionRelationKind.Ally && f.def.canRequestTraders
                && f.def.allowedArrivalTemperatureRange.ExpandedBy(-4f).Includes(map.mapTemperature.SeasonalTemp));
            if (ally == null || negotiator == null)
            {
                sb.AppendLine("skipped: no ally that can send traders");
                return;
            }
            int now = Find.TickManager.TicksGame;
            DiaOption Make(string method)
            {
                return (DiaOption)HarmonyLib.AccessTools.Method(typeof(FactionDialogMaker), method).Invoke(null, new object[] { map, ally, negotiator });
            }
            int savedCaravan = ally.lastTraderRequestTick;
            int savedOrbital = ally.lastOrbitalTraderRequestTick;
            try
            {
            ally.lastTraderRequestTick = now - 70000;
            bool caravanOpen = !Make("RequestTraderOption").disabled;
            ally.lastTraderRequestTick = now - 50000;
            DiaOption caravanWait = Make("RequestTraderOption");
            Check(caravanOpen && caravanWait.disabled && ally.lastTraderRequestTick == now - 50000, $"{ally.Name}: caravan can be called again after 1 day (1.2 days ago: open {caravanOpen}; 0.8 days ago: {caravanWait.disabledReason})");

            ally.lastOrbitalTraderRequestTick = now - 230000;
            bool orbitalOpen = !Make("RequestOrbitalTraderOption").disabled;
            ally.lastOrbitalTraderRequestTick = now - 200000;
            DiaOption orbitalWait = Make("RequestOrbitalTraderOption");
            Check(orbitalOpen && orbitalWait.disabled && ally.lastOrbitalTraderRequestTick == now - 200000, $"orbital trader can be called again after 3.75 days (3.8 days ago: open {orbitalOpen}; 3.3 days ago: {orbitalWait.disabledReason})");

            }
            finally
            {
                ally.lastTraderRequestTick = savedCaravan;
                ally.lastOrbitalTraderRequestTick = savedOrbital;
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 발진지 표시는 정한 날짜가 지나야 사라지고, 사라지면 그 타일에 중력선이 다시 내릴 수 있어야 한다.
        // 닻이 있어도 남는 정착민·엔진이 없으면 떠날 때 맵을 버리고 발진지 표시를 남기지 않는다. 같은 타일 이동과 정착민이 남는 맵은 그대로 둔다.
        private static void GravshipSitesProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                sb.AppendLine((ok ? "ok   " : "FAIL ") + text);
                if (!ok)
                {
                    bad++;
                }
            }

            Map home = Find.AnyPlayerHomeMap;
            if (!ModsConfig.OdysseyActive || home == null)
            {
                sb.AppendLine("skipped: no Odyssey or no home map");
                return;
            }
            bool found = TileFinder.TryFindPassableTileWithTraversalDistance(home.Tile, 3, 12, out PlanetTile tile,
                t => !Find.WorldObjects.AnyWorldObjectAt(t) && TileFinder.IsValidTileForNewSettlement(t, null, forGravship: true));
            if (!found)
            {
                sb.AppendLine("skipped: no free tile near home");
                return;
            }

            if (GravshipLaunchSiteUtility.Active)
            {
                int days = GravshipLaunchSiteUtility.Days;
                int now = Find.TickManager.TicksGame;
                WorldObject launch = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.GravshipLaunch);
                launch.Tile = tile;
                launch.SetFaction(Faction.OfPlayer);
                Find.WorldObjects.Add(launch);
                launch.creationGameTicks = now - days * GenDate.TicksPerDay + 1000;
                GravshipLaunchSiteUtility.Sweep();
                bool keptYoung = !launch.Destroyed && Find.WorldObjects.Contains(launch);
                bool blockedYoung = !TileFinder.IsValidTileForNewSettlement(tile, null, forGravship: true);
                launch.creationGameTicks = now - days * GenDate.TicksPerDay - 1;
                GravshipLaunchSiteUtility.Sweep();
                bool removedOld = !Find.WorldObjects.Contains(launch);
                bool openOld = TileFinder.IsValidTileForNewSettlement(tile, null, forGravship: true);
                Check(days > 0 ? keptYoung && blockedYoung && removedOld && openOld : removedOld && openOld,
                    $"launch marker at {tile} with {days} days: just under -> kept {keptYoung}, blocks landing {blockedYoung}; past -> removed {removedOld}, can land {openOld}");
                if (Find.WorldObjects.Contains(launch))
                {
                    Find.WorldObjects.Remove(launch);
                }
            }
            else
            {
                sb.AppendLine("skipped: launch site expiry not applied");
            }

            if (Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.AnchorDeparture))
            {
                WorldComponent_GravshipController controller = Find.GravshipController;
                Traverse t = Traverse.Create(controller);
                Map savedMap = t.Field("map").GetValue<Map>();
                bool savedAnchor = t.Field("mapHasGravAnchor").GetValue<bool>();
                PlanetTile savedTakeoff = t.Field("takeoffTile").GetValue<PlanetTile>();
                PlanetTile savedLanding = t.Field("landingTile").GetValue<PlanetTile>();
                PlanetTile Prepare(Map m, PlanetTile from, PlanetTile to)
                {
                    t.Field("map").SetValue(m);
                    t.Field("mapHasGravAnchor").SetValue(true);
                    t.Field("takeoffTile").SetValue(from);
                    t.Field("landingTile").SetValue(to);
                    return AnchorDepartureUtility.PrepareTakeoffEnd(controller);
                }

                Settlement outpost = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
                Map map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(250, 1, 250), null);
                GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.GravAnchor), map.Center, map);
                // 빈 타일에 내리면 바닐라가 붙이는 이름. 이 이름 그대로인 정착지만 버린다.
                outpost.Name = "GravshipLandingSite".Translate("Test ship").CapitalizeFirst();
                outpost.namedByPlayer = true;
                string landingName = outpost.Name;
                Check(!Prepare(map, tile, home.Tile).Valid, "unknown settlement with a landing-like name is kept");
                Find.World.GetComponent<WorldComponent_GravshipLaunchSites>().RegisterLanding(outpost);
                outpost.Name = "GravshipLandingSite".Translate("Another ship").CapitalizeFirst();
                Check(!Prepare(map, tile, home.Tile).Valid, "renamed site with same suffix is kept");
                outpost.Name = "붉은제육기사단";
                Check(!Prepare(map, tile, home.Tile).Valid && t.Field("mapHasGravAnchor").GetValue<bool>(), $"settlement renamed by the player ({outpost.Name}) is kept");
                outpost.Name = landingName;
                PlanetTile left = Prepare(map, tile, home.Tile);
                bool anchorCleared = !t.Field("mapHasGravAnchor").GetValue<bool>();
                Check(left == tile && anchorCleared, $"empty landing site ({landingName}) with an anchor, flying elsewhere: map is abandoned ({left == tile}, anchor flag cleared {anchorCleared})");
                Check(!Prepare(map, tile, tile).Valid && t.Field("mapHasGravAnchor").GetValue<bool>(), "moving within the same tile keeps the map");
                Check(!Prepare(home, home.Tile, tile).Valid, "home map (colonists and a grav engine stay) is kept");
                Find.WorldObjects.Remove(outpost);

                WorldObject launch = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.GravshipLaunch);
                launch.Tile = tile;
                launch.SetFaction(Faction.OfPlayer);
                Find.WorldObjects.Add(launch);
                AnchorDepartureUtility.RemoveLaunchMarker(tile);
                Check(!Find.WorldObjects.Contains(launch) && TileFinder.IsValidTileForNewSettlement(tile, null, forGravship: true), "no launch marker is left, the tile can be landed on right away");

                t.Field("map").SetValue(savedMap);
                t.Field("mapHasGravAnchor").SetValue(savedAnchor);
                t.Field("takeoffTile").SetValue(savedTakeoff);
                t.Field("landingTile").SetValue(savedLanding);
            }
            else
            {
                sb.AppendLine("skipped: anchor departure not applied");
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void TwoGravships(StringBuilder sb)
        {
            if (!EnemyGravshipUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Map map = Find.AnyPlayerHomeMap;
            if (map == null || !ShipLibrary.WaitForScan(60000))
            {
                sb.AppendLine("skipped: no home map or no ship designs");
                return;
            }

            int errorsBefore = TestRunner.TickErrors.Count;
            List<Building_GravEngine> engines = new List<Building_GravEngine>();
            foreach (float points in new[] { 2500f, 1500f })
            {
                if (EnemyGravshipUtility.TryPlan(map, points, out ShipDesign design, out IntVec3 root))
                {
                    Building_GravEngine placed = EnemyGravshipUtility.Place(map, design, root, Faction.OfPlayer);
                    if (placed != null)
                    {
                        engines.Add(placed);
                    }
                }
            }
            if (engines.Count < 2)
            {
                sb.AppendLine($"skipped: only {engines.Count} ship(s) fit on the map ({EnemyGravshipUtility.lastReport})");
                return;
            }
            MultiGravshipUtility.Relink(map);
            for (int i = 0; i < 5; i++)
            {
                Find.TickManager.DoSingleTick();
            }

            int total = map.listerThings.ThingsOfDef(ThingDefOf.GravEngine).Count;
            sb.AppendLine($"info: {total} grav engines on the map, two placed {engines[0].Position.DistanceTo(engines[1].Position):F0} cells apart");
            foreach (Building_GravEngine engine in engines)
            {
                HashSet<IntVec3> own = engine.AllConnectedSubstructure;
                List<Thing> linked = engine.GetComp<CompAffectedByFacilities>().LinkedFacilitiesListForReading;
                int strangers = linked.Count(f => !own.Contains(f.Position) && engines.Any(e => e != engine && e.AllConnectedSubstructure.Contains(f.Position)));
                List<CompGravshipFacility> aboard = own.SelectMany(c => c.GetThingList(map)).Distinct().Select(t => t.TryGetComp<CompGravshipFacility>()).Where(c => c != null).ToList();
                bool Powered(CompGravshipFacility c) => c.parent.TryGetComp<CompPowerTrader>()?.PowerOn ?? true;
                bool Supported(CompGravshipFacility c) => c.parent.Position.InHorDistOf(engine.Position, c.Props.maxDistance)
                    && (c.Props.onlyRequiresLooseConnection ? engine.LooselyConnectedToGravEngine(c.parent) : engine.OnValidSubstructure(c.parent));
                bool CapReached(CompGravshipFacility c) => linked.Count(l => l.def == c.parent.def) >= c.parent.def.GetCompProperties<CompProperties_Facility>().maxSimultaneous;
                int supported = aboard.Count(c => Powered(c) && Supported(c) && (linked.Contains(c.parent) || (c.CanLink() && !CapReached(c))));
                int active = aboard.Count(c => c.CanBeActive);
                foreach (CompGravshipFacility c in aboard.Where(c => !c.CanBeActive || !linked.Contains(c.parent)))
                {
                    sb.AppendLine($"info: {c.parent.def.defName} at {c.parent.Position}: active {c.CanBeActive}, powered {Powered(c)}, supported {Supported(c)}, linked {linked.Contains(c.parent)}, can link {c.CanLink()}, in vanilla link range {CompAffectedByFacilities.CanPotentiallyLinkTo_Static(c.parent, engine.def, engine.Position, engine.Rotation, map)}, same kind linked {linked.Count(l => l.def == c.parent.def)} of {c.parent.def.GetCompProperties<CompProperties_Facility>().maxSimultaneous}");
                }
                int unlinked = aboard.Count(c => !linked.Contains(c.parent) && c.CanLink());
                Check(strangers == 0, $"engine at {engine.Position}: {linked.Count} linked facilities, {strangers} of them stand on the other ship");
                Check(active == supported, $"engine at {engine.Position}: {aboard.Count} gravship facilities aboard, {supported} on supported substructure, {active} active, {unlinked} not linked");
                sb.AppendLine($"info: engine at {engine.Position} supports {engine.ValidSubstructure.Count} of {own.Count} cells (stat {engine.GetStatValue(StatDefOf.SubstructureSupport):F0})");
            }

            Building_GravEngine found = GravshipUtility.GetPlayerGravEngine_NewTemp(map);
            Check(found != null && found.Faction == Faction.OfPlayer, $"player engine lookup returns a player engine: {found?.Position.ToString() ?? "none"}");
            Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            Building_GravEngine last = map.listerThings.ThingsOfDef(ThingDefOf.GravEngine).OfType<Building_GravEngine>().Last(e => e.Faction == Faction.OfPlayer);
            if (pawn != null)
            {
                last.pawnsToBoard = new HashSet<Pawn> { pawn };
                Find.TickManager.DoSingleTick();
                Check(MultiGravshipUtility.EngineFor(map.listerThings.ThingsOfDef(ThingDefOf.GravEngine), pawn) == last, "boarding follows the engine that listed the colonist");
                Check(GravshipUtility.GetPlayerGravEngine_NewTemp(map) == last, "player engine lookup prefers the engine that is boarding");
                last.pawnsToBoard = null;
            }

            Faction hostile = GravshipRaider();
            if (hostile != null)
            {
                Building_GravEngine taken = engines[1];
                taken.SetFaction(hostile);
                Find.TickManager.DoSingleTick();
                Check(GravshipUtility.GetPlayerGravEngine_NewTemp(map) != taken, "an engine held by a hostile faction is not the player's engine");
                taken.SetFaction(Faction.OfPlayer);
            }

            // 한 배에 엔진을 하나 더 올려 한 척으로 합쳐지는지 본다.
            Building_GravEngine first = engines[0];
            HashSet<IntVec3> deck = first.AllConnectedSubstructure;
            IntVec3 spot = deck.FirstOrDefault(c => c.DistanceTo(first.Position) > 4f && CellRect.CenteredOn(c, 1).Cells.All(x => deck.Contains(x) && x.GetEdifice(map) == null && x.GetFirstItem(map) == null));
            if (spot.IsValid && spot != default(IntVec3))
            {
                float alone = first.GetStatValue(StatDefOf.SubstructureSupport);
                float rangeAlone = first.GetStatValue(StatDefOf.GravshipRange);
                float apartBefore = engines[1].GetStatValue(StatDefOf.SubstructureSupport);
                int componentsAlone = first.GravshipComponents.Count;
                Building_GravEngine second = (Building_GravEngine)GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.GravEngine), spot, map);
                second.SetFaction(Faction.OfPlayer);
                MultiGravshipUtility.Relink(map);
                Find.TickManager.DoSingleTick();
                float a = first.GetStatValue(StatDefOf.SubstructureSupport);
                float b = second.GetStatValue(StatDefOf.SubstructureSupport);
                List<Thing> linkedA = first.GetComp<CompAffectedByFacilities>().LinkedFacilitiesListForReading;
                List<Thing> linkedB = second.GetComp<CompAffectedByFacilities>().LinkedFacilitiesListForReading;
                Check(Mathf.Approximately(a, b) && Mathf.Approximately(a, alone + 500f), $"two engines on one ship: support {alone:F0} alone -> {a:F0} and {b:F0}");
                Check(!linkedA.Any(f => linkedB.Contains(f)), $"no facility is linked to both engines ({linkedA.Count} + {linkedB.Count})");
                Check(first.GravshipComponents.Count == second.GravshipComponents.Count && first.GravshipComponents.Count >= componentsAlone,
                    $"both engines see the same {first.GravshipComponents.Count} ship components (one engine alone saw {componentsAlone})");
                Check(Mathf.Approximately(first.GetStatValue(StatDefOf.GravshipRange), second.GetStatValue(StatDefOf.GravshipRange)) && first.GetStatValue(StatDefOf.GravshipRange) >= rangeAlone,
                    $"launch range {rangeAlone:F0} alone -> {first.GetStatValue(StatDefOf.GravshipRange):F0} and {second.GetStatValue(StatDefOf.GravshipRange):F0}");
                Check(Mathf.Approximately(first.TotalFuel, second.TotalFuel) && first.ValidSubstructure.Count == second.ValidSubstructure.Count,
                    $"fuel {first.TotalFuel:F0}/{second.TotalFuel:F0}, valid substructure {first.ValidSubstructure.Count}/{second.ValidSubstructure.Count} of {deck.Count}");
                Building_GravEngine apart = engines[1];
                Check(!EngineGroupUtility.SameShip(first, apart) && Mathf.Approximately(apart.GetStatValue(StatDefOf.SubstructureSupport), apartBefore), $"the separate ship keeps its own support: {apartBefore:F0} -> {apart.GetStatValue(StatDefOf.SubstructureSupport):F0}");
            }
            else
            {
                sb.AppendLine("info: no free 3x3 spot aboard for a second engine, engine group check skipped");
            }

            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            Check(errors.Count == 0, $"errors: {errors.Count}" + (errors.Count > 0 ? " - " + string.Join(" | ", errors.Take(4).Select(e => e.Split('\n')[0])) : ""));
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void WeaponPair(StringBuilder sb)
        {
            if (!WeaponPairUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Map map = Find.AnyPlayerHomeMap;
            Pawn pawn = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && !p.Drafted && !p.WorkTagIsDisabled(WorkTags.Violent)
                && WeaponPairUtility.Stowed(p, true) == null && WeaponPairUtility.Stowed(p, false) == null
                && GameComponent_WeaponPair.Instance.AutoSidearmAllowed(p) && WeaponPairUtility.ModeOf(p) == WeaponPairMode.Auto);
            ThingDef rifleDef = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle");
            ThingDef swordDef = DefDatabase<ThingDef>.GetNamedSilentFail("MeleeWeapon_LongSword");
            if (pawn == null || rifleDef == null || swordDef == null)
            {
                sb.AppendLine("skipped: no free colonist or test weapons");
                return;
            }

            // 세이브의 의류 정책이 시험용 무기를 막지 않게 모두 허용하는 정책을 잠시 준다.
            ApparelPolicy savedPolicy = pawn.outfits?.CurrentApparelPolicy;
            ApparelPolicy openPolicy = PolicyWeaponsUtility.Active ? Current.Game.outfitDatabase.MakeNewOutfit() : null;
            if (openPolicy != null)
            {
                pawn.outfits.CurrentApparelPolicy = openPolicy;
            }

            int errorsBefore = TestRunner.TickErrors.Count;
            TestRunner.ticking = true;
            ThingWithComps original = pawn.equipment.Primary;
            if (original != null)
            {
                pawn.equipment.Remove(original);
            }

            ThingWithComps rifle = (ThingWithComps)ThingMaker.MakeThing(rifleDef);
            ThingWithComps sword = (ThingWithComps)ThingMaker.MakeThing(swordDef, ThingDefOf.Steel);
            ThingWithComps cargo = (ThingWithComps)ThingMaker.MakeThing(rifleDef);
            pawn.equipment.AddEquipment(sword);
            pawn.inventory.innerContainer.TryAdd(cargo, false);

            Thing spare = GenSpawn.Spawn(ThingMaker.MakeThing(rifleDef), pawn.Position, map);
            spare.SetForbidden(false, false);
            bool canShoot = !pawn.WorkTagIsDisabled(WorkTags.Shooting) && !pawn.story.traits.HasTrait(TraitDefOf.Brawler);
            GameComponent_WeaponPair.Instance.SearchSidearmNow(pawn);
            Job fetch = WeaponPairUtility.AutoArmJob(pawn);
            sb.AppendLine($"info: {pawn.LabelShort} repairing weapons {ApparelRepairUtility.IsRepairingWeapons(pawn)}, auto allowed {GameComponent_WeaponPair.Instance.AutoSidearmAllowed(pawn)}, search due {GameComponent_WeaponPair.Instance.SidearmSearchDue(pawn, Find.TickManager.TicksGame)}, mode {WeaponPairUtility.ModeOf(pawn)}, mental {pawn.InMentalState}, manipulation {pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)}, lodger {pawn.IsQuestLodger()}");
            Check(canShoot ? fetch != null && fetch.def == JobDefOf.Equip && fetch.targetA.Thing.def.IsRangedWeapon : fetch == null,
                $"holding only a sword: {(canShoot ? "goes to equip a ranged weapon" : "cannot shoot, fetches nothing")} ({fetch?.targetA.Thing?.LabelShort ?? "no job"})");
            Check(WeaponPairUtility.AutoArmJob(pawn) == null, "does not search again right away");
            GameComponent_WeaponPair.Instance.StopAutoSidearm(pawn);
            bool stopped = !GameComponent_WeaponPair.Instance.AutoSidearmAllowed(pawn);
            GameComponent_WeaponPair.Instance.MarkSidearm(pawn, spare);
            Check(stopped && GameComponent_WeaponPair.Instance.AutoSidearmAllowed(pawn), "dropping the sidearm by hand stops the search, stowing one by hand resumes it");

            // 맨손에 소지품의 근접 무기만 있을 때: 근접 무기를 꺼내 들고, 총을 찾으러 간다.
            ThingWithComps held = pawn.equipment.Primary;
            pawn.equipment.TryTransferEquipmentToContainer(held, pawn.inventory.innerContainer);
            GameComponent_WeaponPair.Instance.MarkSidearm(pawn, held);
            GameComponent_WeaponPair.Instance.SearchSidearmNow(pawn);
            Job arm = WeaponPairUtility.AutoArmJob(pawn);
            Check(pawn.equipment.Primary == held && (canShoot ? arm != null && arm.targetA.Thing.def.IsRangedWeapon : arm == null),
                $"unarmed with a stowed sword: draws {pawn.equipment.Primary?.LabelShort ?? "nothing"}, then fetches {arm?.targetA.Thing?.LabelShort ?? "nothing"}");
            // 꺼내 들 때 걸린 바꿔 들기 대기 시간을 지워, 뒤의 바꿔 들기 검사에 영향을 주지 않게 한다.
            ((Dictionary<int, int>)HarmonyLib.AccessTools.Field(typeof(GameComponent_WeaponPair), "lastSwapTick").GetValue(GameComponent_WeaponPair.Instance)).Clear();
            spare.Destroy();

            TraitDef nimble = DefDatabase<TraitDef>.GetNamedSilentFail("Nimble");
            if (nimble != null)
            {
                Trait broken = new Trait(nimble, 2);
                Check(TraitDegreeFix.Fix(broken) && broken.Degree == nimble.degreeDatas[0].degree && !TraitDegreeFix.Fix(new Trait(nimble, nimble.degreeDatas[0].degree)),
                    "a trait with an undefined degree falls back to the first defined degree");
            }
            Check(!WeaponPairUtility.DrawRanged(pawn, null) && pawn.equipment.Primary == sword && pawn.inventory.innerContainer.Contains(cargo),
                $"a rifle carried as cargo is not drawn: in hand {pawn.equipment.Primary?.def.defName}");
            pawn.inventory.innerContainer.Remove(cargo);
            cargo.Destroy();
            pawn.equipment.Remove(sword);
            pawn.equipment.AddEquipment(rifle);
            pawn.equipment.MakeRoomFor(sword);
            pawn.equipment.AddEquipment(sword);
            Check(pawn.equipment.Primary == sword && pawn.inventory.innerContainer.Contains(rifle) && !rifle.Spawned,
                $"{pawn.LabelShort} equips a sword while holding a rifle: in hand {pawn.equipment.Primary?.def.defName}, rifle stowed {pawn.inventory.innerContainer.Contains(rifle)}, dropped on the ground {rifle.Spawned}");

            void Wait()
            {
                for (int i = 0; i < 35; i++)
                {
                    Find.TickManager.DoSingleTick();
                }
            }

            pawn.jobs.StopAll();
            Check(WeaponPairUtility.DrawRanged(pawn, null) && pawn.equipment.Primary == rifle && pawn.inventory.innerContainer.Contains(sword), "no enemy adjacent: draws the rifle, sword stowed");
            Check(!WeaponPairUtility.DrawMelee(pawn) && pawn.equipment.Primary == rifle, "no second switch within the cooldown");
            List<Thing> shownEquipment = WeaponPairUtility.EquipmentForGearTab(pawn.equipment);
            List<Thing> shownInventory = WeaponPairUtility.InventoryForGearTab(pawn.inventory);
            Check(shownEquipment.Contains(rifle) && shownEquipment.Contains(sword) && !shownInventory.Contains(sword),
                "gear tab lists the stowed sword under equipment, not inventory");
            Check(HarmonyLib.Harmony.GetPatchInfo(HarmonyLib.AccessTools.Method(typeof(ITab_Pawn_Gear), "FillTab"))?.Transpilers.Any(x => x.owner.Contains("uudong")) == true,
                "gear tab patch applied");
            Wait();

            pawn.inventory.UnloadEverything = true;
            Thing unload = pawn.inventory.FirstUnloadableThing.Thing;
            pawn.inventory.UnloadEverything = false;
            Check(unload != sword, $"the stowed sword is not offered for unloading (offered: {unload?.def.defName ?? "nothing"})");

            Faction hostile = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction);
            IntVec3 beside = GenAdj.CellsAdjacent8Way(pawn).FirstOrDefault(c => c.InBounds(map) && c.Standable(map) && c.GetFirstPawn(map) == null);
            if (hostile != null && beside.IsValid && pawn.Spawned)
            {
                Pawn enemy = PawnGenerator.GeneratePawn(hostile.RandomPawnKind(), hostile);
                GenSpawn.Spawn(enemy, beside, map);
                pawn.stances.CancelBusyStanceHard();
                string meleeState = $"enemy {enemy.kindDef?.defName} spawned {enemy.Spawned} dead {enemy.Dead} at {enemy.PositionHeld}, pawn at {pawn.Position} downed {pawn.Downed} busy {pawn.stances.FullBodyBusy} stance {pawn.stances.curStance?.GetType().Name} canMelee {pawn.kindDef.canMeleeAttack}";
                // 자세를 풀자마자 대기 작업이 먼저 공격해 버리는 경우가 있다. 그때는 이미 근접 공격 후딜 중이다.
                bool autoAttacked = pawn.stances.curStance is Stance_Cooldown cooldown && cooldown.verb != null && cooldown.verb.IsMeleeAttack;
                bool attacked = pawn.meleeVerbs.TryMeleeAttack(enemy) || autoAttacked;
                meleeState += $", after: busy {pawn.stances.FullBodyBusy} stance {pawn.stances.curStance?.GetType().Name} verb {pawn.meleeVerbs.TryGetMeleeVerb(enemy)?.ToString() ?? "none"}";
                if (attacked || !enemy.Downed)
                {
                    Check(attacked && pawn.equipment.Primary == sword && pawn.inventory.innerContainer.Contains(rifle), $"melee attack on an adjacent enemy: attacked {attacked}, in hand {pawn.equipment.Primary?.def.defName}; {meleeState}");
                }
                else
                {
                    sb.AppendLine("info: the test enemy arrived downed, melee attack check skipped");
                }
                enemy.stances?.stunner?.StunFor(600, null, false, false);
                Wait();
                if (enemy.Spawned && !enemy.Downed && !enemy.Position.AdjacentTo8Way(pawn.Position))
                {
                    enemy.Position = beside;
                    enemy.Notify_Teleported();
                }
                pawn.stances.CancelBusyStanceHard();
                pawn.TryGetAttackVerb(enemy);
                if (enemy.Spawned && !enemy.Downed)
                {
                    Check(pawn.equipment.Primary == sword, $"enemy still adjacent: keeps the sword (in hand {pawn.equipment.Primary?.def.defName})");
                }
                else
                {
                    sb.AppendLine($"info: the test enemy went down (dead {enemy.Dead}, downed {enemy.Downed}), adjacent-enemy check skipped");
                }
                if (!enemy.Destroyed)
                {
                    enemy.Destroy();
                }
                pawn.stances.CancelBusyStanceHard();
                Verb verb = pawn.TryGetAttackVerb(null);
                Check(pawn.equipment.Primary == rifle && verb != null && !verb.IsMeleeAttack, $"enemy gone: back to the rifle (in hand {pawn.equipment.Primary?.def.defName})");
            }
            else
            {
                sb.AppendLine("info: no hostile faction or free cell beside the colonist, combat check skipped");
            }

            Wait();
            pawn.stances.CancelBusyStanceHard();
            WeaponPairUtility.SetMode(pawn, WeaponPairMode.Melee);
            Check(pawn.equipment.Primary == sword && !WeaponPairUtility.DrawRanged(pawn, null) && pawn.equipment.Primary == sword, "locked to melee: holds the sword and does not draw the rifle");
            WeaponPairUtility.SetMode(pawn, WeaponPairMode.Ranged);
            Check(pawn.equipment.Primary == rifle && !WeaponPairUtility.DrawMelee(pawn) && pawn.equipment.Primary == rifle, "locked to ranged: holds the rifle and does not draw the sword");
            List<Gizmo> gizmos = WeaponPairUtility.Gizmos(pawn).ToList();
            Check(gizmos.Count == 1, $"lock button shown: {(gizmos.Count == 1 ? ((Command)gizmos[0]).defaultLabel : "none")}");
            if (gizmos.Count == 1 && gizmos[0] is Command_WeaponPair merged)
            {
                Command_WeaponPair another = new Command_WeaponPair { pawns = new List<Pawn> { map.mapPawns.FreeColonistsSpawned.First(p => p != pawn) } };
                bool groups = merged.GroupsWith(another);
                merged.MergeWith(another);
                Check(groups && merged.pawns.Count == 2, $"buttons of two colonists merge into one ({merged.pawns.Count} colonists, label {merged.Label})");
            }
            WeaponPairUtility.SetMode(pawn, WeaponPairMode.Auto);

            if (pawn.equipment.Primary != null)
            {
                pawn.equipment.Remove(pawn.equipment.Primary);
            }
            pawn.inventory.innerContainer.Remove(rifle);
            pawn.inventory.innerContainer.Remove(sword);
            if (!rifle.Destroyed)
            {
                rifle.Destroy();
            }
            if (!sword.Destroyed)
            {
                sword.Destroy();
            }
            if (original != null)
            {
                pawn.equipment.AddEquipment(original);
            }

            TestRunner.ticking = false;
            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            Check(errors.Count == 0, $"errors: {errors.Count}" + (errors.Count > 0 ? " - " + string.Join(" | ", errors.Take(4).Select(e => e.Split('\n')[0])) : ""));
            if (openPolicy != null)
            {
                pawn.outfits.CurrentApparelPolicy = savedPolicy;
                Current.Game.outfitDatabase.TryDelete(openPolicy);
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void DragonbornGenes(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.DragonianGenes))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            foreach (string defName in new[] { "Dragonian_Dragonborn", "Dragonian_Dragonborn_Black" })
            {
                GeneDef def = DefDatabase<GeneDef>.GetNamedSilentFail(defName);
                if (def == null)
                {
                    sb.AppendLine($"info: {defName} not loaded");
                    continue;
                }
                bool free = def.exclusionTags.NullOrEmpty();
                List<Pawn> carriers = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive.Where(p => p.genes != null && p.genes.GenesListForReading.Any(g => g.def == def)).ToList();
                List<string> suppressed = carriers.SelectMany(p => p.genes.GenesListForReading.Where(g => g.overriddenByGene != null && g.overriddenByGene.def != g.def && (g.def == def || g.overriddenByGene.def == def))
                    .Select(g => $"{p.LabelShort}: {g.def.defName} by {g.overriddenByGene.def.defName}")).ToList();
                bool ok = free && suppressed.Count == 0;
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {defName}: exclusion tags {(free ? "none" : string.Join(",", def.exclusionTags))}, {carriers.Count} carriers, suppressions involving it: {suppressed.Count}{(suppressed.Count > 0 ? " - " + string.Join(" | ", suppressed.Take(5)) : "")}");
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void RatkinShield(StringBuilder sb)
        {
            Type filter = AccessTools.TypeByName("NewRatkin.CompGripTypeFilter");
            if (filter == null || !Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.RatkinShieldAnyWeapon))
            {
                sb.AppendLine("skipped: NewRatkinPlus not loaded or feature not applied");
                return;
            }

            MethodInfo allowed = AccessTools.Method(filter, "TryIsWeaponAllowed");
            List<ThingDef> shields = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.comps != null && d.comps.Any(c => c.compClass != null && filter.IsAssignableFrom(c.compClass))).ToList();
            List<ThingDef> weapons = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.IsWeapon && d.equipmentType == EquipmentType.Primary).ToList();
            int refused = 0;
            foreach (ThingDef shieldDef in shields)
            {
                ThingWithComps shield = (ThingWithComps)ThingMaker.MakeThing(shieldDef, shieldDef.MadeFromStuff ? GenStuff.DefaultStuffFor(shieldDef) : null);
                ThingComp comp = shield.AllComps.First(c => filter.IsInstanceOfType(c));
                foreach (ThingDef weapon in weapons)
                {
                    if (!(bool)allowed.Invoke(comp, new object[] { weapon, null }))
                    {
                        refused++;
                    }
                }
                shield.Destroy();
            }

            bool ok = shields.Count > 0 && refused == 0;
            sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {shields.Count} grip-limited apparel ({string.Join(", ", shields.Take(6).Select(d => d.defName))}) x {weapons.Count} weapons: {refused} refused");
            sb.AppendLine(ok ? "PASS" : "FAIL: 1");
        }

        private static void RepairBillCount(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.BenchApparelRepair))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            // 세이브에 실제로 수선 중인 재봉대가 있으면 그 옷으로 확인한다.
            foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
            {
                foreach (ThingDef benchDef in ApparelRepairUtility.BenchDefs)
                {
                    foreach (Thing bench in map.listerThings.ThingsOfDef(benchDef))
                    {
                        CompApparelRepair comp = bench.TryGetComp<CompApparelRepair>();
                        if (comp == null || comp.State == ApparelRepairState.Idle || !(bench is IBillGiver giver))
                        {
                            continue;
                        }

                        foreach (Apparel apparel in comp.Repairing.ToList())
                        {
                            RecipeDef recipe = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.products != null && r.products.Count == 1 && r.products[0].thingDef == apparel.def && r.specialProducts == null);
                            if (recipe == null)
                            {
                                continue;
                            }

                            Bill_Production bill = new Bill_Production(recipe) { includeEquipped = true, includeTainted = true, hpRange = FloatRange.ZeroToOne, qualityRange = QualityRange.All };
                            bill.billStack = giver.BillStack;
                            int counted = recipe.WorkerCounter.CountProducts(bill);
                            List<Thing> list = Traverse.Create(comp).Field("repairing").GetValue<List<Thing>>();
                            int index = list.IndexOf(apparel);
                            list.RemoveAt(index);
                            int without = recipe.WorkerCounter.CountProducts(bill);
                            list.Insert(index, apparel);
                            bool ok = counted == without + 1;
                            sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {apparel.def.defName} being repaired for {comp.User?.LabelShort} at {bench.def.defName}: a bill that counts worn apparel sees {counted} (would see {without} if the repaired one were left out)");
                            sb.AppendLine(ok ? "PASS" : "FAIL: 1");
                            return;
                        }
                    }
                }
            }

            foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
            {
                foreach (ThingDef benchDef in ApparelRepairUtility.BenchDefs)
                {
                    foreach (Thing bench in map.listerThings.ThingsOfDef(benchDef))
                    {
                        CompApparelRepair comp = bench.TryGetComp<CompApparelRepair>();
                        if (comp == null || comp.State != ApparelRepairState.Idle || !(bench is IBillGiver giver))
                        {
                            continue;
                        }

                        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
                        {
                            foreach (Apparel apparel in pawn.apparel.WornApparel.ToList())
                            {
                                RecipeDef recipe = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.products != null && r.products.Count == 1 && r.products[0].thingDef == apparel.def && r.specialProducts == null);
                                if (recipe == null)
                                {
                                    continue;
                                }

                                Bill_Production bill = new Bill_Production(recipe) { includeEquipped = true, includeTainted = true, hpRange = FloatRange.ZeroToOne, qualityRange = QualityRange.All };
                                bill.billStack = giver.BillStack;
                                int worn = recipe.WorkerCounter.CountProducts(bill);
                                Traverse fields = Traverse.Create(comp);
                                pawn.apparel.Remove(apparel);
                                comp.GetDirectlyHeldThings().TryAdd(apparel, false);
                                fields.Field("state").SetValue(ApparelRepairState.Working);
                                fields.Field("user").SetValue(pawn);
                                fields.Field("repairing").GetValue<List<Thing>>().Add(apparel);
                                int repairing = recipe.WorkerCounter.CountProducts(bill);
                                fields.Field("repairing").GetValue<List<Thing>>().Remove(apparel);
                                fields.Field("user").SetValue(null);
                                fields.Field("state").SetValue(ApparelRepairState.Idle);
                                comp.GetDirectlyHeldThings().Remove(apparel);
                                pawn.apparel.Wear(apparel, false);
                                bool ok = worn > 0 && repairing == worn;
                                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} bill counting worn {apparel.def.defName}: {worn} while {pawn.LabelShort} wears it, {repairing} while it is in {bench.def.defName} for repair");
                                sb.AppendLine(ok ? "PASS" : "FAIL: 1");
                                return;
                            }
                        }
                    }
                }
            }

            sb.AppendLine("skipped: no idle repair bench with a colonist wearing craftable apparel");
        }

        private static void LitterDecay(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.LitterDecay))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Map map = Find.AnyPlayerHomeMap;
            MethodInfo tryDeteriorate = AccessTools.Method(typeof(SteadyEnvironmentEffects), "TryDoDeteriorate");
            Check(map != null && tryDeteriorate != null, "home map and vanilla deterioration method exist");
            if (map == null || tryDeteriorate == null)
            {
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            List<Thing> spawned = new List<Thing>();
            Thing Place(string defName, QualityCategory quality, bool forbidden)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
                if (def == null || !CellFinder.TryFindRandomCellNear(map.Center, map, 60,
                    c => c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null && map.haulDestinationManager.SlotGroupAt(c) == null, out IntVec3 cell))
                {
                    return null;
                }
                Thing thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                thing.TryGetComp<CompQuality>()?.SetQuality(quality, null);
                thing = GenSpawn.Spawn(thing, cell, map);
                thing.SetForbidden(forbidden, false);
                spawned.Add(thing);
                return thing;
            }
            void Visit(Thing thing, float days)
            {
                int visits = Mathf.CeilToInt(days * LitterDecayUtility.VisitsPerDay);
                for (int i = 0; i < visits && !thing.Destroyed; i++)
                {
                    tryDeteriorate.Invoke(map.steadyEnvironmentEffects, new object[] { thing, thing.Position.Roofed(map), false, thing.Position.GetTerrain(map) });
                }
            }

            int days = LitterDecayUtility.Days;
            Thing rifle = Place("Gun_BoltActionRifle", QualityCategory.Normal, true);
            Thing parka = Place("Apparel_Parka", QualityCategory.Normal, true);
            Thing allowed = Place("Gun_BoltActionRifle", QualityCategory.Normal, false);
            Thing masterwork = Place("Gun_BoltActionRifle", QualityCategory.Masterwork, true);
            Thing dropped = Place("Gun_BoltActionRifle", QualityCategory.Normal, true);
            if (rifle == null || parka == null || allowed == null || masterwork == null || dropped == null)
            {
                Check(false, "test gear placed outside storage");
            }
            else
            {
                Check(spawned.All(x => !x.IsInAnyStorage()), "test gear placed outside storage");
                float rate = SteadyEnvironmentEffects.FinalDeteriorationRate(rifle);
                Check(LitterDecayUtility.IsLitter(rifle) && Mathf.Approximately(rate, (float)rifle.MaxHitPoints / days),
                    $"forbidden rifle outside storage counts as abandoned: {rate:F1} hit points a day of {rifle.MaxHitPoints} (roofed: {rifle.Position.Roofed(map)})");
                string inspect = rifle.GetInspectStringLowPriority();
                Check(!inspect.NullOrEmpty() && inspect.Contains("Yuudong2.LitterDecay.Reason".Translate()), $"inspect line: {inspect}");

                Visit(rifle, days * 0.5f);
                float left = rifle.Destroyed ? 0f : (float)rifle.HitPoints / rifle.MaxHitPoints;
                Check(left > 0.35f && left < 0.65f, $"rifle after {days * 0.5f:F1} days: {left:P0} hit points left");
                Visit(rifle, days * 0.75f);
                Check(rifle.Destroyed, $"rifle is gone within {days * 1.25f:F2} days");

                Check(LitterDecayUtility.IsLitter(parka), "forbidden parka outside storage counts as abandoned");
                Visit(parka, days * 1.25f);
                Check(parka.Destroyed, $"parka is gone within {days * 1.25f:F2} days");

                Check(!LitterDecayUtility.IsLitter(allowed), "allowed rifle is not abandoned");
                if (Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.EquipmentDurability))
                {
                    Visit(allowed, days * 2f);
                    Check(!allowed.Destroyed && allowed.HitPoints == allowed.MaxHitPoints, "allowed rifle keeps its hit points");
                }

                Check(!LitterDecayUtility.IsLitter(masterwork), "forbidden masterwork rifle is spared");

                Pawn colonist = map.mapPawns.FreeColonists.FirstOrDefault(p => p.mindState != null && p.mindState.droppedWeapon == null);
                if (colonist != null)
                {
                    Check(LitterDecayUtility.IsLitter(dropped), "forbidden rifle nobody owns counts as abandoned");
                    colonist.mindState.droppedWeapon = dropped;
                    Check(!LitterDecayUtility.IsLitter(dropped), "weapon dropped by a downed colonist is spared");
                    colonist.mindState.droppedWeapon = null;
                }
                else
                {
                    sb.AppendLine("no colonist without a remembered weapon: dropped weapon check skipped");
                }

                dropped.SetForbidden(true, false);
                ISlotGroupParent storage = map.haulDestinationManager.AllGroupsListForReading.Select(g => g.parent).FirstOrDefault(p => p.AllSlotCells().Any(c => c.GetFirstItem(map) == null && c.Standable(map)));
                if (storage != null)
                {
                    IntVec3 slot = storage.AllSlotCells().First(c => c.GetFirstItem(map) == null && c.Standable(map));
                    dropped.Position = slot;
                    Check(dropped.IsInAnyStorage() && !LitterDecayUtility.IsLitter(dropped), "forbidden rifle inside storage is not abandoned");
                }
                else
                {
                    sb.AppendLine("no free storage cell: storage check skipped");
                }
            }

            foreach (Thing thing in spawned)
            {
                if (!thing.Destroyed)
                {
                    thing.Destroy();
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 임시 저장 구역과 소총 다섯 자루를 놓고, 정착민 한 명에게 운반을 시켜 게임 틱으로 끝까지 돌려 본다.
        private static void MultiHaul(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.MultiHaul))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Check(MultiHaulDefOf.Yuudong2_HaulBatch != null && MultiHaulDefOf.Yuudong2_UnloadHauled != null, "job defs exist");
            ThingDef rifleDef = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle");
            Map map = Find.AnyPlayerHomeMap;
            Pawn pawn = map?.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed && !p.Drafted && p.Awake() && !p.InMentalState && MultiHaulUtility.CanBatch(p)
                && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && p.health.capacities.CapableOf(PawnCapacityDefOf.Moving))
                .OrderByDescending(p => MultiHaulUtility.FreeMass(p)).FirstOrDefault();
            if (rifleDef == null || pawn == null)
            {
                sb.AppendLine("skipped run: no rifle def or no free colonist");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            const int Rifles = 5;
            bool Free(IntVec3 c)
            {
                return c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null && map.zoneManager.ZoneAt(c) == null
                    && map.haulDestinationManager.SlotGroupAt(c) == null && c.GetEdifice(map) == null;
            }
            bool GoodCorner(IntVec3 c)
            {
                Room room = c.GetRoom(map);
                if (room == null || !pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
                {
                    return false;
                }
                foreach (IntVec3 cell in new CellRect(c.x, c.z, Rifles, 4))
                {
                    if (!Free(cell) || cell.GetRoom(map) != room)
                    {
                        return false;
                    }
                }
                return true;
            }
            if (!CellFinder.TryFindRandomCellNear(pawn.Position, map, 40, GoodCorner, out IntVec3 corner))
            {
                sb.AppendLine("skipped run: no free 5x4 area near the colonist");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            int errorsBefore = TestRunner.TickErrors.Count;
            Zone_Stockpile zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(zone);
            zone.settings.filter.SetDisallowAll();
            zone.settings.filter.SetAllow(ThingCategoryDefOf.Weapons, true);
            zone.settings.Priority = StoragePriority.Critical;
            for (int i = 0; i < Rifles; i++)
            {
                zone.AddCell(new IntVec3(corner.x + i, 0, corner.z));
            }

            List<Pawn> held = HoldOthers(map, pawn);
            List<Thing> rifles = new List<Thing>();
            for (int i = 0; i < Rifles; i++)
            {
                Thing rifle = ThingMaker.MakeThing(rifleDef);
                rifle.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, null);
                rifles.Add(GenSpawn.Spawn(rifle, new IntVec3(corner.x + i, 0, corner.z + 3), map));
                rifle.SetForbidden(false, false);
            }

            float free = MultiHaulUtility.FreeMass(pawn);
            float rifleMass = rifles[0].GetStatValue(StatDefOf.Mass);
            int expectedExtras = Mathf.Min(Rifles - 1, Mathf.FloorToInt(free / rifleMass));
            sb.AppendLine($"{pawn.LabelShort}: free carry mass {free:F1} kg of {MassUtility.Capacity(pawn):F1}, rifle {rifleMass:F1} kg, expecting {expectedExtras} in the inventory plus 1 in hand");

            pawn.jobs.StopAll();
            pawn.Position = new IntVec3(corner.x, 0, corner.z + 2);
            pawn.Notify_Teleported();
            Job job = HaulAIUtility.HaulToStorageJob(pawn, rifles[0], false);
            Check(job != null && job.def == MultiHaulDefOf.Yuudong2_HaulBatch, $"haul job is the batch job: {job?.def?.defName ?? "none"}");
            if (job != null)
            {
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
                int peak = 0, ticks = 0, tripTicks = -1;
                bool unloadSeen = false;
                bool AllStored() => rifles.All(r => r.Spawned && zone.ContainsCell(r.Position));
                for (; ticks < 3000 && !AllStored(); ticks++)
                {
                    Find.TickManager.DoSingleTick();
                    peak = Mathf.Max(peak, rifles.Count(r => pawn.inventory.innerContainer.Contains(r)));
                    unloadSeen |= pawn.CurJobDef == MultiHaulDefOf.Yuudong2_UnloadHauled;
                    if (tripTicks < 0 && rifles.Any(r => r.Spawned && zone.ContainsCell(r.Position)))
                    {
                        tripTicks = ticks;
                    }
                }
                Check(peak == expectedExtras, $"rifles in the inventory at once: {peak} (expected {expectedExtras})");
                Check(AllStored(), $"all {Rifles} rifles stored after {ticks} ticks (first one after {tripTicks}): {rifles.Count(r => r.Spawned && zone.ContainsCell(r.Position))} in the stockpile");
                Check(expectedExtras == 0 || unloadSeen, "unload job ran after the trip");
                foreach (Thing r in rifles.Where(r => !(r.Spawned && zone.ContainsCell(r.Position))))
                {
                    sb.AppendLine($"info: not stored: {r} spawned {r.Spawned} destroyed {r.Destroyed} at {r.PositionHeld} holder {r.ParentHolder} forbidden {(r.Spawned ? r.IsForbidden(pawn) : false)} hp {r.HitPoints}/{r.MaxHitPoints} reserved by {(r.Spawned ? map.reservationManager.FirstRespectedReserver(r, pawn)?.LabelShort : null) ?? "nobody"} haulable {(r.Spawned && map.listerHaulables.ThingsPotentiallyNeedingHauling().Contains(r))}, corner {corner}, pawn at {pawn.Position} doing {pawn.CurJobDef?.defName}, same room as pawn start {(r.Spawned && r.GetRoom() == new IntVec3(corner.x, 0, corner.z + 2).GetRoom(map))}, zone cells free {zone.Cells.Count(c => c.GetFirstItem(map) == null)}");
                }
                Check(!rifles.Any(r => pawn.inventory.innerContainer.Contains(r)) && !pawn.inventory.UnloadEverything, "nothing left in the inventory");
            }

            foreach (Thing rifle in rifles)
            {
                if (pawn.inventory.innerContainer.Contains(rifle))
                {
                    pawn.inventory.innerContainer.Remove(rifle);
                }
                if (!rifle.Destroyed)
                {
                    rifle.Destroy();
                }
            }
            zone.Delete();
            ReleaseOthers(held);

            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            foreach (IGrouping<string, string> group in errors.GroupBy(m => m.Split('\n')[0]).Take(10))
            {
                sb.AppendLine($"error x{group.Count()}: {group.Key}");
            }
            bad += errors.Count;
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 수송 포드 하나와 서로 다른 물건 네 더미를 놓고, 정착민 한 명에게 적재를 시켜 게임 틱으로 끝까지 돌려 본다.
        // 작업대 재료 내려놓기: 바닐라가 고르는 첫 칸에 아이템을 받지 않는 선반을 두면, 바닐라는 그 칸을 같은 틱 안에서 끝없이 다시 골라 스택 오버플로로 죽는다.
        private static void IngredientPlace(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.IngredientPlaceFix))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Map map = Find.AnyPlayerHomeMap;
            Pawn pawn = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.carryTracker.CarriedThing == null);
            ThingDef shelfDef = DefDatabase<ThingDef>.GetNamedSilentFail("ShelfSmall");
            if (pawn == null || shelfDef?.building == null)
            {
                sb.AppendLine("skipped: no free colonist or no small shelf");
                return;
            }

            bool Free(IntVec3 c)
            {
                foreach (IntVec3 cell in CellRect.CenteredOn(c, 3))
                {
                    if (!cell.InBounds(map) || !cell.Standable(map) || cell.Fogged(map) || cell.GetFirstItem(map) != null || cell.GetEdifice(map) != null || map.thingGrid.ThingsListAt(cell).Any(t => t is Pawn))
                    {
                        return false;
                    }
                }
                return true;
            }
            if (!CellFinder.TryFindRandomCellNear(pawn.Position, map, 60, Free, out IntVec3 center))
            {
                sb.AppendLine("skipped: no free 7x7 area");
                return;
            }

            // 가운데 벽은 재료 칸 고르기의 기준점일 뿐이다. 바닐라가 처음 고를 칸(벽 다음으로 가까운 칸)에 선반을 둔다.
            Thing wall = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), center, map);
            IntVec3 blocked = Enumerable.Range(1, 8).Select(i => center + GenRadial.RadialPattern[i]).First();
            int oldMax = shelfDef.building.maxItemsInCell;
            Thing shelf = GenSpawn.Spawn(ThingMaker.MakeThing(shelfDef, GenStuff.DefaultStuffFor(shelfDef)), blocked, map);
            shelfDef.building.maxItemsInCell = 0;
            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            steel.stackCount = 50;
            int before = IngredientPlaceFixUtility.Interventions;
            try
            {
                pawn.jobs.StopAll();
                Check(pawn.carryTracker.TryStartCarry(steel), "colonist carries 50 steel");
                JobDef def = new JobDef { defName = "Yuudong2Test_IngredientPlace", driverClass = typeof(JobDriver_IngredientPlaceTest), reportString = "placing." };
                pawn.jobs.StartJob(JobMaker.MakeJob(def, wall, steel), JobCondition.InterruptForced, keepCarryingThingOverride: true);
                Check(IngredientPlaceFixUtility.Interventions > before, $"vanilla picked the shelf cell again and the fix chose another cell ({IngredientPlaceFixUtility.Interventions - before} time(s))");
                Check(pawn.carryTracker.CarriedThing == null, $"colonist no longer carries the steel: {pawn.carryTracker.CarriedThing?.LabelCap ?? "nothing"}");
                Check(steel.Spawned && steel.Position != blocked && steel.Position.InHorDistOf(center, 3f), $"steel placed next to the wall: {(steel.Spawned ? steel.Position.ToString() : "not spawned")} (shelf at {blocked})");
            }
            finally
            {
                shelfDef.building.maxItemsInCell = oldMax;
                if (pawn.carryTracker.CarriedThing == steel)
                {
                    pawn.carryTracker.innerContainer.Remove(steel);
                }
                pawn.jobs.StopAll();
                foreach (Thing t in new[] { steel, shelf, wall })
                {
                    if (!t.Destroyed)
                    {
                        t.Destroy();
                    }
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 품질별 내구도: 보통은 그대로, 단계마다 정한 비율로 늘고 준다. 새 물건은 품질이 정해진 뒤에도 가득 차 있고, 상한 정도는 비율로 지켜진다.
        private static void QualityDurability(StringBuilder sb)
        {
            if (!QualityDurabilityUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            int step = QualityDurabilityUtility.EffectiveStep;
            sb.AppendLine($"info: {step}% per step: " + string.Join(", ", ((QualityCategory[])Enum.GetValues(typeof(QualityCategory))).Select(q => $"{q} x{QualityDurabilityUtility.Factor(q, step):0.##}")));
            Check(Mathf.Approximately(QualityDurabilityUtility.Factor(QualityCategory.Normal, step), 1f), "normal quality keeps vanilla durability");

            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_Revolver") ?? ThingDefOf.MeleeWeapon_Knife;
            float MaxNow(Thing th) => th.GetStatValue(StatDefOf.MaxHitPoints);
            Thing Make(QualityCategory q)
            {
                Thing th = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
                th.TryGetComp<CompQuality>().SetQuality(q, ArtGenerationContext.Colony);
                return th;
            }
            Thing normal = Make(QualityCategory.Normal);
            Thing legendary = Make(QualityCategory.Legendary);
            Thing awful = Make(QualityCategory.Awful);
            float baseMax = MaxNow(normal);
            sb.AppendLine($"info: max hit points parts: {string.Join(", ", StatDefOf.MaxHitPoints.parts?.Select(pt => pt.GetType().Name) ?? Enumerable.Empty<string>())}; worker {StatDefOf.MaxHitPoints.Worker.GetType().Name}, immutable {StatDefOf.MaxHitPoints.immutable}");
            sb.AppendLine("info: legendary explanation: " + StatDefOf.MaxHitPoints.Worker.GetExplanationFull(StatRequest.For(legendary), ToStringNumberSense.Absolute, MaxNow(legendary)).Replace("\n", " | "));
            Check(Mathf.Abs(MaxNow(legendary) - Mathf.Round(baseMax * QualityDurabilityUtility.Factor(QualityCategory.Legendary, step))) <= 1f && Mathf.Abs(MaxNow(awful) - Mathf.Round(baseMax * QualityDurabilityUtility.Factor(QualityCategory.Awful, step))) <= 1f,
                $"{def.label} max hit points: awful {MaxNow(awful)}, normal {baseMax}, legendary {MaxNow(legendary)}");
            Check(normal.HitPoints == Mathf.RoundToInt(baseMax) && Math.Abs(legendary.HitPoints - MaxNow(legendary)) <= 1 && Math.Abs(awful.HitPoints - MaxNow(awful)) <= 1,
                $"new items start full once quality is set: awful {awful.HitPoints}, normal {normal.HitPoints}, legendary {legendary.HitPoints}");

            legendary.HitPoints = Mathf.RoundToInt(MaxNow(legendary) / 2f);
            legendary.TryGetComp<CompQuality>().SetQuality(QualityCategory.Good, ArtGenerationContext.Colony);
            Check(Math.Abs(legendary.HitPoints - MaxNow(legendary) / 2f) <= 1f, $"half-worn item stays half worn when its quality changes: {legendary.HitPoints}/{MaxNow(legendary)}");
            QualityDurabilityUtility.Rescale(legendary, QualityDurabilityUtility.Factor(QualityCategory.Good, step), 1f);
            Check(Math.Abs(legendary.HitPoints - baseMax / 2f) <= 1f, $"turning the factor back to 1 keeps the share: {legendary.HitPoints}/{baseMax}");

            int applied = Traverse.Create(Current.Game.GetComponent<GameComponent_QualityDurability>()).Field("appliedStep").GetValue<int>();
            Check(applied == step, $"save remembers the step its hit points are scaled to: {applied}");
            List<Thing> onMaps = Find.Maps.SelectMany(m => m.listerThings.AllThings).Where(th => th.def.useHitPoints && th.TryGetQuality(out QualityCategory _)).ToList();
            int over = onMaps.Count(th => th.HitPoints > MaxNow(th) + 1);
            int fullLegendary = onMaps.Count(th => th.TryGetQuality(out QualityCategory q) && q == QualityCategory.Legendary && th.HitPoints >= MaxNow(th) - 1);
            Check(over == 0, $"quality items on the maps: {onMaps.Count}, above max {over}, full legendary {fullLegendary}"
                + (over == 0 ? "" : ": " + string.Join(", ", onMaps.Where(th => th.HitPoints > MaxNow(th) + 1).Take(5).Select(th => $"{th.LabelShort} {th.HitPoints}/{MaxNow(th)}"))));
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 수술 재료 제작: 누를 때마다 지시서가 늘지 않고, 하나만 만들어 목표만 올린다.
        private static void SurgeryCraftingProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Map map = Find.AnyPlayerHomeMap;
            List<ThingDef> items = Yuudong2Mod.SurgeryManager.SurgeryPlanner.InstallRecipes.Select(r => Yuudong2Mod.SurgeryManager.SurgeryPlanner.MainItem(r)).Where(d => d != null).Distinct().ToList();
            int BillsFor(ThingDef d) => map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Where(g => g.BillStack != null)
                .Sum(g => g.BillStack.Bills.Count(b => b.recipe.products != null && b.recipe.products.Any(p => p.thingDef == d)));
            bool Makeable(ThingDef d) => Yuudong2Mod.SurgeryManager.SurgeryCrafting.RecipesMaking(d).Any(r => r.AvailableNow
                && map.listerBuildings.allBuildingsColonist.Any(b => b is IBillGiver g && g.BillStack != null && b.def.AllRecipes.Contains(r)));
            ThingDef item = items.FirstOrDefault(d => BillsFor(d) == 0 && Makeable(d));
            if (map == null || item == null)
            {
                sb.AppendLine($"skipped: no part without a bill that a bench here can make ({items.Count} part kinds)");
                return;
            }

            int have = Yuudong2Mod.SurgeryManager.SurgeryPlanner.CountOnMap(map, item);
            var first = Yuudong2Mod.SurgeryManager.SurgeryCrafting.Order(map, item, have + 2);
            Check(first.outcome == Yuudong2Mod.SurgeryManager.SurgeryCrafting.Outcome.Created && first.bill != null, $"{item.label}: first click adds a bill at {first.bench?.LabelCap}: {first.outcome}, {first.bill?.repeatMode?.defName} {first.bill?.targetCount}");
            var again = Yuudong2Mod.SurgeryManager.SurgeryCrafting.Order(map, item, have + 2);
            Check(again.outcome == Yuudong2Mod.SurgeryManager.SurgeryCrafting.Outcome.AlreadyEnough && again.bill == first.bill, $"second click with the same need reuses it: {again.outcome}");
            var more = Yuudong2Mod.SurgeryManager.SurgeryCrafting.Order(map, item, have + 3);
            Check(more.bill == first.bill && (more.outcome == Yuudong2Mod.SurgeryManager.SurgeryCrafting.Outcome.Raised || first.bill.repeatMode != BillRepeatModeDefOf.TargetCount) && (first.bill.repeatMode != BillRepeatModeDefOf.TargetCount || first.bill.targetCount == have + 3),
                $"bigger need raises the same bill: {more.outcome}, target {first.bill?.targetCount}");
            Check(BillsFor(item) == 1, $"bills for {item.label} on the map: {BillsFor(item)}");
            first.bill?.billStack?.Delete(first.bill);

            // 강화 부품(고급 생체공학 척추)은 일반 부품(생체공학 척추)을 재료로 쓰므로, 재료 칸이 일반 부품도 센다.
            ThingDef advanced = DefDatabase<ThingDef>.GetNamedSilentFail("AdvancedBionicSpine");
            ThingDef basic = DefDatabase<ThingDef>.GetNamedSilentFail("BionicSpine");
            if (advanced != null && basic != null)
            {
                var parts = Yuudong2Mod.SurgeryManager.SurgeryCrafting.PartIngredients(advanced, 2);
                Check(parts.Any(p => p.Key == basic && p.Value == 2), $"advanced bionic spine x2 needs: {string.Join(", ", parts.Select(p => p.Key.defName + " x" + p.Value))}");
                int haveAdvanced = Yuudong2Mod.SurgeryManager.SurgeryPlanner.CountOnMap(map, advanced);
                int haveBasic = Yuudong2Mod.SurgeryManager.SurgeryPlanner.CountOnMap(map, basic);
                var need = Yuudong2Mod.SurgeryManager.SurgeryCrafting.WithPartIngredients(map, new Dictionary<ThingDef, int> { { advanced, haveAdvanced + 2 } });
                Check(need.TryGetValue(basic, out int nb) && nb == 2, $"materials bar with 2 missing advanced spines (have {haveAdvanced}, basic {haveBasic}) also asks for basic spines: {nb}");
                var none = Yuudong2Mod.SurgeryManager.SurgeryCrafting.WithPartIngredients(map, new Dictionary<ThingDef, int> { { advanced, haveAdvanced } });
                Check(!none.ContainsKey(basic), "no basic spines asked when no advanced spine is missing");
                Check(Yuudong2Mod.SurgeryManager.SurgeryCrafting.PartIngredients(basic, 1).Count == 0, "basic spine needs no other part (plasteel and components are not chased)");
            }
            else
            {
                sb.AppendLine("skipped part chain: no advanced bionic spine mod");
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 우주 퀘스트: 우주 정착지에서 수락, 보상 드롭 포드, 걸어오던 사람은 수송 포드로.
        private static void SpaceQuestsProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Check(Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.SpaceQuests), "feature applied");
            Map map = Find.Maps.FirstOrDefault(m => m.IsPlayerHome && SpaceQuestUtility.InSpace(m));
            sb.AppendLine("home maps: " + string.Join(", ", Find.Maps.Where(m => m.IsPlayerHome).Select(m => $"{m} {m.Tile.LayerDef?.defName}")));
            if (map == null)
            {
                sb.AppendLine("skipped: no space home");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            // 지금 떠 있는 퀘스트들.
            foreach (Quest q in Find.QuestManager.QuestsListForReading.Where(q => q.State == QuestState.NotYetAccepted))
            {
                AcceptanceReport report = QuestUtility.CanAcceptQuest(q);
                bool layerOk = q.PartsListForReading.OfType<QuestPart_RequirementsToAcceptPlanetLayer>().All(p => p.CanAccept().Accepted);
                Check(layerOk, $"offered '{q.name}' ({q.root?.defName}, inSpace={q.root?.everAcceptableInSpace}): accept={report.Accepted} {report.Reason}");
            }

            QuestScriptDef root = DefDatabase<QuestScriptDef>.AllDefsListForReading.FirstOrDefault(d => d.IsRootRandomSelected && !d.everAcceptableInSpace && !d.autoAccept && d.layerWhitelist.NullOrEmpty());
            Check(root != null, $"test quest script: {root?.defName}");
            if (root == null)
            {
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            Check(root.IsParentSuitableForQuest(map.Parent), $"{root.defName} counts the space home as a suitable map");
            Check(root.TryFindNewSuitableMapParentForRetarget() != null, "retarget finds a map");

            Quest quest = Quest.MakeRaw();
            quest.root = root;
            quest.name = "Yuudong2 space quest test";
            RimWorld.QuestGen.QuestGen_Misc.AcceptanceRequirementNotSpace(quest);
            quest.AddPart(new QuestPart_RequirementsToAcceptPlanetLayer { canBeSpace = false, mapParent = map.Parent });
            Check(QuestUtility.CanAcceptQuest(quest).Accepted, $"not-in-space quest can be accepted in space: {QuestUtility.CanAcceptQuest(quest).Reason}");

            // 보상: 원래 맵이 없는(지상에서 받고 떠난) 드롭 포드도 우주 정착지로 온다.
            QuestPart_DropPods drop = new QuestPart_DropPods { inSignal = "Yuudong2Test.Drop", sendStandardLetter = false };
            drop.thingDefs.Add(new ThingDefCountClass(ThingDefOf.Silver, 77));
            quest.AddPart(drop);
            int podsBefore = map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).Count + map.listerThings.AllThings.Count(t => t is Skyfaller);
            drop.Notify_QuestSignalReceived(new Signal("Yuudong2Test.Drop"));
            int podsAfter = map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).Count + map.listerThings.AllThings.Count(t => t is Skyfaller);
            Check(drop.mapParent == map.Parent && podsAfter > podsBefore, $"reward pod with no map left goes to {drop.mapParent?.Label}: pods {podsBefore} -> {podsAfter}");

            // 도착: 걸어오는 피난민도 수송 포드로.
            Faction faction = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && f.def.humanlikeFaction && !f.HostileTo(Faction.OfPlayer));
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, faction, forceGenerateNewPawn: true));
            QuestPart_PawnsArrive arrive = new QuestPart_PawnsArrive { inSignal = "Yuudong2Test.Arrive", arrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn, sendStandardLetter = false };
            arrive.pawns.Add(pawn);
            quest.AddPart(arrive);
            arrive.Notify_QuestSignalReceived(new Signal("Yuudong2Test.Arrive"));
            Check(arrive.arrivalMode != null && !arrive.arrivalMode.walkIn, $"walking arrival switched to {arrive.arrivalMode?.defName}");
            Check(!pawn.Spawned && pawn.SpawnedOrAnyParentSpawned && pawn.MapHeld == map, $"pawn comes in a pod: spawned={pawn.Spawned}, holder={pawn.ParentHolder?.GetType().Name}, map={pawn.MapHeld}");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 중력선 착륙: 우주 맵에서 지면과 맞닿기만 해도 연결된 것으로 본다.
        // 작업 지시서 도구: 함께 셀 물건 세기·저장·복제, 모두 복사·붙여넣기, 다시 시작 개수 표시, 고르면 지시서 탭 열기.
        private static void BillToolsProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.BillTools))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            Check(Find.World.GetComponent<ImprovedWorkbenches.ExtendedBillDataStorage>() != null, "old Better Workbench world component still loads (stub)");
            ThingDef spotDef = DefDatabase<ThingDef>.GetNamed("CraftingSpot");
            List<IntVec3> free = map.AllCells.Where(c => c.Standable(map) && c.GetThingList(map).Count == 0 && c.GetTerrain(map) != TerrainDefOf.Space).OrderBy(c => (c - map.Center).LengthHorizontalSquared).Take(40).ToList();
            List<Thing> made = new List<Thing>();
            Building_WorkTable Spot(IntVec3 at)
            {
                Thing spot = ThingMaker.MakeThing(spotDef);
                spot.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(spot, at, map);
                made.Add(spot);
                return (Building_WorkTable)spot;
            }

            try
            {
                Building_WorkTable a = Spot(free[0]), b = Spot(free.First(c => c.DistanceTo(free[0]) > 3f));
                RecipeDef recipe = spotDef.AllRecipes.First(r => r.AvailableNow && r.specialProducts == null && r.products?.Count == 1);
                Bill_Production bill = (Bill_Production)recipe.MakeNewBill();
                bill.repeatMode = BillRepeatModeDefOf.TargetCount;
                bill.targetCount = 500;
                a.billStack.AddBill(bill);
                // 바닐라처럼 자원은 창고에 있는 것만 센다. 세이브마다 재고가 달라서 지금 창고에 있는 자원 하나를 고른다.
                ThingDef other = map.resourceCounter.AllCountedAmounts.Where(kv => kv.Value > 0 && kv.Key != recipe.products[0].thingDef).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() ?? ThingDefOf.Plasteel;
                int before = recipe.WorkerCounter.CountProducts(bill);
                ThingFilter filter = new ThingFilter();
                filter.SetAllow(other, true);
                BillToolsUtility.SetAlsoCount(bill, filter);
                int plasteel = map.resourceCounter.GetCount(other);
                Thing pile = ThingMaker.MakeThing(other);
                pile.stackCount = 37;
                GenSpawn.Spawn(pile, free.Last(), map);
                made.Add(pile);
                int after = recipe.WorkerCounter.CountProducts(bill);
                Check(plasteel > 0 && after - before == plasteel, $"also count adds the stored {other.defName}: {recipe.products[0].thingDef.defName} {before} → {after} ({plasteel} in storage; 37 more on the floor do not count, like vanilla)");
                string saved = Scribe.saver.DebugOutputFor(bill);
                Check(saved.Contains("productFilter") && saved.Contains(other.defName), "also count is saved inside the bill (productFilter)");
                Bill_Production clone = (Bill_Production)bill.Clone();
                Check(BillToolsUtility.AlsoCount(clone)?.Allows(other) == true && BillToolsUtility.AlsoCount(clone) != filter, "cloning a bill copies its also-count filter");
                bill.pauseWhenSatisfied = true;
                bill.unpauseWhenYouHave = 7;
                Check(bill.RepeatInfoText.StartsWith("(7) "), $"pausing target shows the restart count: {bill.RepeatInfoText}");

                Bill_Production second = (Bill_Production)recipe.MakeNewBill();
                a.billStack.AddBill(second);
                BillToolsUtility.CopyAll(a);
                a.billStack.Delete(second);
                int pasted = BillToolsUtility.PasteAll(b);
                Check(pasted == 2 && b.billStack.Count == 2 && BillToolsUtility.AlsoCount((Bill_Production)b.billStack.Bills[0])?.Allows(other) == true, $"copy all then paste all: pasted {pasted}, B has {b.billStack.Count}, settings kept even after deleting the original");

                Find.Selector.ClearSelection();
                MainTabWindow_Inspect inspect = (MainTabWindow_Inspect)MainButtonDefOf.Inspect.TabWindow;
                inspect.OpenTabType = null;
                Find.Selector.Select(b, playSound: false);
                Check(inspect.OpenTabType == typeof(ITab_Bills), $"selecting a workbench opens the bills tab: {inspect.OpenTabType?.Name}");
                Find.Selector.ClearSelection();
            }
            finally
            {
                foreach (Thing thing in made)
                {
                    if (!thing.Destroyed)
                    {
                        thing.Destroy();
                    }
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 재료 한 번에 가져오기: 제작 자리 하나와 양쪽에 강철·나무 더미를 놓고 새 정착민에게 작업대 일을 시킨다.
        // 두 재료가 동시에 소지품에 들어 있다가 작업대 옆에 둘 다 놓여야 한다. 중간에 일이 끊기면 소지품 비우기가 켜져야 한다.
        private static void IngredientBatchProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.IngredientBatch))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            ThingDef spotDef = DefDatabase<ThingDef>.GetNamed("CraftingSpot");
            IntVec3 center = IntVec3.Invalid;
            foreach (IntVec3 cell in map.AllCells.OrderBy(x => (x - map.Center).LengthHorizontalSquared))
            {
                if (GenRadial.RadialCellsAround(cell, 7f, true).All(x => x.InBounds(map) && x.Standable(map) && x.GetThingList(map).Count == 0 && x.GetTerrain(map) != TerrainDefOf.Space && x.GetRoom(map) == cell.GetRoom(map)))
                {
                    center = cell;
                    break;
                }
            }

            if (!center.IsValid)
            {
                sb.AppendLine("skipped: no free 7-cell area");
                return;
            }

            List<Thing> made = new List<Thing>();
            T Make<T>(ThingDef def, IntVec3 at, int count = 1, ThingDef stuff = null) where T : Thing
            {
                Thing thing = ThingMaker.MakeThing(def, stuff);
                thing.stackCount = count;
                GenSpawn.Spawn(thing, at, map);
                made.Add(thing);
                return (T)thing;
            }

            int errorsBefore = TestRunner.TickErrors.Count, warningsBefore = TestRunner.TickWarnings.Count;
            Building_WorkTable spot = Make<Building_WorkTable>(spotDef, center);
            spot.SetFaction(Faction.OfPlayer);
            Pawn pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(pawn, center + new IntVec3(0, 0, 2), map);
            made.Add(pawn);
            try
            {
                Job MakeJob(out Thing steel, out Thing wood)
                {
                    steel = Make<Thing>(ThingDefOf.Steel, center + new IntVec3(5, 0, 0), 20);
                    wood = Make<Thing>(ThingDefOf.WoodLog, center + new IntVec3(-5, 0, 1), 20);
                    Bill bill = spotDef.AllRecipes.First(r => r.AvailableNow).MakeNewBill();
                    spot.billStack.AddBill(bill);
                    Job job = JobMaker.MakeJob(JobDefOf.DoBill, spot);
                    job.targetQueueB = new List<LocalTargetInfo> { steel, wood };
                    job.countQueue = new List<int> { 15, 20 };
                    job.haulMode = HaulMode.ToCellNonStorage;
                    job.bill = bill;
                    return job;
                }

                // 작업대에서 바닐라가 소지품의 재료를 같은 틱에 손으로 옮기므로 든 것까지 센다.
                int Gathered() => pawn.inventory.innerContainer.Concat(new[] { pawn.carryTracker.CarriedThing }).Where(t => t != null && (t.def == ThingDefOf.Steel || t.def == ThingDefOf.WoodLog)).Select(t => t.def).Distinct().Count();

                // 1. 끝까지: 둘 다 소지품에 담았다가 작업대 옆에 놓는다.
                Job first = MakeJob(out Thing steel1, out Thing wood1);
                pawn.jobs.StartJob(first, JobCondition.InterruptForced);
                int most = 0, ticks = 0;
                for (; ticks < 3000 && pawn.CurJob == first && (first.placedThings?.Count ?? 0) < 2; ticks++)
                {
                    Find.TickManager.DoSingleTick();
                    most = Math.Max(most, Gathered());
                }

                List<ThingCountClass> placed = first.placedThings ?? new List<ThingCountClass>();
                Check(most == 2, $"steel and wood were held at the same time (kinds at once: {most})");
                Check(placed.Count == 2 && placed.All(t => t.thing.Spawned && t.thing.Position.InHorDistOf(center, 2.5f)), $"both placed by the workbench after {ticks} ticks: {string.Join(", ", placed.Select(t => $"{t.thing.def.defName} x{t.Count} at {t.thing.PositionHeld}"))}");
                Check(placed.FirstOrDefault(t => t.thing.def == ThingDefOf.Steel)?.Count == 15 && steel1.Spawned && steel1.stackCount == 5, $"only the needed steel was taken: placed 15, left on the floor {steel1.stackCount}");
                Check(!pawn.inventory.innerContainer.Any(t => t.def == ThingDefOf.Steel || t.def == ThingDefOf.WoodLog), "nothing left in the inventory");
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                foreach (ThingCountClass t in placed)
                {
                    made.Add(t.thing);
                }

                // 2. 하나만 담은 뒤 끊으면 소지품 비우기가 켜진다.
                pawn.inventory.UnloadEverything = false;
                Job second = MakeJob(out Thing _, out Thing _);
                pawn.jobs.StartJob(second, JobCondition.InterruptForced);
                for (int i = 0; i < 3000 && pawn.CurJob == second && Gathered() == 0; i++)
                {
                    Find.TickManager.DoSingleTick();
                }

                bool had = Gathered() > 0;
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                Check(had && pawn.inventory.UnloadEverything, $"interrupted after gathering: unload flagged {pawn.inventory.UnloadEverything}");
                Check(TestRunner.TickErrors.Count == errorsBefore && TestRunner.TickWarnings.Count == warningsBefore, $"no errors or warnings: {TestRunner.TickErrors.Count - errorsBefore} errors, {TestRunner.TickWarnings.Count - warningsBefore} warnings");
                foreach (string message in TestRunner.TickErrors.Skip(errorsBefore).Concat(TestRunner.TickWarnings.Skip(warningsBefore)))
                {
                    sb.AppendLine("    log: " + message.Split('\n')[0]);
                }
            }
            finally
            {
                foreach (Thing thing in made)
                {
                    if (!thing.Destroyed)
                    {
                        thing.Destroy();
                    }
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 세력 기술 상승: 재산 최고점에 맞는 기술 수준, 우주 맵 습격 도착 방식, 낮은 기술 세력 폰의 장비 교체를 본다.
        private static void FactionTechProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.FactionTechScaling))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            var comp = Current.Game.GetComponent<GameComponent_FactionTechScaling>();
            Check(comp != null, "game component exists");
            comp.Refresh(announce: false);
            float wealth = FactionTechScalingUtility.CurrentWealth();
            TechLevel tier = FactionTechScalingUtility.TierFor(comp.PeakWealth);
            Check(comp.PeakWealth >= wealth - 1f, $"peak wealth {comp.PeakWealth:N0} (now {wealth:N0}) -> tier {tier}");
            Check(FactionTechScalingUtility.TierFor(999999f) == TechLevel.Undefined && FactionTechScalingUtility.TierFor(1000000f) == TechLevel.Medieval && FactionTechScalingUtility.TierFor(2000000f) == TechLevel.Industrial && FactionTechScalingUtility.TierFor(3500000f) == TechLevel.Spacer, "steps: 1M medieval, 2M industrial, 3.5M spacer");

            List<Faction> humans = Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && f.def.humanlikeFaction).ToList();
            List<Faction> low = humans.Where(f => f.def.techLevel < tier).ToList();
            Check(tier == TechLevel.Undefined || low.Count == 0, $"every human faction is at least {tier}: {string.Join(", ", humans.Select(f => $"{f.def.defName} {FactionTechScalingUtility.OriginalTech(f.def)}->{f.def.techLevel}"))}");

            Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            Faction medieval = humans.FirstOrDefault(f => FactionTechScalingUtility.OriginalTech(f.def) <= TechLevel.Medieval && f.HostileTo(Faction.OfPlayer));
            if (medieval != null && tier >= TechLevel.Industrial)
            {
                IncidentParms parms = new IncidentParms { target = map, faction = medieval, points = 5000f, raidStrategy = RaidStrategyDefOf.ImmediateAttack };
                List<string> modes = DefDatabase<PawnsArrivalModeDef>.AllDefsListForReading.Where(d => d.Worker.CanUseWith(parms)).Select(d => d.defName).ToList();
                Check(modes.Count > 0, $"raid by {medieval.Name} (originally {FactionTechScalingUtility.OriginalTech(medieval.def)}) can arrive on {map.Biome?.defName}: {string.Join(", ", modes)}");
            }

            Faction tribe = humans.FirstOrDefault(f => FactionTechScalingUtility.OriginalTech(f.def) == TechLevel.Neolithic);
            if (tribe != null && tier > TechLevel.Neolithic)
            {
                foreach (string kindName in new[] { "Tribal_Archer", "Tribal_Warrior" })
                {
                    PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindName);
                    if (kind == null)
                    {
                        continue;
                    }
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, tribe, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
                    try
                    {
                        ThingWithComps weapon = pawn.equipment?.Primary;
                        bool rangedKind = kindName == "Tribal_Archer";
                        Check(pawn.kindDef == kind && weapon != null && weapon.def.techLevel > TechLevel.Neolithic && weapon.def.IsRangedWeapon == rangedKind,
                            $"{kindName} of {tribe.Name} keeps its kind ({pawn.kindDef.defName}) and gets {weapon?.def.defName ?? "no weapon"} ({weapon?.def.techLevel}), apparel: {string.Join(", ", pawn.apparel?.WornApparel.Select(a => a.def.defName) ?? Enumerable.Empty<string>())}");
                    }
                    finally
                    {
                        pawn.Destroy();
                        Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                    }
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 우주 정착지 습격 진단: 큰 위협 사건이 일어날 수 있는지, 세력마다 습격할 수 있는지, 중력선 습격으로 바뀔 수 있는지 본다. 판정만 하고 실행하지 않는다.
        private static void SpaceRaidsProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            bool open = Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.SpaceRaids);
            foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
            {
                sb.AppendLine($"map {map} layer {map.Tile.LayerDef?.defName} biome {map.Biome?.defName} wealth {map.wealthWatcher.WealthTotal:N0}");
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                sb.AppendLine($"info: default threat points {parms.points:N0}, days since settle {GenDate.DaysPassedSinceSettle}");
                foreach (IncidentDef def in DefDatabase<IncidentDef>.AllDefsListForReading.Where(d => d.category == IncidentCategoryDefOf.ThreatBig))
                {
                    IncidentParms p = StorytellerUtility.DefaultParmsNow(def.category, map);
                    bool can = false;
                    try { can = def.Worker.CanFireNow(p); } catch (Exception e) { sb.AppendLine($"  {def.defName} threw {e.GetType().Name}"); }
                    sb.AppendLine($"  ThreatBig {def.defName}: can fire {can}, target tags ok {def.TargetAllowed(map)}");
                }

                var raid = (IncidentWorker_RaidEnemy)IncidentDefOf.RaidEnemy.Worker;
                int sources = 0;
                bool digs = false;
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && f.HostileTo(Faction.OfPlayer) && !f.def.hidden))
                {
                    IncidentParms p = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                    bool source = raid.FactionCanBeGroupSource(f, p);
                    p.faction = f;
                    List<string> strategies = DefDatabase<RaidStrategyDef>.AllDefsListForReading.Where(st => st.Worker.CanUseWith(p, PawnGroupKindDefOf.Combat)).Select(st => st.defName).ToList();
                    if (source && f.def.techLevel >= TechLevel.Industrial)
                    {
                        sources++;
                    }
                    digs |= SpaceRaidsUtility.InSpace(map) && strategies.Any(st => st.Contains("Sapper") || st.Contains("Breach") || st == "Siege");
                    p.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                    List<string> modes = DefDatabase<PawnsArrivalModeDef>.AllDefsListForReading.Where(d => d.Worker.CanUseWith(p)).Select(d => d.defName).ToList();
                    sb.AppendLine($"  faction {f.Name} ({f.def.defName}, tech {f.def.techLevel}, earliest raid day {f.def.earliestRaidDays}, deactivated {f.deactivated}): group source {source}; strategies [{string.Join(",", strategies)}]; arrival with ImmediateAttack [{string.Join(",", modes)}]; can make group {PawnGroupMakerUtility.CanGenerateAnyNormalGroup(f, parms.points)}");
                }

                if (open && SpaceRaidsUtility.InSpace(map))
                {
                    Check(sources > 0, $"hostile industrial+ human factions that can raid this space map: {sources}");
                    Check(!digs, "no sapper, breach or siege strategy in space");
                    Faction insulted = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.IsPlayer && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer) && f.def.techLevel >= TechLevel.Industrial);
                    if (insulted != null)
                    {
                        IncidentParms ip;
                        bool dropPod;
                        int tries = 0;
                        do
                        {
                            ip = InsultFactionUtility.MakeRaidParms(map, insulted, out int _, out dropPod);
                        }
                        while (dropPod && ++tries < 50);
                        Check(EnemyGravshipUtility.Eligible(raid, ip), $"insult raid by {insulted.Name} can become a gravship raid (strategy {ip.raidStrategy?.defName}, arrival {ip.raidArrivalMode?.defName ?? "free"})");
                    }
                }

                IncidentParms g = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                bool eligible = EnemyGravshipUtility.Eligible(raid, g);
                sb.AppendLine($"info: gravship raid eligible {eligible}, library ready {ShipLibrary.Ready}, files {ShipLibrary.Count}, chance {Yuudong2Settings.Current.enemyGravshipChance}%");
                if (eligible)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    bool planned = EnemyGravshipUtility.TryPlan(map, g.points, out ShipDesign design, out IntVec3 root);
                    sb.AppendLine($"info: plan at {g.points:N0} points (aims at {EnemyGravshipUtility.TargetCells(g.points)} cells): {planned} -> {design?.source} {design?.cells.Count} cells at {root} in {watch.ElapsedMilliseconds} ms; report {EnemyGravshipUtility.lastReport}");
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 작업대 연결: 조각 작업대 셋을 잠깐 지어 묶고, 합치기·추가·삭제·순서·설정·반복 횟수·목표 개수·저장·재건·중력선 이동을 본다. 끝나면 지운다.
        private static void WorkbenchLinkProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.WorkbenchLink) || WorkbenchLinkStorage.Current == null)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            Map map = Find.Maps.FirstOrDefault(m => GravshipUtility.GetPlayerGravEngine_NewTemp(m) != null) ?? Find.AnyPlayerHomeMap;
            Building_GravEngine engine = GravshipUtility.GetPlayerGravEngine_NewTemp(map);
            ThingDef benchDef = DefDatabase<ThingDef>.GetNamed("TableSculpting");
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            HashSet<IntVec3> substructure = engine == null ? null : new HashSet<IntVec3>(engine.ValidSubstructure);

            // 배 위(가능하면) 빈 자리 셋. 서로 한 칸 띄운다.
            List<CellRect> spots = new List<CellRect>();
            foreach (IntVec3 cell in map.AllCells.OrderBy(x => substructure != null && substructure.Contains(x) ? 0 : 1).ThenBy(x => x.x).ThenBy(x => x.z))
            {
                CellRect rect = GenAdj.OccupiedRect(cell, Rot4.North, benchDef.size);
                if (spots.Count >= 4 || !rect.InBounds(map) || spots.Any(r => r.ExpandedBy(1).Overlaps(rect)))
                {
                    continue;
                }

                if (rect.Cells.All(x => x.Standable(map) && x.GetThingList(map).Count == 0 && x.GetTerrain(map) != TerrainDefOf.Space && (substructure == null || substructure.Contains(x))))
                {
                    spots.Add(rect);
                }
            }

            if (spots.Count < 4 || colonist == null)
            {
                sb.AppendLine($"skipped: free spots {spots.Count}, colonist {colonist}");
                return;
            }

            List<Thing> spawnedThings = new List<Thing>();
            Building_WorkTable Spawn(CellRect rect)
            {
                Thing bench = ThingMaker.MakeThing(benchDef, ThingDefOf.WoodLog);
                bench.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(bench, rect.CenterCell, map, Rot4.North);
                spawnedThings.Add(bench);
                return (Building_WorkTable)bench;
            }

            List<RecipeDef> recipes = benchDef.AllRecipes.Where(r => r.AvailableNow && r.unfinishedThingDef != null).ToList();
            Bill_Production Add(Building_WorkTable bench, RecipeDef recipe, BillRepeatModeDef mode, int count)
            {
                Bill_Production bill = (Bill_Production)recipe.MakeNewBill();
                bill.repeatMode = mode;
                if (mode == BillRepeatModeDefOf.RepeatCount)
                {
                    bill.repeatCount = count;
                }
                else
                {
                    bill.targetCount = count;
                }

                bench.billStack.AddBill(bill);
                return bill;
            }

            string Names(Building_WorkTable bench) => string.Join(",", bench.billStack.Bills.Select(b => b.recipe.defName.Replace("MakeSculpture", "") + (b is Bill_Production p ? (p.repeatMode == BillRepeatModeDefOf.RepeatCount ? "x" + p.repeatCount : "→" + p.targetCount) : "")));
            bool SameOrder(params Building_WorkTable[] benches) => benches.All(b => b.billStack.Bills.Select(x => x.recipe).SequenceEqual(benches[0].billStack.Bills.Select(x => x.recipe)) && b.billStack.Bills.OfType<Bill_Production>().Select(x => x.repeatCount).SequenceEqual(benches[0].billStack.Bills.OfType<Bill_Production>().Select(x => x.repeatCount)));
            Check(recipes.Count >= 3, $"sculpting recipes with unfinished things: {string.Join(", ", recipes.Select(r => r.defName))}");
            int errorsBefore = TestRunner.TickErrors.Count, warningsBefore = TestRunner.TickWarnings.Count;
            Building_WorkTable a = Spawn(spots[0]), b = Spawn(spots[1]), c = Spawn(spots[2]);
            try
            {
                RecipeDef r0 = recipes[0], r1 = recipes[1], r2 = recipes[2];

                // 1. 둘을 묶는다: A [r0 x5, r1 →10], B [r0 x3, r2 x1] → r0은 한 줄(남은 횟수는 큰 쪽 5), 줄은 셋.
                Add(a, r0, BillRepeatModeDefOf.RepeatCount, 5);
                Add(a, r1, BillRepeatModeDefOf.TargetCount, 10);
                Add(b, r0, BillRepeatModeDefOf.RepeatCount, 3);
                Add(b, r2, BillRepeatModeDefOf.RepeatCount, 1);
                // 실제 버튼으로 묶는다: 둘을 선택하고 A의 "작업대 연결" 버튼을 누른다.
                Find.Selector.ClearSelection();
                Find.Selector.Select(a, playSound: false);
                Command_Action linkButton = a.GetGizmos().OfType<Command_Action>().FirstOrDefault(g => g.defaultLabel == "Yuudong2.WorkbenchLink.Link".Translate());
                Check(linkButton != null && linkButton.Disabled, $"link button on one selected bench: found {linkButton != null}, disabled {linkButton?.Disabled} ({linkButton?.disabledReason})");
                Find.Selector.Select(b, playSound: false);
                linkButton = a.GetGizmos().OfType<Command_Action>().FirstOrDefault(g => g.defaultLabel == "Yuudong2.WorkbenchLink.Link".Translate());
                Check(linkButton != null && !linkButton.Disabled, "link button is enabled with two selected");
                linkButton?.action();
                Find.Selector.ClearSelection();
                WorkbenchLinkGroup group = storage.GroupOf(a);
                sb.AppendLine($"    A: {Names(a)} | B: {Names(b)}");
                Check(group != null && group.members.Count == 2 && group.rows.Count == 3, $"link merges the same bill: rows {group?.rows.Count} (want 3)");
                Check(a.billStack.Count == 3 && b.billStack.Count == 3 && SameOrder(a, b), "both benches hold the same 3 bills in the same order");
                Check(((Bill_Production)a.billStack.Bills.First(x => x.recipe == r0)).repeatCount == 5, "merged repeat count takes the larger one (5)");

                // 2. 지시서가 있는 작업대가 무리에 들어온다: C [r0 x2, r2 →4] → r0은 무리 것(5)을 따르고, r2 →4는 다른 설정이라 새 줄.
                Add(c, r0, BillRepeatModeDefOf.RepeatCount, 2);
                Add(c, r2, BillRepeatModeDefOf.TargetCount, 4);
                storage.Link(new[] { a, c });
                sb.AppendLine($"    A: {Names(a)} | C: {Names(c)}");
                Check(storage.GroupOf(c) == group && group.rows.Count == 4, $"joining bench keeps its own bills: rows {group.rows.Count} (want 4)");
                Check(a.billStack.Count == 4 && b.billStack.Count == 4 && c.billStack.Count == 4 && SameOrder(a, b, c), "all three hold 4 bills in the same order");
                Check(((Bill_Production)c.billStack.Bills.First(x => x.recipe == r0)).repeatCount == 5, "joining bench takes the group's count for the merged bill");

                // 3. 추가·삭제.
                Bill_Production added = Add(b, r1, BillRepeatModeDefOf.RepeatCount, 7);
                Check(a.billStack.Count == 5 && c.billStack.Count == 5 && SameOrder(a, b, c), "a bill added on B appears on A and C");
                b.billStack.Delete(added);
                Check(a.billStack.Count == 4 && c.billStack.Count == 4 && SameOrder(a, b, c), "deleting it on B deletes it everywhere");

                // 4. 설정: A에서 목표 개수를 바꾸면 첫 검사에서도 퍼진다.
                Bill_Production aTarget = (Bill_Production)a.billStack.Bills.First(x => x.recipe == r1);
                aTarget.targetCount = 23;
                aTarget.ingredientSearchRadius = 42f;
                storage.SyncSettings(group);
                Bill_Production cTarget = (Bill_Production)c.billStack.Bills.First(x => x.recipe == r1);
                Check(cTarget.targetCount == 23 && cTarget.ingredientSearchRadius == 42f, $"settings spread: C target {cTarget.targetCount}, radius {cTarget.ingredientSearchRadius}");

                // 5. 순서: Reorder와, 목록을 직접 고친 순서 바꾸기.
                b.billStack.Reorder(b.billStack.Bills[0], 1);
                Check(SameOrder(a, b, c), $"Reorder on B spreads: A {Names(a)}");
                Bill moved = c.billStack.Bills[3];
                c.billStack.Bills.RemoveAt(3);
                c.billStack.Bills.Insert(0, moved);
                storage.Sync(group);
                Check(SameOrder(a, b, c) && a.billStack.Bills[0].recipe == moved.recipe, $"direct list reorder on C is kept and spread: A {Names(a)}");

                // 6. "X번 반복": 한 사본이 끝나면 모든 사본이 준다. 다른 작업대에서 만드는 중이면 남은 횟수만큼만 시작한다.
                Bill_ProductionWithUft aRepeat = (Bill_ProductionWithUft)a.billStack.Bills.First(x => x.recipe == r0);
                aRepeat.Notify_IterationCompleted(colonist, new List<Thing>());
                Check(b.billStack.Bills.OfType<Bill_Production>().First(x => x.recipe == r0).repeatCount == 4 && c.billStack.Bills.OfType<Bill_Production>().First(x => x.recipe == r0).repeatCount == 4 && aRepeat.repeatCount == 4,
                    "a finished repetition lowers the count on every copy (5 → 4)");
                UnfinishedThing uft = (UnfinishedThing)ThingMaker.MakeThing(r0.unfinishedThingDef, ThingDefOf.WoodLog);
                aRepeat.SetBoundUft(uft);
                Bill_ProductionWithUft bRepeat = (Bill_ProductionWithUft)b.billStack.Bills.First(x => x.recipe == r0);
                storage.SyncSettings(group);
                foreach (Bill_Production copy in group.rows.First(r => r.copies.ContainsKey(a) && r.copies[a] == aRepeat).copies.Values)
                {
                    copy.repeatCount = 1;
                }

                storage.Restamp(group.rows.First(r => r.copies.ContainsKey(a) && r.copies[a] == aRepeat));
                bool blocked = !bRepeat.PawnAllowedToStartAnew(colonist);
                foreach (Bill_Production copy in group.rows.First(r => r.copies.ContainsKey(a) && r.copies[a] == aRepeat).copies.Values)
                {
                    copy.repeatCount = 2;
                }

                bool allowed = bRepeat.PawnAllowedToStartAnew(colonist);
                Check(blocked && allowed, $"in-progress copy elsewhere: 1 left → B may not start ({blocked}), 2 left → B may start ({allowed})");

                // 7. "X개가 될 때까지": 다른 작업대에서 만드는 양까지 센다.
                Bill_ProductionWithUft aUntil = (Bill_ProductionWithUft)a.billStack.Bills.First(x => x.recipe == r1);
                Bill_ProductionWithUft bUntil = (Bill_ProductionWithUft)b.billStack.Bills.First(x => x.recipe == r1);
                aUntil.SetBoundUft((UnfinishedThing)ThingMaker.MakeThing(r1.unfinishedThingDef, ThingDefOf.WoodLog));
                int have = r1.WorkerCounter.CountProducts(bUntil);
                foreach (Bill_Production copy in group.rows.First(r => r.copies.ContainsKey(a) && r.copies[a] == aUntil).copies.Values)
                {
                    copy.targetCount = have + 1;
                }

                bool untilBlocked = !bUntil.PawnAllowedToStartAnew(colonist);
                foreach (Bill_Production copy in group.rows.First(r => r.copies.ContainsKey(a) && r.copies[a] == aUntil).copies.Values)
                {
                    copy.targetCount = have + 2;
                }

                bool untilAllowed = bUntil.PawnAllowedToStartAnew(colonist);
                Check(untilBlocked && untilAllowed, $"do until X counts what others make: have {have}, target {have + 1} → blocked ({untilBlocked}), target {have + 2} → allowed ({untilAllowed})");
                aRepeat.ClearBoundUft();
                aUntil.ClearBoundUft();

                // 8. 저장: 무리와 사본 참조가 저장 문서에 들어간다.
                string saved = Scribe.saver.DebugOutputFor(storage);
                var doc = new System.Xml.XmlDocument();
                doc.LoadXml(saved);
                var expected = group.rows.SelectMany(row => row.copies.Values).Select(x => x.GetUniqueLoadID()).OrderBy(id => id).ToArray();
                var savedGroups = doc.SelectNodes("//groups/li").Cast<System.Xml.XmlNode>()
                    .Where(node => node.SelectNodes("members/li").Cast<System.Xml.XmlNode>().Any(m => m.InnerText == a.GetUniqueLoadID())).ToList();
                var actual = savedGroups.SelectMany(node => node.SelectNodes("rows/li/bills/li").Cast<System.Xml.XmlNode>())
                    .Select(node => node.InnerText).OrderBy(id => id).ToArray();
                Check(savedGroups.Count == 1 && expected.Distinct().Count() == 12 && expected.SequenceEqual(actual),
                    $"save contains exactly the 12 expected bill references for this group (found {actual.Length})");

                // 9. 중력선 이동(같은 자리에 다시 내림): 이륙 중에 연결이 풀리지 않는다.
                if (engine != null && new[] { a, b, c }.All(x => x.OccupiedRect().Cells.All(substructure.Contains)))
                {
                    foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                    {
                        if (pawn.carryTracker?.CarriedThing != null)
                        {
                            pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out Thing _);
                            // 하던 일도 끝낸다. 남겨 두면 빈손으로 나르기를 이어 가다 바닐라가 "들고 있는 게 없다" 오류를 낸다.
                            pawn.jobs?.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
                        }
                    }

                    map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
                    engine.ForceSubstructureDirty();
                    _ = engine.ValidSubstructure;
                    Gravship gravship = GravshipUtility.GenerateGravship(engine);
                    bool inFlight = storage.GroupOf(a) == group && group.members.Count == 3 && !a.Spawned && WorkbenchLinkUtilityProxy.InTransit(a);
                    storage.Sync(group);
                    map.powerNetManager.UpdatePowerNetsAndConnections_First();
                    GravshipPlacementUtility.PlaceGravshipInMap(gravship, gravship.originalPosition, map, out List<Thing> placed);
                    AccessTools.Method(typeof(GravshipPlacementUtility), "PostSwapMap").Invoke(null, new object[] { gravship, placed });
                    Current.Game.Gravship = null;
                    storage.Sync(group);
                    Check(inFlight, "during flight the benches are off the map and still linked");
                    Check(a.Spawned && storage.GroupOf(a) == group && group.members.Count == 3 && a.billStack.Count == 4 && SameOrder(a, b, c), $"after landing still linked: members {group.members.Count}, A {Names(a)}");
                }
                else
                {
                    sb.AppendLine("skipped gravship flight: benches not on the substructure");
                }

                // 10. 부서진 작업대를 다시 지으면 무리로 돌아간다. 옮기기·해체(KillFinalize 아님)는 그냥 떠난다.
                IntVec3 cCell = c.Position;
                c.Destroy(DestroyMode.KillFinalize);
                Check(storage.GroupOf(c) == null && group.members.Count == 2, "destroyed bench leaves the group");
                foreach (Thing blueprint in cCell.GetThingList(map).Where(t => t is Blueprint).ToList())
                {
                    blueprint.Destroy();
                }

                Frame frame = (Frame)ThingMaker.MakeThing(benchDef.frameDef, ThingDefOf.WoodLog);
                frame.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(frame, cCell, map, Rot4.North);
                frame.CompleteConstruction(colonist);
                Building_WorkTable rebuilt = cCell.GetThingList(map).OfType<Building_WorkTable>().FirstOrDefault(x => x.def == benchDef);
                if (rebuilt != null)
                {
                    spawnedThings.Add(rebuilt);
                }

                Check(rebuilt != null && storage.GroupOf(rebuilt) == group && rebuilt.billStack.Count == 4 && SameOrder(a, b, rebuilt), $"rebuilt bench rejoins the group: {(rebuilt == null ? "none" : Names(rebuilt))}");
                b.DeSpawn(DestroyMode.Vanish);
                Check(storage.GroupOf(b) == null && b.billStack.Count == 4, "a bench taken off the map (minify) leaves with its bills");
                spawnedThings.Remove(b);
                b.Destroy();

                // 남은 두 대 중 한 대가 파괴된 후 생존 작업대에서 끝낸 반복 횟수를 되돌리지 않는다.
                var live = a.billStack.Bills.OfType<Bill_Production>().First(x => x.recipe == r0);
                live.repeatCount = 5;
                storage.SyncSettings(group);
                storage.RememberForRebuild(rebuilt, group);
                storage.Leave(group, rebuilt);
                live.repeatCount = 2;
                storage.TryRejoin(rebuilt);
                group = storage.GroupOf(a);
                Check(group != null && live.repeatCount == 2 && rebuilt.billStack.Bills.OfType<Bill_Production>()
                    .Single(x => x.recipe == r0).repeatCount == 2, "rejoining a pair preserves work completed during reconstruction");
                // 11. 해제: 남은 둘 중 하나를 빼면 무리가 사라지고 지시서는 남는다.
                storage.Leave(group, a);
                Check(storage.GroupOf(a) == null && storage.GroupOf(rebuilt) == null && !storage.groups.Contains(group) && a.billStack.Count == 4, "unlinking the last pair dissolves the group, bills stay");
                Check(TestRunner.TickErrors.Count == errorsBefore && TestRunner.TickWarnings.Count == warningsBefore, $"no errors or warnings: {TestRunner.TickErrors.Count - errorsBefore} errors, {TestRunner.TickWarnings.Count - warningsBefore} warnings");
                foreach (string message in TestRunner.TickErrors.Skip(errorsBefore).Concat(TestRunner.TickWarnings.Skip(warningsBefore)))
                {
                    sb.AppendLine("    log: " + message.Split('\n')[0]);
                }
            }
            finally
            {
                foreach (Thing thing in spawnedThings)
                {
                    if (!thing.Destroyed)
                    {
                        thing.Destroy();
                    }
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static class WorkbenchLinkUtilityProxy
        {
            private static readonly MethodInfo inTransit = AccessTools.Method(AccessTools.TypeByName("Yuudong2Mod.WorkbenchLinkUtility"), "InTransit");

            public static bool InTransit(Building_WorkTable bench) => (bool)inTransit.Invoke(null, new object[] { bench });
        }

        private static void GravshipLandAdjacentProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Type patch = AccessTools.TypeByName("Yuudong2Mod.Designator_MoveGravship_ValidGravshipLocation_Patch");
            System.Reflection.MethodInfo target = AccessTools.Method(typeof(Designator_MoveGravship), "ValidGravshipLocation");
            Check(patch != null && target != null, "patch class and vanilla method found");
            if (patch == null || target == null)
            {
                sb.AppendLine("FAIL: 1");
                return;
            }
            var info = Harmony.GetPatchInfo(target);
            Check(info != null && info.Prefixes.Any(p => p.PatchMethod.DeclaringType == patch), $"ValidGravshipLocation is patched: {info?.Prefixes.Count ?? 0} prefixes");
            Check(AccessTools.Field(patch, "GetSizeRotAdjustedCell").GetValue(null) != null && AccessTools.Field(patch, "IsValidCell").GetValue(null) != null, "vanilla helpers resolved");

            Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            if (map == null)
            {
                sb.AppendLine("skipped cell test: no map");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            var touches = AccessTools.Method(patch, "TouchesLand");
            bool Touches(IntVec3 root, List<IntVec3> cells) => (bool)touches.Invoke(null, new object[] { root, cells, map });

            // 맵 가운데 7x5 구역을 잠깐 우주로 바꾸고 왼쪽 가운데 한 칸만 지면으로 둔다. 끝나면 원래 지형으로 되돌린다(세이브는 저장하지 않는다).
            // 하부 구조가 깔린 칸은 지형을 우주로 바꿔도 하부 구조로 읽히므로, 구역 전체에 하부 구조가 없는 곳을 맵 가운데에서 가까운 순으로 찾는다.
            IntVec3 land = map.Center;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(map.Center, 60f, true))
            {
                CellRect probeArea = new CellRect(c.x, c.z - 2, 7, 5);
                if (probeArea.InBounds(map) && probeArea.Cells.All(x => map.terrainGrid.FoundationAt(x) == null && x.GetTerrain(map) != TerrainDefOf.Space))
                {
                    land = c;
                    break;
                }
            }
            CellRect area = new CellRect(land.x, land.z - 2, 7, 5);
            Dictionary<IntVec3, TerrainDef> old = area.Cells.ToDictionary(c => c, c => c.GetTerrain(map));
            try
            {
                foreach (IntVec3 c in area.Cells)
                {
                    if (c != land)
                    {
                        map.terrainGrid.SetTerrain(c, TerrainDefOf.Space);
                    }
                }
                Check(land.GetTerrain(map) != TerrainDefOf.Space && (land + IntVec3.East).GetTerrain(map) == TerrainDefOf.Space, $"test area: land {land.GetTerrain(map).defName}, next {(land + IntVec3.East).GetTerrain(map).defName}");
                List<IntVec3> ship = new List<IntVec3> { IntVec3.Zero, IntVec3.East, IntVec3.East * 2 };
                Check(Touches(land + IntVec3.East, ship), "ship right next to land counts as connected");
                Check(!Touches(land + IntVec3.East * 2, new List<IntVec3> { IntVec3.Zero, IntVec3.East }), "ship one cell away from land does not");
                Check(!Touches(land + IntVec3.East + IntVec3.North, new List<IntVec3> { IntVec3.Zero, IntVec3.East }), "ship touching land only diagonally does not");
                Check(Touches(land, ship), "ship overlapping land still counts");
            }
            finally
            {
                foreach (KeyValuePair<IntVec3, TerrainDef> kv in old)
                {
                    if (kv.Key.GetTerrain(map) != kv.Value)
                    {
                        map.terrainGrid.SetTerrain(kv.Key, kv.Value);
                    }
                }
            }
            Check(area.Cells.All(c => c.GetTerrain(map) == old[c]), "terrain restored");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 우주 정착지 방문·지원: 왕복선 방문객, 군사 지원 요청의 온도 검사, 우주에 연 퀘스트, 떠나려다 막힌 손님 데려가기.
        private static void SpaceSupportProbe(StringBuilder sb)
        {
            if (!ShuttleTraderUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Map map = Find.Maps.FirstOrDefault(m => ShuttleTraderUtility.Applies(m));
            if (map == null)
            {
                sb.AppendLine("skipped: no player settlement in space");
                return;
            }

            Patches aidPatches = Harmony.GetPatchInfo(AccessTools.Method(typeof(FactionDialogMaker), "RequestMilitaryAidOption"));
            Check(aidPatches != null && aidPatches.Transpilers.Any(x => x.owner.StartsWith("yuudong2.yuudong2mod.", StringComparison.Ordinal)), "military aid request ignores the outside temperature in space");

            foreach (string name in ShuttleTraderUtility.SpaceQuests)
            {
                QuestScriptDef quest = DefDatabase<QuestScriptDef>.GetNamedSilentFail(name);
                if (quest == null)
                {
                    sb.AppendLine($"info: {name} not loaded");
                    continue;
                }
                bool canRun;
                try
                {
                    canRun = quest.CanRun(StorytellerUtility.DefaultThreatPointsNow(map), map);
                }
                catch (Exception e)
                {
                    canRun = false;
                    sb.AppendLine($"info: {name} CanRun threw {e.GetType().Name}: {e.Message}");
                }
                Check(quest.canOccurOnAllPlanetLayers, $"{name} is open on the orbit layer; can generate for the space settlement now: {canRun}");
            }

            foreach (string name in ShuttleTraderUtility.SpaceMissions)
            {
                QuestScriptDef quest = DefDatabase<QuestScriptDef>.GetNamedSilentFail(name);
                if (quest == null)
                {
                    sb.AppendLine($"info: {name} not loaded");
                    continue;
                }
                Check(quest.everAcceptableInSpace && quest.IsParentSuitableForQuest(map.Parent), $"{name} accepts the space settlement as its home map (a relic hunt mission shuttle can come)");
            }
            foreach (Quest stuck in Find.QuestManager.QuestsListForReading.Where(q => q.State == QuestState.Ongoing && q.root != null && ShuttleTraderUtility.SpaceMissions.Contains(q.root.defName)))
            {
                foreach (RimWorld.QuestGen.QuestPart_AddShipJob_Arrive part in stuck.PartsListForReading.OfType<RimWorld.QuestGen.QuestPart_AddShipJob_Arrive>())
                {
                    TransportShip ship = part.transportShip;
                    sb.AppendLine($"info: ongoing mission '{stuck.name}': arrive job on {part.inSignal}, ship started {ship?.started}, current job {ship?.curJob?.def.defName ?? "none"}, ship spawned {ship?.ShipExistsAndIsSpawned}");
                }
            }

            GameComponent_ShuttleTraders comp = GameComponent_ShuttleTraders.Instance;
            int before = comp.visits.Count;
            ShuttleTraderUtility.StartVisitors(map, new IncidentParms { target = map, forced = true }, out string report);
            sb.AppendLine("info: " + report);
            ShuttleTraderVisit visit = comp.visits.Count > before ? comp.visits[comp.visits.Count - 1] : null;
            Check(visit != null && visit.visitors && visit.cargoShips.Count == 0, "visitors started, no cargo shuttle");
            if (visit != null)
            {
                int ticks = 0;
                for (; ticks < 3000 && visit.lord == null; ticks++)
                {
                    Find.TickManager.DoSingleTick();
                }
                Check(visit.lord?.LordJob is LordJob_ShuttleVisit, $"visitors walked out and formed a visiting group after {ticks} ticks");
                List<Pawn> exposed = visit.lord?.ownedPawns.Where(p => p.ConcernedByVacuum && p.GetStatValue(StatDefOf.VacuumResistance) < 0.5f).ToList() ?? new List<Pawn>();
                Check(exposed.Count == 0, $"visitors wear vacuum gear; without: {string.Join(", ", exposed.Select(p => p.LabelShort))}");
                Check(visit.passengerShip.shipThing.Faction == visit.faction && !visit.passengerShip.ShowGizmos, "visitor shuttle belongs to them and has no player buttons");
                if (visit.lord != null)
                {
                    Verse.AI.Group.LordToil leave = visit.lord.Graph.lordToils.FirstOrDefault(x => x is LordToil_EnterShuttleOrLeave);
                    LordJob_ShuttleTrade.InitiateLoading(visit.passengerShip.shipThing, visit.lord);
                    visit.lord.GotoToil(leave);
                    int leaveTicks = 0;
                    for (; leaveTicks < 8000 && comp.visits.Contains(visit); leaveTicks++)
                    {
                        Find.TickManager.DoSingleTick();
                    }
                    Check(!comp.visits.Contains(visit), $"visitors boarded and the shuttle left after {leaveTicks} ticks");
                }
                if (comp.visits.Contains(visit))
                {
                    GameComponent_ShuttleTraders.Finish(visit);
                    comp.visits.Remove(visit);
                }
            }

            Faction neutral = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && !f.Hidden);
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            if (neutral != null && colonist != null)
            {
                Pawn guest = PawnGenerator.GeneratePawn(PawnKindDefOf.Villager, neutral);
                GenSpawn.Spawn(guest, CellFinder.RandomClosewalkCellNear(colonist.Position, map, 3), map);
                Verse.AI.Group.LordMaker.MakeNewLord(neutral, new Verse.AI.Group.LordJob_ExitMapBest(), map, new[] { guest });
                for (int i = 0; i < 5; i++)
                {
                    Find.TickManager.DoSingleTick();
                }
                bool reachable = guest.Spawned && guest.CanReachMapEdge();
                int sent = ShuttleTraderUtility.SendHomeStuckGuests(map);
                Check(reachable || (!guest.Spawned && sent > 0), $"a guest who cannot walk off the space map is taken off it (can reach edge {reachable}, sent {sent}, still on map {guest.Spawned})");
                if (guest.Spawned)
                {
                    guest.Destroy();
                }
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 우주 정착지 왕복선 상단: 실제로 불러 내리고, 거래 상품·사고팔기·떠나기를 본다.
        private static void ShuttleTradersProbe(StringBuilder sb)
        {
            if (!ShuttleTraderUtility.Active)
            {
                sb.AppendLine("skipped: feature not applied (needs Royalty and Odyssey)");
                return;
            }
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            Map map = Find.Maps.FirstOrDefault(m => ShuttleTraderUtility.Applies(m));
            if (map == null)
            {
                sb.AppendLine("skipped: no player settlement in space");
                return;
            }
            Check(ShuttleTraderUtility.SeasonalTempForRequest(map.mapTemperature) > 0f, $"comms console caravan request ignores the {map.mapTemperature.SeasonalTemp:F0} C outside");

            GameComponent_ShuttleTraders comp = GameComponent_ShuttleTraders.Instance;
            int before = comp.visits.Count;
            ShuttleTraderUtility.StartVisit(map, new IncidentParms { target = map, forced = true }, out string result);
            sb.AppendLine("info: " + result);
            ShuttleTraderVisit visit = comp.visits.Count > before ? comp.visits[comp.visits.Count - 1] : null;
            Check(visit != null, "visit started");
            if (visit == null)
            {
                sb.AppendLine($"FAIL: {bad + 0}");
                return;
            }
            Check(visit.passengers.All(p => p.RaceProps.Humanlike), $"passengers are all people: {string.Join(", ", visit.passengers.Select(p => p.LabelShort))}");
            Check(visit.cargoShips.Count >= 1, $"cargo shuttles: {visit.cargoShips.Count}");

            int ticks = 0;
            for (; ticks < 3000 && visit.lord == null; ticks++)
            {
                Find.TickManager.DoSingleTick();
            }
            Check(visit.lord != null, $"caravan walked out and formed a group after {ticks} ticks");
            Pawn trader = visit.lord?.ownedPawns.FirstOrDefault(p => p.TraderKind != null);
            if (trader == null)
            {
                GameComponent_ShuttleTraders.Depart(visit);
                comp.visits.Remove(visit);
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }
            Check(visit.cargoShips.All(s => s.shipThing != null && s.shipThing.Spawned) && visit.passengerShip.shipThing.Spawned,
                $"shuttle at {visit.passengerShip.shipThing.Position}, cargo at {string.Join(", ", visit.cargoShips.Select(s => s.shipThing?.Position.ToString() ?? "-"))}");
            Check(visit.AllShips.All(s => s.shipThing.Faction == visit.faction && s.ShuttleComp != null && !s.ShuttleComp.ShowLoadingGizmos && !s.ShuttleComp.IsPlayerShuttle && !s.ShowGizmos),
                $"ships belong to {visit.faction.Name}, so the player gets no send, launch or loading buttons and no contents tab");
            List<Pawn> exposed = visit.lord.ownedPawns.Where(p => p.ConcernedByVacuum && p.GetStatValue(StatDefOf.VacuumResistance) < 0.5f).ToList();
            Check(exposed.Count == 0, $"everyone who needs it wears vacuum gear; without: {string.Join(", ", exposed.Select(p => $"{p.LabelShort} [{p.def.defName}] {p.GetStatValue(StatDefOf.VacuumResistance):P0}: {string.Join("/", p.apparel?.WornApparel.Select(a => a.def.defName) ?? Enumerable.Empty<string>())}"))}");
            List<Thing> cargo = visit.cargoShips.SelectMany(s => s.TransporterComp.innerContainer).ToList();
            List<Thing> goods = trader.trader.Goods.ToList();
            Check(cargo.Count > 0 && cargo.All(goods.Contains), $"trade goods include the cargo shuttles' {cargo.Count} stacks ({goods.Count} goods)");

            Pawn negotiator = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            Thing sold = ThingMaker.MakeThing(ThingDefOf.Steel);
            sold.stackCount = 7;
            GenSpawn.Spawn(sold, trader.Position, map);
            trader.trader.GiveSoldThingToTrader(sold, 7, negotiator);
            Check(visit.cargoShips.Any(s => s.TransporterComp.innerContainer.Any(t => t.def == ThingDefOf.Steel)), "steel sold by the colony is loaded into a cargo shuttle");
            Thing ware = cargo.FirstOrDefault(t => !(t is Pawn) && t.def != ThingDefOf.Steel);
            if (ware != null)
            {
                string label = ware.LabelShort;
                trader.trader.GiveSoldThingToPlayer(ware, 1, negotiator);
                Thing placed = map.listerThings.ThingsOfDef(ware.def).FirstOrDefault(t => t.Spawned && t.Position.InHorDistOf(trader.Position, 6f));
                Check(placed != null, $"bought {label} lies next to the trader: {placed?.Position.ToString() ?? "not found"}");
                placed?.Destroy();
            }

            trader.mindState.traderDismissed = true;
            int leaveTicks = 0;
            for (; leaveTicks < 8000 && comp.visits.Contains(visit); leaveTicks++)
            {
                Find.TickManager.DoSingleTick();
            }
            Check(!comp.visits.Contains(visit), $"dismissed caravan boarded and the ships left after {leaveTicks} ticks");
            if (comp.visits.Contains(visit))
            {
                CompTransporter t = visit.passengerShip.TransporterComp;
                sb.AppendLine($"info: lord toil {visit.lord?.CurLordToil?.GetType().Name}, shuttle loading {t?.LoadingInProgressOrReadyToLaunch}, aboard {t?.innerContainer.Count}; pawns: "
                    + string.Join("; ", visit.lord.ownedPawns.Select(p => $"{p.LabelShort} spawned {p.Spawned} at {p.PositionHeld} duty {p.mindState?.duty?.def?.defName} job {p.CurJobDef?.defName} reach {(p.Spawned ? p.CanReach(visit.passengerShip.shipThing, PathEndMode.Touch, Danger.Deadly).ToString() : "-")}")));
            }
            for (int i = 0; i < 400; i++)
            {
                Find.TickManager.DoSingleTick();
            }
            Check(!visit.AllShips.Any(s => s.shipThing != null && s.shipThing.Spawned), "no shuttle is left on the map");
            if (comp.visits.Contains(visit))
            {
                GameComponent_ShuttleTraders.Depart(visit);
                comp.visits.Remove(visit);
            }
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 선반 기능: 바닐라·Gloomy·Neat Storage 가구에 감속 제거와 보관 제한 제거가 정한 대로 걸렸는지 본다.
        private static void ShelvesProbe(StringBuilder sb)
        {
            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }
            bool slow = Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.ShelfNoSlowdown);
            bool all = Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.ShelfAcceptAll);
            if (!slow && !all)
            {
                sb.AppendLine("skipped: features not applied");
                return;
            }
            ThingDef chunk = DefDatabase<ThingDef>.GetNamedSilentFail("ChunkGranite");
            void Expect(string defName, bool walkable, bool acceptsChunk)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
                if (def == null)
                {
                    sb.AppendLine($"info: {defName} not loaded");
                    return;
                }
                bool isWalkable = def.pathCost == 0 && def.passability == Traversability.Standable;
                // 고정 보관 제한이 없는 가구(Gloomy 선반)는 원래 무엇이든 받는다.
                ThingFilter fixedFilter = def.building?.fixedStorageSettings?.filter;
                bool chunkOk = chunk != null && (fixedFilter == null || fixedFilter.Allows(chunk));
                Check((!slow || isWalkable == walkable) && (!all || chunkOk == acceptsChunk),
                    $"{defName}: walkable {isWalkable} (want {walkable}), takes granite chunks {chunkOk} (want {acceptsChunk})");
            }
            Expect("Shelf", true, true);
            Expect("ShelfSmall", true, true);
            Expect("GL_Shelf", true, true);
            Expect("sbz_DisplayShelf", true, true);
            Expect("sbz_Crate", true, true);
            Expect("sbz_Pallet", true, true);
            Expect("sbz_WeaponRack", true, false);
            Expect("sbz_HangerShelf", true, false);
            Expect("sbz_Safe", true, false);
            sb.AppendLine($"info: shelf-like storage kinds {DefDatabase<ThingDef>.AllDefsListForReading.Count(ShelfUtility.IsShelfLike)}, still slowing {ShelfUtility.NoSlowdownTargets().Count}, accept all on {ShelfUtility.AcceptAllTargets().Count} kinds");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void MultiLoad(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.MultiHaul))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Check(JobDefOf.HaulToTransporter.driverClass == typeof(JobDriver_LoadBatchTransporter), $"transporter loading driver: {JobDefOf.HaulToTransporter.driverClass}");
            Check(JobDefOf.HaulToPortal == null || JobDefOf.HaulToPortal.driverClass == typeof(JobDriver_LoadBatchPortal), $"portal loading driver: {JobDefOf.HaulToPortal?.driverClass}");
            Map map = Find.AnyPlayerHomeMap;
            List<Pawn> pawns = map?.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed && !p.Drafted && p.Awake() && !p.InMentalState && MultiHaulUtility.CanBatch(p)
                && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) && p.health.capacities.CapableOf(PawnCapacityDefOf.Moving))
                .OrderByDescending(p => MultiHaulUtility.FreeMass(p)).ToList();
            Pawn pawn = pawns?.FirstOrDefault();
            sb.AppendLine("free carry mass (vanilla -> batch): " + string.Join(", ", pawns.Take(8).Select(p => $"{p.LabelShort} {MassUtility.FreeSpace(p):F1}->{MultiHaulUtility.FreeMass(p):F1}")));
            if (pawn == null)
            {
                sb.AppendLine("skipped run: no free colonist");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            bool GoodCorner(IntVec3 c)
            {
                Room room = c.GetRoom(map);
                if (room == null || !pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
                {
                    return false;
                }
                foreach (IntVec3 cell in new CellRect(c.x, c.z, 5, 5))
                {
                    if (!cell.InBounds(map) || !cell.Standable(map) || cell.Fogged(map) || cell.GetFirstItem(map) != null || cell.GetEdifice(map) != null
                        || map.haulDestinationManager.SlotGroupAt(cell) != null || cell.GetRoom(map) != room)
                    {
                        return false;
                    }
                }
                return true;
            }
            if (!CellFinder.TryFindRandomCellNear(pawn.Position, map, 40, GoodCorner, out IntVec3 corner))
            {
                sb.AppendLine("skipped run: no free 5x5 area near the colonist");
                sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
                return;
            }

            int errorsBefore = TestRunner.TickErrors.Count;
            List<Pawn> held = HoldOthers(map, pawn);
            Thing pod = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.TransportPod), new IntVec3(corner.x + 2, 0, corner.z), map);
            pod.SetFaction(Faction.OfPlayer);
            CompTransporter comp = pod.TryGetComp<CompTransporter>();
            comp.groupID = TransporterUtility.InitiateLoading(new[] { comp });
            (ThingDef def, int count)[] loads = { (ThingDefOf.Steel, 10), (ThingDefOf.WoodLog, 10), (ThingDefOf.Silver, 100), (ThingDefOf.ComponentIndustrial, 3) };
            List<Thing> items = new List<Thing>();
            float extraMass = 0f;
            for (int i = 0; i < loads.Length; i++)
            {
                Thing item = ThingMaker.MakeThing(loads[i].def);
                item.stackCount = loads[i].count;
                items.Add(GenSpawn.Spawn(item, new IntVec3(corner.x + i, 0, corner.z + 4), map));
                item.SetForbidden(false, false);
                TransferableOneWay transferable = new TransferableOneWay();
                transferable.things.Add(item);
                comp.AddToTheToLoadList(transferable, item.stackCount);
                extraMass += i == 0 ? 0f : item.stackCount * item.GetStatValue(StatDefOf.Mass);
            }

            pawn.jobs.StopAll();
            pawn.Position = new IntVec3(corner.x, 0, corner.z + 3);
            pawn.Notify_Teleported();
            float free = MultiHaulUtility.FreeMass(pawn);
            sb.AppendLine($"{pawn.LabelShort}: free carry mass {free:F1} kg, the three extra stacks weigh {extraMass:F1} kg");
            Check(LoadTransportersJobUtility.HasJobOnTransporter(pawn, comp), "colonist has a loading job on the pod");
            pawn.jobs.StartJob(LoadTransportersJobUtility.JobOnTransporter(pawn, comp), JobCondition.InterruptForced);
            LoadBatch batch = (pawn.jobs.curDriver as ILoadBatchDriver)?.Batch;
            Check(batch != null, $"loading runs on the batch driver: {pawn.jobs.curDriver?.GetType().Name ?? "none"}");

            int peak = 0, ticks = 0, jobs = 1;
            bool othersChecked = false;
            Job last = pawn.CurJob;
            for (; ticks < 3000 && comp.AnythingLeftToLoad; ticks++)
            {
                Find.TickManager.DoSingleTick();
                if (pawn.CurJob != last)
                {
                    last = pawn.CurJob;
                    jobs += last != null && last.def == JobDefOf.HaulToTransporter ? 1 : 0;
                }
                if (batch != null)
                {
                    peak = Mathf.Max(peak, batch.TakenCount);
                    if (!othersChecked && batch.TakenCount > 0 && batch.Running && pawns.Count > 1 && free > extraMass + 1f)
                    {
                        othersChecked = true;
                        ThingCount other = LoadTransportersJobUtility.FindThingToLoad(pawns[1], comp);
                        Check(other.Thing == null, $"another colonist finds nothing left to fetch while the first carries it all: {other.Thing?.LabelCap ?? "nothing"}");
                    }
                }
            }
            ThingOwner loaded = comp.GetDirectlyHeldThings();
            bool allIn = loads.All(l => loaded.Where(t => t.def == l.def).Sum(t => t.stackCount) == l.count);
            Check(!comp.AnythingLeftToLoad && allIn, $"everything loaded after {ticks} ticks in {jobs} loading job(s): {string.Join(", ", loaded.Select(t => t.LabelCap))}");
            Check(free <= extraMass + 1f || (peak == 3 && jobs == 1), $"stacks carried in the inventory at once: {peak}");
            Check(!loads.Any(l => pawn.inventory.innerContainer.Any(t => t.def == l.def && items.Contains(t))) && !pawn.inventory.UnloadEverything, "nothing left in the inventory");

            pawn.jobs.StopAll();
            foreach (Thing item in items)
            {
                if (pawn.inventory.innerContainer.Contains(item))
                {
                    pawn.inventory.innerContainer.Remove(item);
                }
                if (!item.Destroyed)
                {
                    item.Destroy();
                }
            }
            loaded.ClearAndDestroyContents();
            comp.CancelLoad(map);
            ReleaseOthers(held);
            if (!pod.Destroyed)
            {
                pod.Destroy();
            }

            ShuttleManyStacks(sb, map, pawn, corner, Check);
            SavedShuttleTrip(sb, map, pawns);

            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            foreach (IGrouping<string, string> group in errors.GroupBy(m => m.Split('\n')[0]).Take(10))
            {
                sb.AppendLine($"error x{group.Count()}: {group.Key}");
            }
            bad += errors.Count;
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // 세이브에 이미 적재 중인 운반선이 있으면, 정착민 한 명에게 한 번 나르게 해서 한 번에 몇 개를 싣는지 본다.
        private static void SavedShuttleTrip(StringBuilder sb, Map map, List<Pawn> pawns)
        {
            CompTransporter comp = map.listerThings.AllThings.Select(t => t.TryGetComp<CompTransporter>()).FirstOrDefault(c => c != null && c.AnythingLeftToLoad && c.leftToLoad.Any(tr => tr.CountToTransfer > 0 && tr.AnyThing?.def.category == ThingCategory.Item));
            if (comp == null)
            {
                sb.AppendLine("info: no transporter is loading items in the save");
                return;
            }

            foreach (TransferableOneWay tr in comp.leftToLoad.Where(tr => tr.CountToTransfer > 0))
            {
                sb.AppendLine($"info: saved {comp.parent.def.defName} at {comp.parent.Position} wants {tr.CountToTransfer} {tr.ThingDef?.defName}: {tr.things.Count} things listed, {tr.things.Count(t => t.Spawned && t.Map == map)} spawned here, {tr.things.Count(t => t.Destroyed)} destroyed");
            }

            foreach (Pawn pawn in pawns.Take(3))
            {
                ThingCount first = LoadTransportersJobUtility.FindThingToLoad(pawn, comp);
                if (first.Thing == null || !LoadTransportersJobUtility.HasJobOnTransporter(pawn, comp))
                {
                    sb.AppendLine($"info: {pawn.LabelShort} has no loading job on it (first pick {first.Thing?.LabelCap ?? "none"})");
                    continue;
                }

                List<Pawn> held = HoldOthers(map, pawn);
                ThingDef def = first.Thing.def;
                int before = comp.innerContainer.Where(t => t.def == def).Sum(t => t.stackCount);
                pawn.jobs.StopAll();
                Job job = LoadTransportersJobUtility.JobOnTransporter(pawn, comp);
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
                LoadBatch batch = (pawn.jobs.curDriver as ILoadBatchDriver)?.Batch;
                int peak = 0, ticks = 0;
                for (; ticks < 6000 && pawn.CurJob == job; ticks++)
                {
                    Find.TickManager.DoSingleTick();
                    peak = Mathf.Max(peak, pawn.inventory.innerContainer.Where(t => t.def == def).Sum(t => t.stackCount));
                }
                int after = comp.innerContainer.Where(t => t.def == def).Sum(t => t.stackCount);
                sb.AppendLine($"info: {pawn.LabelShort} (free {MultiHaulUtility.FreeMass(pawn):F1} kg, vanilla {MassUtility.FreeSpace(pawn):F1}) first picks {first.Count} {def.defName} at {first.Thing.Position}; one trip loaded {after - before} in {ticks} ticks, up to {peak} in the inventory, batch {(batch != null)}");
                pawn.jobs.StopAll();
                ReleaseOthers(held);
            }
        }

        // 실제 상황처럼 여객 왕복선에 같은 물건 여러 묶음(플라스틸 75개 x 6)을 실어 본다.
        private static void ShuttleManyStacks(StringBuilder sb, Map map, Pawn pawn, IntVec3 corner, Action<bool, string> Check)
        {
            ThingDef shuttleDef = ModsConfig.OdysseyActive ? ThingDefOf.PassengerShuttle : null;
            if (shuttleDef == null || !pawn.Spawned)
            {
                sb.AppendLine("skipped shuttle run: Odyssey missing");
                return;
            }

            // 한 칸 한도가 크면 실은 묶음이 왕복선 안 묶음에 합쳐져 사라진다. 그래도 소지품 몫까지 다 실어야 한다(겹치기 배수 x4와 같은 300).
            int savedLimit = ThingDefOf.Plasteel.stackLimit;
            ThingDefOf.Plasteel.stackLimit = 300;
            Thing shuttle = GenSpawn.Spawn(ThingMaker.MakeThing(shuttleDef), new IntVec3(corner.x + 2, 0, corner.z + 1), map);
            shuttle.SetFaction(Faction.OfPlayer);
            CompTransporter comp = shuttle.TryGetComp<CompTransporter>();
            comp.groupID = TransporterUtility.InitiateLoading(new[] { comp });
            List<Thing> stacks = new List<Thing>();
            TransferableOneWay transferable = new TransferableOneWay();
            for (int i = 0; i < 6; i++)
            {
                Thing item = ThingMaker.MakeThing(ThingDefOf.Plasteel);
                item.stackCount = 75;
                IntVec3 cell = new IntVec3(corner.x + i % 5, 0, corner.z + 4 - i / 5);
                stacks.Add(GenSpawn.Spawn(item, cell, map));
                item.SetForbidden(false, false);
                transferable.things.Add(item);
            }
            comp.AddToTheToLoadList(transferable, 450);

            List<Pawn> held = HoldOthers(map, pawn);
            pawn.jobs.StopAll();
            pawn.Position = new IntVec3(corner.x, 0, corner.z + 3);
            pawn.Notify_Teleported();
            int peakInventory = 0, jobs = 0, ticks = 0;
            Job last = null;
            for (; ticks < 4000 && comp.AnythingLeftToLoad; ticks++)
            {
                if (pawn.CurJob == null || pawn.CurJob.def != JobDefOf.HaulToTransporter)
                {
                    if (LoadTransportersJobUtility.HasJobOnTransporter(pawn, comp))
                    {
                        pawn.jobs.StartJob(LoadTransportersJobUtility.JobOnTransporter(pawn, comp), JobCondition.InterruptForced);
                    }
                }
                if (pawn.CurJob != last)
                {
                    last = pawn.CurJob;
                    jobs += last != null && last.def == JobDefOf.HaulToTransporter ? 1 : 0;
                }
                Find.TickManager.DoSingleTick();
                peakInventory = Mathf.Max(peakInventory, pawn.inventory.innerContainer.Where(t => t.def == ThingDefOf.Plasteel).Sum(t => t.stackCount));
            }
            int inShuttle = comp.innerContainer.Where(t => t.def == ThingDefOf.Plasteel).Sum(t => t.stackCount);
            sb.AppendLine($"shuttle: driver {JobDefOf.HaulToTransporter.driverClass.Name}, free {MultiHaulUtility.FreeMass(pawn):F1} kg");
            Check(inShuttle == 450 && peakInventory >= 150, $"passenger shuttle, 6 stacks of 75 plasteel (stack limit 300): {inShuttle} loaded in {jobs} job(s) over {ticks} ticks, up to {peakInventory} carried in the inventory at once");
            if (inShuttle != 450)
            {
                List<Thing> listed = comp.leftToLoad?.SelectMany(t => t.things).ToList() ?? new List<Thing>();
                sb.AppendLine($"info: plasteel stackLimit {ThingDefOf.Plasteel.stackLimit}, left to load {comp.leftToLoad?.Sum(t => t.CountToTransfer)}, listed things [{string.Join(", ", listed.Select(t => $"{t.stackCount}{(t.Destroyed ? " destroyed" : t.Spawned ? " at " + t.Position : " held by " + t.ParentHolder)}"))}]");
                sb.AppendLine($"info: plasteel on map near [{string.Join(", ", map.listerThings.ThingsOfDef(ThingDefOf.Plasteel).Where(t => t.Position.InHorDistOf(corner, 15f)).Select(t => $"{t.stackCount} at {t.Position} listed {listed.Contains(t)} forbidden {t.IsForbidden(pawn)} reserver {map.reservationManager.FirstRespectedReserver(t, pawn)?.LabelShort}"))}]");
                sb.AppendLine($"info: pawn job {pawn.CurJobDef?.defName}, carried {pawn.carryTracker.CarriedThing}, inventory plasteel {pawn.inventory.innerContainer.Where(t => t.def == ThingDefOf.Plasteel).Sum(t => t.stackCount)}, find {LoadTransportersJobUtility.FindThingToLoad(pawn, comp)}");
            }

            pawn.jobs.StopAll();
            foreach (Thing t in pawn.inventory.innerContainer.Where(t => t.def == ThingDefOf.Plasteel).ToList())
            {
                pawn.inventory.innerContainer.Remove(t);
                t.Destroy();
            }
            foreach (Thing t in stacks.Where(t => !t.Destroyed))
            {
                t.Destroy();
            }
            comp.innerContainer.ClearAndDestroyContents();
            comp.CancelLoad(map);
            ThingDefOf.Plasteel.stackLimit = savedLimit;
            ReleaseOthers(held);
            if (!shuttle.Destroyed)
            {
                shuttle.Destroy();
            }
        }

        private static string DescribeOption(DiaOption option)
        {
            Traverse traverse = Traverse.Create(option);
            string text = traverse.Field("text").GetValue<string>();
            return traverse.Field("disabled").GetValue<bool>() ? $"{text} (disabled: {traverse.Field("disabledReason").GetValue<string>()})" : text;
        }

        // 적대 정착지 맵을 실제로 하나 만들어 보고 지운다.
        private static void EnemyBases(StringBuilder sb)
        {
            bool scaling = Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.EnemyBaseScaling);
            bool ruins = Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.RealRuinsBases);
            if (!scaling && !ruins)
            {
                sb.AppendLine("skipped: features not applied");
                return;
            }

            Settlement settlement = Find.WorldObjects.Settlements
                .Where(s => s.Faction != null && !s.Faction.IsPlayer && s.Faction.def.humanlikeFaction && s.Faction.HostileTo(Faction.OfPlayer) && !s.HasMap)
                .OrderBy(s => s.ID)
                .FirstOrDefault();
            if (settlement == null)
            {
                sb.AppendLine("skipped: no hostile settlement on this world");
                return;
            }

            float points = EnemyBaseUtility.PlayerThreatPoints();
            bool expectRuins = ruins && RealRuinsBridge.Available && RealRuinsBridge.BlueprintFiles().Length > 0;
            sb.AppendLine($"settlement {settlement.Label} ({settlement.Faction.Name}, {settlement.Faction.def.techLevel}), raid points now {points:F0}, player wealth {EnemyBaseUtility.PlayerWealth():F0}, real ruins available={RealRuinsBridge.Available}");

            int errorsBefore = TestRunner.TickErrors.Count, warningsBefore = TestRunner.TickWarnings.Count;
            string placedBefore = RealRuinsBridge.LastPlacedFile;
            int skippedBefore = RealRuinsBridge.SkippedRuinScatters;
            Settlement conquered = null;
            TestRunner.ticking = true;
            Map map = null;
            int bad = 0;
            try
            {
                DateTime start = DateTime.UtcNow;
                map = GetOrGenerateMapUtility.GetOrGenerateMap(settlement.Tile, null);
                sb.AppendLine($"map {map.Size.x}x{map.Size.z} generated in {(DateTime.UtcNow - start).TotalSeconds:F1}s");
                if (expectRuins)
                {
                    DateTime poolStart = DateTime.UtcNow;
                    int pool = RealRuinsBridge.LargeBaseCount(map);
                    double poolSeconds = (DateTime.UtcNow - poolStart).TotalSeconds;
                    bool fast = poolSeconds < 3;
                    bad += fast ? 0 : 1;
                    sb.AppendLine($"{(fast ? "ok  " : "FAIL")} real ruins bases: {RealRuinsBridge.BlueprintFiles().Length} downloaded, {pool} in the large pool for this map size, listed again in {poolSeconds:F2}s from the size cache");
                }

                List<Pawn> defenders = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == settlement.Faction).ToList();
                float defenderPoints = defenders.Sum(p => p.kindDef.combatPower);
                List<Thing> owned = map.listerThings.AllThings.Where(t => t.def.category == ThingCategory.Building && t.Faction == settlement.Faction).ToList();
                List<Building_Turret> allTurrets = map.listerThings.AllThings.OfType<Building_Turret>().ToList();
                int mannable = owned.Count(t => t.TryGetComp<CompMannable>() != null);
                int turretOperators = map.lordManager.lords.Where(l => l.LordJob is LordJob_ManTurrets).Sum(l => l.ownedPawns.Count);
                sb.AppendLine($"defenders {defenders.Count} worth {defenderPoints:F0} combat power, faction buildings {owned.Count}, turrets {allTurrets.Count} (owned by the faction {allTurrets.Count(t => t.Faction == settlement.Faction)}), mannable {mannable}, turret operators {turretOperators}");
                sb.AppendLine($"powered buildings on: {owned.Count(t => t.TryGetComp<CompPowerTrader>()?.PowerOn == true)} of {owned.Count(t => t.TryGetComp<CompPowerTrader>() != null)}, doors {owned.Count(t => t is Building_Door)}, beds {owned.Count(t => t is Building_Bed)}");

                if (scaling)
                {
                    // 무리 생성기는 포인트를 다 쓰지 못할 수 있다. 바닐라 고정값(최대 1600)보다 확실히 많은지만 본다.
                    bool ok = points <= 3200f || defenderPoints >= points * 0.5f;
                    bad += ok ? 0 : 1;
                    sb.AppendLine($"{(ok ? "ok  " : "FAIL")} defenders scaled: {defenderPoints:F0} of {points:F0} points");
                }

                if (expectRuins)
                {
                    bool placed = RealRuinsBridge.LastPlacedFile != null && (placedBefore == null || owned.Count > 0);
                    CellRect rect = RealRuinsBridge.LastPlacedRect;
                    bool ok = placed && owned.Count > 0;
                    bad += ok ? 0 : 1;
                    sb.AppendLine($"{(ok ? "ok  " : "FAIL")} real ruins base: {RealRuinsBridge.LastPlacedFile ?? "none"} at {rect} ({rect.Width}x{rect.Height}), market value of items in it {rect.Cells.Where(c => c.InBounds(map)).SelectMany(c => c.GetThingList(map)).Where(t => t.def.category == ThingCategory.Item).Distinct().Sum(t => t.MarketValue * t.stackCount):F0}");
                }
                else if (ruins)
                {
                    sb.AppendLine("--   real ruins base not expected: mod inactive or no downloaded blueprints");
                }

                if (ruins && RealRuinsBridge.Available)
                {
                    bool ok = RealRuinsBridge.SkippedRuinScatters == skippedBefore + 1;
                    bad += ok ? 0 : 1;
                    CellRect baseRect = MapGenerator.TryGetVar(GenStep_Settlement.RectVarName, out CellRect settlementRect) ? settlementRect : RealRuinsBridge.LastPlacedRect;
                    CellRect around = baseRect.ExpandedBy(5);
                    int outside = map.listerThings.AllThings.Count(t => t.def.category == ThingCategory.Building && t.def.building != null && !t.def.building.isNaturalRock
                        && t.def.IsEdifice() && !around.Contains(t.Position));
                    sb.AppendLine($"{(ok ? "ok  " : "FAIL")} real ruins scatter skipped on the settlement map ({RealRuinsBridge.SkippedRuinScatters - skippedBefore} time), built edifices outside the base area: {outside}");
                }
            }
            catch (Exception e)
            {
                bad++;
                sb.AppendLine("FAIL: " + e);
            }

            try
            {
                if (map != null && Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.SettlementConquest))
                {
                    Faction defender = settlement.Faction;
                    foreach (Pawn pawn in map.mapPawns.SpawnedPawnsInFaction(defender).ToList())
                    {
                        pawn.Destroy();
                    }
                    int lettersBefore = Find.LetterStack.LettersListForReading.Count;
                    EnsureAssaultParticipant(map);
                    SettlementDefeatUtility.CheckDefeated(settlement);
                    ChoiceLetter_SettlementDefeated letter = Find.LetterStack.LettersListForReading.LastOrDefault() as ChoiceLetter_SettlementDefeated;
                    bool ok = settlement.Destroyed && map.Parent is DestroyedSettlement && letter != null && letter.ally == null
                        && Find.LetterStack.LettersListForReading.Count == lettersBefore + 1;
                    bad += ok ? 0 : 1;
                    sb.AppendLine($"{(ok ? "ok  " : "FAIL")} settlement defeated: one choice letter instead of the vanilla one");
                    if (letter != null)
                    {
                        sb.AppendLine($"--- {letter.Label}");
                        sb.AppendLine(letter.Text.ToString());
                        sb.AppendLine("options: " + string.Join(" | ", letter.Choices.Select(DescribeOption)));
                        sb.AppendLine("---");
                        int before = Find.WorldObjects.Settlements.Count(s => s.Faction == Faction.OfPlayer);
                        conquered = SettlementConquestUtility.Settle(letter);
                        int after = Find.WorldObjects.Settlements.Count(s => s.Faction == Faction.OfPlayer);
                        ok = conquered != null && conquered.Faction == Faction.OfPlayer && map.Parent == conquered && map.IsPlayerHome && after == before + 1
                            && !Find.LetterStack.LettersListForReading.Contains(letter);
                        bad += ok ? 0 : 1;
                        sb.AppendLine($"{(ok ? "ok  " : "FAIL")} settled in the defeated settlement: player settlements {before} -> {after} with a game limit of {Prefs.MaxNumberOfPlayerSettlements}");
                    }
                }
            }
            catch (Exception e)
            {
                bad++;
                sb.AppendLine("FAIL: " + e);
            }
            finally
            {
                TestRunner.ticking = false;
                if (map != null)
                {
                    Current.Game.DeinitAndRemoveMap(map, false);
                }
                if (conquered != null && !conquered.Destroyed)
                {
                    conquered.Destroy();
                }
            }

            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            foreach (IGrouping<string, string> group in errors.Concat(TestRunner.TickWarnings.Skip(warningsBefore)).GroupBy(m => m.Split('\n')[0]).Take(15))
            {
                sb.AppendLine($"log x{group.Count()}: {group.Key}");
            }

            bad += errors.Count;
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void RoofedScanning(StringBuilder sb)
        {
            if (!Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.RoofedScanning))
            {
                sb.AppendLine("skipped: feature not applied");
                return;
            }

            int bad = 0;
            foreach (string defName in new[] { "GroundPenetratingScanner", "LongRangeMineralScanner", "OrbitalScanner" })
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
                if (def == null)
                {
                    sb.AppendLine($"--   {defName}: not loaded");
                    continue;
                }

                bool placeBlocked = def.placeWorkers?.Contains(typeof(PlaceWorker_NotUnderRoof)) == true;
                bool ok = def.canBeUsedUnderRoof && !placeBlocked;
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {defName}: canBeUsedUnderRoof={def.canBeUsedUnderRoof} NotUnderRoof placeWorker={placeBlocked} placeWorkers=[{string.Join(", ", def.placeWorkers?.Select(t => t.Name) ?? Enumerable.Empty<string>())}]");
            }

            foreach (Map map in Find.Maps)
            {
                foreach (ThingWithComps thing in map.listerThings.AllThings.OfType<ThingWithComps>().Where(t => t.Faction == Faction.OfPlayer && RoofUtility.IsAnyCellUnderRoof(t)))
                {
                    CompScanner scanner = thing.GetComp<CompScanner>();
                    if (scanner != null)
                    {
                        AcceptanceReport report = scanner.CanUseNow;
                        bool ok = report.Accepted || report.Reason.NullOrEmpty() ||
                            (scanner is CompDeepScanner && !map.Biome.hasBedrock &&
                             report.Reason == "CannotUseScannerNoBedrock".Translate().ToString());
                        bad += ok ? 0 : 1;
                        sb.AppendLine($"{(ok ? "ok  " : "FAIL")} roofed {thing.def.defName} on {map}: CanUseNow={report.Accepted} {report.Reason}");
                    }
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        // "장착 중인 것 포함" 지시서는 어느 맵·캐러밴·중력부양선에 있든 모든 정착민의 무기·옷·소지품과 몸의 부품을 세야 한다.
        private static void InstalledParts(StringBuilder sb)
        {
            List<Pawn> colonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists;
            sb.AppendLine("colonists: " + string.Join(", ", colonists.GroupBy(p => p.MapHeld?.ToString() ?? (p.IsCaravanMember() ? "caravan" : "other")).Select(g => $"{g.Key}={g.Count()}")));
            int bad = 0;
            foreach (Map map in Find.Maps)
            {
                foreach (Bill_Production bill in map.listerThings.ThingsInGroup(ThingRequestGroup.PotentialBillGiver).OfType<IBillGiver>()
                    .SelectMany(g => g.BillStack.Bills).OfType<Bill_Production>())
                {
                    ThingDef product = bill.recipe.products.NullOrEmpty() ? null : bill.recipe.products[0].thingDef;
                    if (!bill.includeEquipped || bill.repeatMode != BillRepeatModeDefOf.TargetCount || product == null)
                    {
                        continue;
                    }

                    RecipeWorkerCounter counter = bill.recipe.WorkerCounter;
                    int installed = colonists.Sum(p => p.health.hediffSet.hediffs.Count(h => h.def.spawnThingOnRemoved == product));
                    int carriedElsewhere = colonists.Where(p => !(p.Spawned && p.Map == map))
                        .SelectMany(p => p.equipment.AllEquipmentListForReading.Cast<Thing>().Concat(p.apparel.WornApparel).Concat(p.inventory.innerContainer))
                        .Where(t => counter.CountValidThing(t, bill, product)).Sum(t => t.stackCount);
                    if (installed == 0 && carriedElsewhere == 0)
                    {
                        continue;
                    }

                    int counted = counter.CountProducts(bill);
                    bool ok = counted >= installed + carriedElsewhere;
                    bad += ok ? 0 : 1;
                    sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {map} {product.defName}: counted {counted}, installed on all colonists {installed}, carried by colonists elsewhere {carriedElsewhere}");
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad} bills undercount installed parts");
        }

        private static IEnumerable<Pawn> Colonists => PawnsFinder.AllMaps_FreeColonists.OrderBy(p => p.LabelShort);

        private static void Features_(StringBuilder sb)
        {
            List<string> all = Features.Groups.SelectMany(g => g.features).ToList();
            List<string> notApplied = all.Where(f => Features.Enabled(f) && !Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(f)).ToList();
            sb.AppendLine($"applied {Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Count} / enabled {all.Count(Features.Enabled)} / total {all.Count}");
            sb.AppendLine("enabled but NOT applied: " + (notApplied.Count == 0 ? "none" : string.Join(", ", notApplied)));
            sb.AppendLine("disabled: " + string.Join(", ", all.Where(f => !Features.Enabled(f))));
        }

        private static void GravshipNoRange(StringBuilder sb)
        {
            if (!global::Yuudong2Mod.Yuudong2Mod.AppliedFeatures.Contains(Features.GravshipNoRange) || !ModsConfig.OdysseyActive)
            {
                sb.AppendLine("skipped: feature not applied or Odyssey missing");
                return;
            }

            Map map = Find.AnyPlayerHomeMap;
            float link = DefDatabase<ThingDef>.GetNamed("GravFieldExtender").GetCompProperties<CompProperties_GravshipFacility>().maxDistance;
            bool anywhere = map.AllCells.Where((c, i) => i % 997 == 0).All(c => GravshipUtility.InsideFootprint(c, map));
            bool ok = link >= GravshipNoRangeUtility.LinkDistance && anywhere;
            sb.AppendLine($"{(ok ? "ok  " : "FAIL")} extender link distance {link}, every sampled cell counts as inside the footprint: {anywhere}");
            foreach (Building_GravEngine engine in map.listerThings.ThingsOfDef(ThingDefOf.GravEngine).OfType<Building_GravEngine>())
            {
                sb.AppendLine($"info: engine at {engine.Position}: valid substructure {engine.ValidSubstructure.Count} of {engine.AllConnectedSubstructure.Count} connected, support {engine.GetStatValue(StatDefOf.SubstructureSupport)}");
            }

            sb.AppendLine(ok ? "PASS" : "FAIL: 1");
        }

        private static void OrderToolsProbe(StringBuilder sb)
        {
            if (!OrderToolsUtility.Active)
            {
                sb.AppendLine(ModsConfig.IsActive(OrderToolsUtility.AllowToolPackageId) ? "skipped: AllowTool is active (run with -DropMods unlimitedhugs.allowtool)" : "skipped: feature not applied");
                return;
            }

            int bad = 0;
            void Check(bool ok, string text)
            {
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {text}");
            }

            Map map = Find.AnyPlayerHomeMap;
            int errorsBefore = TestRunner.TickErrors.Count;
            List<Designator> orders = DefDatabase<DesignationCategoryDef>.GetNamed("Orders").AllResolvedDesignators.ToList();
            Check(orders.Any(d => d is Designator_HaulUrgently) && orders.Any(d => d is Designator_FinishOff) && orders.Any(d => d is Designator_SelectSimilar) && orders.Any(d => d is Designator_StripMine),
                "orders menu has haul urgently, finish off, select similar and strip mine");
            Check(new Designator_Forbid().icon?.name == "forbid" && new Designator_Unforbid().icon?.name == "allow", "forbid and allow tools use the replaced icons");
            List<Designator> reverse = Find.ReverseDesignatorDatabase.AllDesignators;
            Check(reverse.Any(d => d is Designator_HaulUrgently) && reverse.Any(d => d is Designator_FinishOff) && reverse.Any(d => d is Designator_SelectSimilarReverse), "selected-thing buttons include the three tools");

            int kept = Find.Maps.Sum(m => m.designationManager.SpawnedDesignationsOfDef(OrderToolsUtility.HaulUrgently).Count());
            sb.AppendLine($"info: urgent-haul designations carried over from the save: {kept}");
            Pawn worker = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && !p.Drafted && p.Awake() && !p.InMentalState && !p.WorkTagIsDisabled(WorkTags.Violent)
                && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation));
            if (worker == null)
            {
                sb.AppendLine("skipped the rest: no free colonist");
                return;
            }

            WorkTypeDef haulPlus = DefDatabase<WorkTypeDef>.GetNamed("HaulingUrgent");
            sb.AppendLine($"info: {worker.LabelShort} work priorities: " + string.Join(", ", DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(d => d.index >= DefDatabase<WorkTypeDef>.DefCount - 6)
                .Select(d => $"{d.defName}={worker.workSettings.GetPriority(d)}")));
            List<string> fakeMods = LoadedModManager.RunningModsListForReading.Select(m => m.PackageId).ToList();
            fakeMods.Insert(Math.Min(3, fakeMods.Count), OrderToolsUtility.AllowToolPackageId);
            List<WorkTypeDef> order = WorkOrderMigration.OldOrder(fakeMods);
            DefMap<WorkTypeDef, int> fake = new DefMap<WorkTypeDef, int>();
            for (int i = 0; i < order.Count; i++)
            {
                fake[DefDatabase<WorkTypeDef>.AllDefsListForReading[i]] = i;
            }

            WorkOrderMigration.Remap(fake, order);
            bool remapped = true;
            for (int i = 0; i < order.Count; i++)
            {
                remapped &= fake[order[i]] == i;
            }

            int haulOld = order.IndexOf(haulPlus);
            Check(remapped && haulOld < haulPlus.index, $"work priorities saved with AllowTool move to the new order (Haul+ was slot {haulOld}, is now {haulPlus.index} of {order.Count})");
            Check(WorkOrderMigration.OldOrder(LoadedModManager.RunningModsListForReading.Select(m => m.PackageId).ToList()) == null, "a save made without AllowTool is left alone");

            IntVec3 spot = CellFinder.RandomClosewalkCellNear(worker.Position, map, 8, c => c.Standable(map) && c.GetFirstItem(map) == null && !c.Fogged(map) && map.haulDestinationManager.SlotGroupAt(c) == null);
            Thing steel = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Steel), spot, map);
            steel.stackCount = 5;
            steel.SetForbidden(true, false);
            Designator_HaulUrgently haul = new Designator_HaulUrgently();
            bool can = haul.CanDesignateThing(steel).Accepted;
            haul.DesignateThing(steel);
            List<Thing> urgent = GameComponent_OrderTools.Instance.UrgentHaulables(map);
            Check(can && OrderToolsUtility.Has(steel, OrderToolsUtility.HaulUrgently) && !steel.IsForbidden(Faction.OfPlayer) && urgent.Contains(steel), "haul urgently designates, unforbids and lists the thing");
            WorkGiver_Scanner hauler = (WorkGiver_Scanner)DefDatabase<WorkGiverDef>.GetNamed("HaulUrgently").Worker;
            Job haulJob = hauler.ShouldSkip(worker) ? null : hauler.JobOnThing(worker, steel);
            sb.AppendLine($"info: urgent haul job for {worker.LabelShort}: {haulJob?.def.defName ?? "none (no storage space for steel?)"}");
            map.designationManager.TryRemoveDesignationOn(steel, OrderToolsUtility.HaulUrgently);
            GameComponent_OrderTools.Instance.ForgetUrgent(map);

            Thing steel2 = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Steel), spot + new IntVec3(1, 0, 0), map, WipeMode.VanishOrMoveAside);
            try
            {
                Find.Selector.ClearSelection();
                Find.Selector.Select(steel, false, false);
                Designator_SelectSimilar similar = new Designator_SelectSimilar();
                similar.Reindex();
                similar.DesignateMultiCell(CellRect.CenteredOn(steel.Position, 3).Cells.Where(c => c.InBounds(map)));
                List<object> picked = Find.Selector.SelectedObjectsListForReading;
                Check(picked.Contains(steel2) && picked.All(o => o is Thing t && t.def == ThingDefOf.Steel), $"select similar picks only steel in the dragged area ({picked.Count} selected)");
                Find.Selector.ClearSelection();
            }
            catch (Exception e)
            {
                Check(false, "select similar threw: " + e.Message);
            }

            steel.Destroy();
            if (!steel2.Destroyed)
            {
                steel2.Destroy();
            }

            IntVec3 rock = map.AllCells.FirstOrDefault(c => !c.Fogged(map) && c.GetFirstMineable(map) != null && CellRect.CenteredOn(c, 3).Cells.All(x => x.InBounds(map) && x.GetFirstMineable(map) != null
                && map.designationManager.DesignationAt(x, DesignationDefOf.Mine) == null));
            if (rock.IsValid && rock != default)
            {
                GameComponent_OrderTools.Instance.stripSpacingX = 2;
                GameComponent_OrderTools.Instance.stripSpacingZ = 2;
                CellRect area = CellRect.CenteredOn(rock, 3);
                new Designator_StripMine().DesignateMultiCell(area.Cells);
                int marked = area.Cells.Count(c => map.designationManager.DesignationAt(c, DesignationDefOf.Mine) != null);
                int expected = area.Cells.Count(c => (c.x - area.minX) % 3 == 0 || (c.z - area.minZ) % 3 == 0);
                Check(marked == expected && marked < area.Area, $"strip mine marks the grid lines only: {marked} of {area.Area} cells (expected {expected})");
                foreach (IntVec3 c in area.Cells)
                {
                    map.designationManager.TryRemoveDesignation(c, DesignationDefOf.Mine);
                }

                GameComponent_OrderTools.Instance.stripSpacingX = 5;
                GameComponent_OrderTools.Instance.stripSpacingZ = 5;
            }
            else
            {
                sb.AppendLine("info: no solid 7x7 rock area, strip mine check skipped");
            }

            TestRunner.ticking = true;
            List<Pawn> held = HoldOthers(map, worker);
            Pawn animal = PawnGenerator.GeneratePawn(PawnKindDefOf.Thrumbo, null);
            GenSpawn.Spawn(animal, CellFinder.RandomClosewalkCellNear(worker.Position, map, 6), map);
            HealthUtility.DamageUntilDowned(animal);
            if (animal.Dead || !animal.Downed)
            {
                sb.AppendLine("info: test animal did not end up downed, finish off check skipped");
            }
            else
            {
                Designator_FinishOff finish = new Designator_FinishOff();
                Check(finish.CanDesignateThing(animal).Accepted, "a downed wild animal can be marked");
                finish.DesignateThing(animal);
                Job job = WorkGiver_FinishOff.Create().JobOnThing(worker, animal);
                Check(job != null && job.def == OrderToolsUtility.FinishOffJob, "a colonist gets the finish off job");
                if (job != null)
                {
                    worker.jobs.StopAll();
                    worker.jobs.StartJob(job, JobCondition.InterruptForced);
                    int ticks = 0;
                    for (; ticks < 1500 && !animal.Dead; ticks++)
                    {
                        Find.TickManager.DoSingleTick();
                    }

                    Check(animal.Dead && animal.Corpse != null && !animal.Corpse.IsForbidden(Faction.OfPlayer), $"the animal is dead after {ticks} ticks and its corpse is allowed");
                }
            }

            if (!animal.Dead && !animal.Destroyed)
            {
                animal.Destroy();
            }
            else if (animal.Corpse != null && !animal.Corpse.Destroyed)
            {
                animal.Corpse.Destroy();
            }

            worker.jobs.StopAll();
            worker.drafter.Drafted = true;
            GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
            bool gizmo = worker.GetGizmos().Any(g => g is Command_PartyHunt);
            settings.SetPartyHunting(worker, true);
            bool on = settings.IsPartyHunting(worker);
            worker.drafter.Drafted = false;
            Check(gizmo && on && !settings.IsPartyHunting(worker), "drafted hunt button shows while drafted and turns off on undraft");
            ReleaseOthers(held);
            TestRunner.ticking = false;

            List<string> errors = TestRunner.TickErrors.Skip(errorsBefore).ToList();
            Check(errors.Count == 0, $"errors: {errors.Count}{(errors.Count > 0 ? " - " + string.Join(" | ", errors.Take(3).Select(e => e.Split('\n')[0])) : "")}");
            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
        }

        private static void Surgery(StringBuilder sb)
        {
            GameComponent_SurgeryPlans plans = GameComponent_SurgeryPlans.Instance;
            if (plans == null)
            {
                sb.AppendLine("FAIL: GameComponent_SurgeryPlans missing");
                return;
            }

            sb.AppendLine($"presets: {string.Join(", ", plans.presets.Select(p => $"{p.label}({p.entries.Count})"))}");
            foreach (SurgeryPreset preset in plans.presets)
            {
                List<string> noIcon = preset.entries.Where(e => SurgeryPlanner.IconFor(e.hediff) == null).Select(e => e.hediff.defName).ToList();
                if (noIcon.Count > 0)
                {
                    sb.AppendLine($"WARN no icon in '{preset.label}': {string.Join(", ", noIcon)}");
                }
            }

            foreach (Pawn pawn in Colonists)
            {
                SurgeryPreset preset = plans.PresetFor(pawn);
                List<PlanStatus> statuses = SurgeryPlanner.Evaluate(pawn, preset);
                string counts = string.Join(" ", Enum.GetValues(typeof(PlanState)).Cast<PlanState>()
                    .Select(s => $"{s}={statuses.Count(x => x.state == s)}"));
                sb.AppendLine($"{pawn.LabelShort} [{pawn.def.defName}] plan={preset?.label ?? "-"} {counts}");
                foreach (IGrouping<string, PlanStatus> blocked in statuses.Where(s => s.state == PlanState.Blocked).GroupBy(s => s.reason))
                {
                    sb.AppendLine($"    blocked ({blocked.Key}): {string.Join(", ", blocked.Select(s => s.entry.hediff.defName + "@" + s.part.Label + PartHediffs(pawn, s.part)).Distinct())}");
                }
            }

            foreach (Pawn pawn in Colonists)
            {
                HealthSummary health = HealthSummary.Build(pawn);
                if (health.Any)
                {
                    sb.AppendLine($"health {pawn.LabelShort}: " + string.Join(" | ", Enum.GetValues(typeof(HealthColumn)).Cast<HealthColumn>()
                        .Where(c => health[c].Count > 0).Select(c => $"{c}: {string.Join(", ", health[c].Select(l => l.text))}")));
                }
            }

            Pawn patient = Colonists.FirstOrDefault(p => !p.health.hediffSet.HasHediff(DefDatabase<HediffDef>.GetNamed("Flu")));
            if (patient != null)
            {
                Hediff flu = patient.health.AddHediff(DefDatabase<HediffDef>.GetNamed("Flu"));
                flu.Severity = 0.4f;
                BodyPartRecord lung = patient.health.hediffSet.GetNotMissingParts().FirstOrDefault(x => x.def == BodyPartDefOf.Lung);
                Hediff cancer = lung == null ? null : patient.health.AddHediff(HediffDefOf.Carcinoma, lung);
                HealthSummary sick = HealthSummary.Build(patient);
                bool fluShown = sick[HealthColumn.Illness].Any(l => l.text.Contains(flu.LabelCap) && l.text.Contains("40%"));
                bool cancerShown = cancer == null || sick[HealthColumn.Illness].Any(l => l.text.Contains(lung.Label));
                sb.AppendLine($"{(fluShown && cancerShown ? "ok  " : "FAIL")} health overview lists flu progress with immunity and carcinoma with its part: {string.Join(", ", sick[HealthColumn.Illness].Select(l => l.text))}");
                patient.health.RemoveHediff(flu);
                if (cancer != null)
                {
                    patient.health.RemoveHediff(cancer);
                }
            }

            int tabBefore = plans.openTab;
            plans.openTab = 1;
            sb.AppendLine($"{(plans.openTab == 1 ? "ok  " : "FAIL")} the open tab is kept in the saved surgery plans");
            plans.openTab = tabBefore;
        }

        // 살아 있는 세이브에서는 다른 정착민이 시험용 물건을 먼저 집어 갈 수 있다. 시험하는 동안 소집해서 일을 못 하게 한다.
        private static List<Pawn> HoldOthers(Map map, Pawn tested)
        {
            List<Pawn> held = map.mapPawns.FreeColonistsSpawned.Where(p => p != tested && !p.Drafted && !p.Downed && p.drafter != null && p.Awake() && !p.InMentalState).ToList();
            foreach (Pawn pawn in held)
            {
                pawn.drafter.Drafted = true;
            }

            return held;
        }

        private static void ReleaseOthers(List<Pawn> held)
        {
            foreach (Pawn pawn in held)
            {
                if (pawn.drafter != null && !pawn.Dead)
                {
                    pawn.drafter.Drafted = false;
                }
            }
        }

        private static string PartHediffs(Pawn pawn, BodyPartRecord part)
        {
            List<string> names = pawn.health.hediffSet.hediffs.Where(h => h.Part == part).Select(h => h.def.defName).ToList();
            return names.Count == 0 ? "" : "{" + string.Join("+", names) + "}";
        }

        // 수면 효율은 상한(종족+유전자) 이하, 피로 누적 속도는 하한(종족+유전자+생체리듬 이식물) 이상, 상태 이상 피로 배율은 1 이상이어야 한다.
        private static void Sleep(StringBuilder sb)
        {
            Func<Pawn, StatDef, bool, float> limit = AccessTools.MethodDelegate<Func<Pawn, StatDef, bool, float>>(
                AccessTools.Method(AccessTools.TypeByName("Yuudong2Mod.SleepLimitsUtility"), "BaseAndGenes"));
            int bad = 0;
            foreach (Pawn pawn in Colonists)
            {
                float restRate = pawn.GetStatValue(StatDefOf.RestRateMultiplier);
                float fallFactor = pawn.GetStatValue(StatDefOf.RestFallRateFactor);
                float hediffFall = pawn.health.hediffSet.RestFallFactor;
                float rateCap = limit(pawn, StatDefOf.RestRateMultiplier, false);
                float fallFloor = limit(pawn, StatDefOf.RestFallRateFactor, true);
                bool ok = restRate <= rateCap + 0.001f && fallFactor >= fallFloor - 0.001f && hediffFall >= 0.999f;
                bad += ok ? 0 : 1;
                sb.AppendLine($"{(ok ? "ok  " : "FAIL")} {pawn.LabelShort} [{pawn.def.defName}] restRate={restRate:F2} (cap {rateCap:F2}) fallFactor={fallFactor:F2} (floor {fallFloor:F2}) hediffFall={hediffFall:F2}");
                if (!ok && bad == 1)
                {
                    StatDef stat = restRate > rateCap + 0.001f ? StatDefOf.RestRateMultiplier : StatDefOf.RestFallRateFactor;
                    sb.AppendLine($"    parts: {string.Join(", ", stat.parts?.Select(p => p.GetType().Name + "(" + p.priority + ")") ?? Enumerable.Empty<string>())}");
                    sb.AppendLine("    " + stat.Worker.GetExplanationFull(StatRequest.For(pawn), stat.toStringNumberSense, stat.Worker.GetValue(pawn)).Replace("\n", "\n    "));
                }
            }

            sb.AppendLine(bad == 0 ? "PASS" : $"FAIL: {bad} pawns out of limits");
        }
    }

    // 작업대 재료 내려놓기 두 단계만 돈다: 칸 고르기, 내려놓기(못 놓으면 칸 고르기로).
    public class JobDriver_IngredientPlaceTest : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return true;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            Toil find = Toils_JobTransforms.SetTargetToIngredientPlaceCell(TargetIndex.A, TargetIndex.B, TargetIndex.C);
            yield return find;
            yield return Toils_Haul.PlaceHauledThingInCell(TargetIndex.C, find, false);
        }
    }
}
