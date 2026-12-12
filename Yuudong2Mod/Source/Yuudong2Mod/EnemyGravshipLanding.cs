using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    public class PawnsArrivalModeWorker_GravshipLanding : PawnsArrivalModeWorker
    {
        public override void Arrive(List<Pawn> pawns, IncidentParms parms)
        {
            Map map = (Map)parms.target;
            List<IntVec3> cells = EnemyGravshipUtility.BoardingCells(map, EnemyGravshipUtility.lastShipCells);
            foreach (Pawn pawn in pawns)
            {
                IntVec3 cell = cells.Count > 0 ? cells.RandomElement() : CellFinder.RandomClosewalkCellNear(parms.spawnCenter, map, 8);
                GenSpawn.Spawn(pawn, cell, map, parms.spawnRotation);
            }
        }

        public override bool TryResolveRaidSpawnCenter(IncidentParms parms)
        {
            return parms.spawnCenter.IsValid;
        }
    }

    // 바닐라 중력선 착륙 컷신을 적의 배에 그대로 쓴다. 바닐라 컨트롤러의 캡처·렌더러·소리를 빌려 쓰고, 끝날 때만 우리 마무리로 바꾼다.
    public static class EnemyGravshipLanding
    {
        private const float TimeoutSeconds = 60f;

        private static readonly Type Controller = typeof(WorldComponent_GravshipController);
        private static readonly FieldInfo CutsceneFlag = AccessTools.Field(Controller, "cutsceneInProgress");
        private static readonly MethodInfo RegenerateMask = AccessTools.Method(Controller, "RegenerateGravshipMask");
        private static readonly MethodInfo ResetCutscene = AccessTools.Method(Controller, "ResetCutscene");
        private static readonly int BackgroundTex = Shader.PropertyToID("_BackgroundTex");

        private static Map map;
        private static ShipDesign design;
        private static IntVec3 root;
        private static Faction faction;
        private static Action<Building_GravEngine> onLanded;
        private static Building_GravEngine engine;
        private static Building_GravEngine previousMaskEngine;
        private static bool placed;
        private static float startedAt;

        public static string lastMode = "";
        public static string stage = "";

        private static Building_GravEngine wholeShipEngine;

        public static bool Active { get; private set; }

        private static Traverse Fields => Traverse.Create(Find.GravshipController);

        private static string CutsceneBlocker()
        {
            WorldComponent_GravshipController controller = Find.GravshipController;
            if (!Prefs.GravshipCutscenes)
            {
                return "gravship cutscenes are off in the game options";
            }
            if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing || controller == null)
            {
                return "game not in play";
            }
            if (WorldComponent_GravshipController.CutsceneInProgress || controller.IsGravshipTravelling || controller.LandingAreaConfirmationInProgress)
            {
                return "the player's gravship is flying or landing";
            }
            if (LongEventHandler.AnyEventNowOrWaiting)
            {
                return "a loading screen is up";
            }
            if (CutsceneFlag == null || RegenerateMask == null || ResetCutscene == null)
            {
                return "the game's landing code changed";
            }
            return null;
        }

        public static bool HoldsSubstructure(Building_GravEngine candidate) => wholeShipEngine != null && candidate == wholeShipEngine;

        // 엔진이 받칠 수 있는 칸보다 큰 배도 통째로 찍히게, 컷신 동안만 이어진 하부 구조 전체를 유효한 것으로 둔다.
        private static void HoldWholeShip()
        {
            HashSet<IntVec3> all = engine.AllConnectedSubstructureNoRegen;
            HashSet<IntVec3> valid = engine.ValidSubstructureNoRegen;
            if (valid.Count < all.Count)
            {
                valid.UnionWith(all);
                wholeShipEngine = engine;
            }
        }

        private static void ReleaseWholeShip()
        {
            Building_GravEngine held = wholeShipEngine;
            wholeShipEngine = null;
            held?.ForceSubstructureDirty();
        }

        public static void Begin(Map target, ShipDesign ship, IntVec3 at, Faction owner, bool cutscene, Action<Building_GravEngine> landed)
        {
            map = target;
            design = ship;
            root = at;
            faction = owner;
            onLanded = landed;
            engine = null;
            placed = false;
            string blocker = cutscene ? CutsceneBlocker() : "turned off in the mod settings";
            if (blocker != null)
            {
                lastMode = $"instant ({blocker})";
                PlaceNow();
                Complete();
                return;
            }

            lastMode = "cutscene";
            stage = "start";
            Active = true;
            startedAt = Time.realtimeSinceStartup;
            Guard(StartCutscene);
        }

        // 중력장 확장기와 추진기는 플레이어 엔진에만 반응한다. 컷신 동안은 배를 플레이어 것으로 지어 바닐라 계산을 그대로 쓰고, 끝날 때 원래 세력에게 넘긴다. 그동안 틱은 멈춰 있다.
        private static void PlaceNow()
        {
            if (!placed)
            {
                placed = true;
                engine = EnemyGravshipUtility.Place(map, design, root, Active ? Faction.OfPlayer : faction);
            }
        }

        private static void Complete()
        {
            Action<Building_GravEngine> landed = onLanded;
            Building_GravEngine made = engine;
            EnemyGravshipUtility.GiveShipTo(faction);
            MultiGravshipUtility.Relink(map);
            onLanded = null;
            map = null;
            design = null;
            faction = null;
            engine = null;
            landed?.Invoke(made);
        }

        private static void Guard(Action step)
        {
            try
            {
                step();
            }
            catch (Exception e)
            {
                Log.Error("[Yuudong2Mod] enemy gravship cutscene failed, landing without it: " + e);
                lastMode = "instant (cutscene failed)";
                Abort();
            }
        }

        private static bool Transparent(BiomeDef biome) => biome == BiomeDefOf.Space || biome == BiomeDefOf.Orbit;

        private static Material ControllerMaterial(string name) => (Material)AccessTools.Field(Controller, name).GetValue(null);

        private static void StartCutscene()
        {
            Traverse fields = Fields;
            List<IntVec3> cells = design.cells.Select(c => root + c).ToList();
            CellRect shipRect = CellRect.FromCellList(cells);
            CellRect curtain = shipRect.ExpandedBy(15);
            fields.Field("map").SetValue(map);
            fields.Field("gravship").SetValue(null);
            fields.Field("isTakeoff").SetValue(false);
            fields.Field("isPollutedLanding").SetValue(false);
            fields.Field("terrainCurtainBounds").SetValue(curtain);
            CutsceneFlag.SetValue(null, true);
            CameraJumper.TryJump(new GlobalTargetInfo(shipRect.CenterCell, map), CameraJumper.MovementMode.Cut);
            Find.ScreenshotModeHandler.Active = true;
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
            {
                if (curtain.Contains(pawn.Position))
                {
                    pawn.pather.ResetToCurrentPosition();
                }
            }

            WorldComponent_GravshipController.DestroyTreesAroundSubstructure(map, new HashSet<IntVec3>(cells));
            if (Transparent(map.Biome))
            {
                GravshipCapturer.CaptureWorldSkybox(skybox => Guard(() =>
                {
                    GravshipRenderer.MatTerrainCurtain.SetTexture(BackgroundTex, skybox);
                    PanThenCapture(curtain);
                }));
            }
            else
            {
                PanThenCapture(curtain);
            }
        }

        private static void PanThenCapture(CellRect curtain)
        {
            CameraDriver camera = Find.CameraDriver;
            if (camera.config.gravshipPanOnCutsceneStart)
            {
                camera.PanToMapLocAndSize(curtain.CenterVector3, camera.config.sizeRange.max, 1f, () => Guard(() => CaptureTerrain(curtain)));
            }
            else
            {
                CaptureTerrain(curtain);
            }
        }

        private static void CaptureTerrain(CellRect curtain)
        {
            stage = "terrain capture";
            Traverse fields = Fields;
            Material shadowMaterial = ControllerMaterial("GravshipShadowMaskTerrainCurtain");
            fields.Field("terrainCurtainIndoorMask").SetValue(SectionLayer_IndoorMask.BakeGravshipIndoorMesh(map, curtain, curtain.Area, ControllerMaterial("IndoorMaskTerrainCurtain"), curtain.CenterVector3));
            LayerSubMesh shadowMask = Transparent(map.Biome)
                ? SectionLayer_GravshipMask.BakeGravshipShadowMask(map, shadowMaterial, curtain)
                : SectionLayer_GravshipMask.BakeDummyShadowMask(shadowMaterial, curtain.CenterVector3 + Vector3.up * AltitudeLayer.MetaOverlays.AltitudeFor(), curtain.Width, curtain.Height);
            GravshipCapturer capturer = fields.Field("gravshipCapturer").GetValue<GravshipCapturer>();
            capturer.BeginTerrainRender(curtain, terrainCapture => Guard(() =>
            {
                Fields.Field("terrainCapture").SetValue(terrainCapture);
                Fields.Field("forceDrawTerrainCurtain").SetValue(true);
                LongEventHandler.QueueLongEvent(() => Guard(PlaceForCapture), "PreparingForLanding", false, null, true, false, () => Guard(() => CaptureShip(shadowMask)));
            }));
        }

        private static void PlaceForCapture()
        {
            stage = "placing";
            previousMaskEngine = SectionLayer_GravshipMask.Engine;
            SectionLayer_GravshipMask.OverrideMode = SectionLayer_GravshipMask.MaskOverrideMode.Gravship;
            PlaceNow();
            if (engine == null)
            {
                return;
            }

            HoldWholeShip();
            SectionLayer_GravshipMask.Engine = engine;
            RegenerateMask.Invoke(Find.GravshipController, null);
        }

        private static void CaptureShip(LayerSubMesh shadowMask)
        {
            if (!Active)
            {
                return;
            }

            if (engine == null)
            {
                lastMode = "instant (the ship's engine could not be placed)";
                Abort();
                return;
            }

            stage = "ship capture";
            Building_GravEngine made = engine;
            Map landingMap = map;
            Traverse fields = Fields;
            Gravship ship = MakeRenderShip(made);
            Find.ScreenshotModeHandler.Active = true;
            fields.Field("gravship").SetValue(ship);
            fields.Field("gravshipRenderer").GetValue<GravshipRenderer>().Init(landingMap);
            fields.Field("gravshipCapturer").GetValue<GravshipCapturer>().BeginGravshipRender(made, capture => Guard(() =>
            {
                Traverse now = Fields;
                HashSet<IntVec3> valid = capture.engine.ValidSubstructure;
                ship.capture = capture;
                ship.bakedIndoorMasks.Clear();
                ship.bakedIndoorMasks.Add(SectionLayer_IndoorMask.BakeGravshipIndoorMesh(landingMap, valid, valid.Count, ControllerMaterial("IndoorMaskGravship"), capture.captureCenter));
                ship.bakedIndoorMasks.AddRange(SectionLayer_GravshipHull.BakeGravshipIndoorMesh(landingMap, capture.captureBounds, capture.captureCenter));
                now.Field("terrainCurtainShadowMask").SetValue(shadowMask);
                SectionLayer_GravshipMask.OverrideMode = SectionLayer_GravshipMask.MaskOverrideMode.None;
                RegenerateMask.Invoke(Find.GravshipController, null);
                now.Field("forceDrawTerrainCurtain").SetValue(false);
                stage = "descending";
                now.Field("timeLeft").SetValue(10f);
                Find.CameraDriver.shaker.DoShake(0.2f, 120);
                Vector3 enginePos = made.Position.ToVector3();
                now.Field("gravshipRenderer").GetValue<GravshipRenderer>().BeginCutscene(ship, enginePos + ship.engineToCenter, enginePos, Rot4.North);
                now.Field("gravshipAudio").GetValue<GravshipAudio>().BeginLanding();
            }));
        }

        // 렌더러가 읽는 값만 채운 Gravship. 세계 지도에 올리지 않고 컷신이 끝나면 버린다.
        private static Gravship MakeRenderShip(Building_GravEngine made)
        {
            Gravship ship = (Gravship)Activator.CreateInstance(typeof(Gravship), true);
            Traverse fields = Traverse.Create(ship);
            Dictionary<Thing, PositionData> thrusters = fields.Field("thrusters").GetValue<Dictionary<Thing, PositionData>>();
            List<IntVec3> extenders = fields.Field("gravFieldExtenderPositions").GetValue<List<IntVec3>>();
            fields.Field("engine").SetValue(made);
            HashSet<IntVec3> valid = made.ValidSubstructure;
            Building console = null;
            foreach (IntVec3 c in valid)
            {
                foreach (Thing thing in made.Map.thingGrid.ThingsListAtFast(c))
                {
                    if (thing.Position != c)
                    {
                        continue;
                    }

                    IntVec3 offset = c - made.Position;
                    if (thing.TryGetComp(out CompGravshipThruster thruster) && thruster.CanBeActive && !thrusters.ContainsKey(thing))
                    {
                        thrusters.Add(thing, new PositionData(offset, thing.Rotation));
                        ship.launchDirection += thing.Rotation.AsIntVec3 * thruster.Props.directionInfluence;
                    }

                    if (thing.def == ThingDefOf.GravFieldExtender)
                    {
                        extenders.Add(offset);
                    }

                    if (thing.def == ThingDefOf.PilotConsole)
                    {
                        console = (Building)thing;
                    }
                }
            }

            if (ship.launchDirection == IntVec3.Zero)
            {
                ship.launchDirection = console != null ? console.Rotation.AsIntVec3 : IntVec3.North;
            }

            ship.originalPosition = made.Position;
            ship.engineToCenter = CellRect.FromCellList(valid).CenterVector3 - made.Position.ToVector3();
            return ship;
        }

        // 바닐라 LandingEnded 대신 부른다. 플레이어 배의 착륙 뒤처리(착륙 사고, 시나리오 알림, 여행 중인 배 지우기)는 하지 않는다.
        public static void Finish()
        {
            WorldComponent_GravshipController controller = Find.GravshipController;
            Traverse fields = Fields;
            if (engine != null && engine.Spawned)
            {
                SectionLayer_GravshipMask.Engine = engine;
                SectionLayer_GravshipMask.OverrideMode = SectionLayer_GravshipMask.MaskOverrideMode.Gravship;
                RegenerateMask.Invoke(controller, null);
            }

            SectionLayer_GravshipMask.OverrideMode = SectionLayer_GravshipMask.MaskOverrideMode.None;
            SectionLayer_GravshipMask.Engine = previousMaskEngine;
            previousMaskEngine = null;
            fields.Field("terrainCapture").SetValue(null);
            fields.Field("gravship").SetValue(null);
            fields.Field("terrainCurtainIndoorMask").SetValue(null);
            fields.Field("terrainCurtainShadowMask").SetValue(null);
            fields.Field("forceDrawTerrainCurtain").SetValue(false);
            fields.Field("map").SetValue(null);
            Find.CameraDriver.shaker.StopAllShaking();
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            ResetCutscene.Invoke(controller, null);
            stage = stage == "descending" ? "finished" : "stopped at " + stage;
            Active = false;
            ReleaseWholeShip();
            Complete();
        }

        private static void Abort()
        {
            if (!Active)
            {
                return;
            }

            PlaceNow();
            Finish();
        }

        public static void Update()
        {
            if (Active && Time.realtimeSinceStartup - startedAt > TimeoutSeconds)
            {
                Log.Error("[Yuudong2Mod] enemy gravship cutscene did not finish in time, landing without it.");
                lastMode = "instant (cutscene timed out)";
                Abort();
            }
        }
    }

    public class GameComponent_EnemyGravship : GameComponent
    {
        internal readonly List<Thing> placedThings = new List<Thing>();

        public GameComponent_EnemyGravship(Game game)
        {
        }

        public override void FinalizeInit()
        {
            if (EnemyGravshipUtility.Active)
            {
                EnemyGravshipUtility.lastSource = null;
                ShipLibrary.EnsureScanStarted();
                MultiGravshipUtility.RelinkAllMaps();
            }
        }

        public override void GameComponentUpdate()
        {
            EnemyGravshipLanding.Update();
        }
    }

    // 맵에 중력 엔진이 둘 이상이면 한 엔진의 하부 구조를 계산하다가 확장기를 거쳐 다른 엔진의 계산이 끼어들고, 바닐라가 "Nested FloodFill" 오류를 낸다.
    // 끼어든 쪽은 이번에는 이전 결과를 쓰고, 다음에 따로 계산한다.
    [HarmonyPatchCategory(Features.EnemyGravship)]
    [HarmonyPatch(typeof(Building_GravEngine), "UpdateSubstructureIfNeeded")]
    internal static class Building_GravEngine_UpdateSubstructureIfNeeded_EnemyGravship_Patch
    {
        private static int depth;

        private static bool Prefix(Building_GravEngine __instance, out bool __state)
        {
            __state = false;
            if (EnemyGravshipLanding.HoldsSubstructure(__instance))
            {
                return false;
            }

            if (depth > 0 && __instance.substructureDirty)
            {
                return false;
            }

            __state = true;
            depth++;
            return true;
        }

        private static void Finalizer(bool __state)
        {
            if (__state)
            {
                depth--;
            }
        }
    }

    [HarmonyPatchCategory(Features.EnemyGravship)]
    [HarmonyPatch(typeof(WorldComponent_GravshipController), "LandingEnded")]
    internal static class WorldComponent_GravshipController_LandingEnded_EnemyGravship_Patch
    {
        private static bool Prefix()
        {
            if (!EnemyGravshipLanding.Active)
            {
                return true;
            }

            EnemyGravshipLanding.Finish();
            return false;
        }
    }

    [HarmonyPatchCategory(Features.EnemyGravship)]
    [HarmonyPatch(typeof(IncidentWorker_RaidEnemy), "TryExecuteWorker")]
    internal static class IncidentWorker_RaidEnemy_TryExecuteWorker_EnemyGravship_Patch
    {
        private static bool Prefix(IncidentWorker_RaidEnemy __instance, IncidentParms parms, ref bool __result)
        {
            Yuudong2Settings settings = Yuudong2Settings.Current;
            if (!EnemyGravshipUtility.Eligible(__instance, parms) || !Rand.Chance(settings.enemyGravshipChance / 100f))
            {
                return true;
            }

            if (!EnemyGravshipUtility.TryStartRaid(__instance, parms, settings.enemyGravshipCutscene))
            {
                return true;
            }

            __result = true;
            return false;
        }
    }
}
