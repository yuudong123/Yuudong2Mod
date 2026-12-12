using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Yuudong2Mod
{
    // 바닐라 방문객 행동(머물다가 선물을 주고 떠남)을 따르되, 떠날 때는 맵 가장자리 대신 왕복선에 탄다.
    public class LordJob_ShuttleVisit : LordJob, IShuttleLordJob
    {
        private Faction faction;
        private IntVec3 chillSpot;
        private Thing shuttle;

        public LordJob_ShuttleVisit()
        {
        }

        public LordJob_ShuttleVisit(Faction faction, IntVec3 chillSpot, Thing shuttle)
        {
            this.faction = faction;
            this.chillSpot = chillSpot;
            this.shuttle = shuttle;
        }

        public bool Leaving => lord?.CurLordToil is LordToil_EnterShuttleOrLeave || lord?.CurLordToil is LordToil_ExitMap;

        public override StateGraph CreateGraph()
        {
            StateGraph graph = new StateGraph();
            LordToil_Travel travel = new LordToil_Travel(chillSpot);
            graph.StartingToil = travel;
            LordToil_DefendPoint stay = new LordToil_DefendPoint(chillSpot);
            graph.AddToil(stay);
            LordToil leave = LordJob_ShuttleTrade.LeaveToil(shuttle);
            graph.AddToil(leave);

            Transition arrived = new Transition(travel, stay);
            arrived.AddTrigger(new Trigger_Memo("TravelArrived"));
            graph.AddTransition(arrived);

            Transition done = new Transition(stay, leave);
            done.AddTrigger(new Trigger_TicksPassed(DebugSettings.instantVisitorsGift ? 0 : Rand.Range(8000, 22000)));
            done.AddPreAction(new TransitionAction_Message("VisitorsLeaving".Translate(faction.Name)));
            done.AddPreAction(new TransitionAction_CheckGiveGift());
            done.AddPreAction(new TransitionAction_Custom(() => LordJob_ShuttleTrade.InitiateLoading(shuttle, lord)));
            done.AddPostAction(new TransitionAction_WakeAll());
            graph.AddTransition(done);

            Transition flee = new Transition(stay, leave);
            flee.AddSource(travel);
            flee.AddTrigger(new Trigger_BecamePlayerEnemy());
            flee.AddTrigger(new Trigger_FractionPawnsLost(0.3f));
            flee.AddPreAction(new TransitionAction_Custom(() => LordJob_ShuttleTrade.InitiateLoading(shuttle, lord)));
            flee.AddPostAction(new TransitionAction_WakeAll());
            flee.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(flee);
            return graph;
        }

        public override void ExposeData()
        {
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref chillSpot, "chillSpot");
            Scribe_References.Look(ref shuttle, "shuttle");
        }
    }

    // 바닐라 상단 행동(이동, 머물며 거래, 공격받으면 방어)을 따르되, 떠날 때는 맵 가장자리 대신 왕복선에 탄다.
    // 바닐라의 "상단과 거래 중인 무리" 판정을 그대로 받도록 LordJob_TradeWithColony를 잇는다.
    public class LordJob_ShuttleTrade : LordJob_TradeWithColony, IShuttleLordJob
    {
        // 부모의 faction·chillSpot은 private이라 여기서도 따로 들고 따로 저장한다.
        private Faction faction;
        private IntVec3 chillSpot;
        private Thing shuttle;
        private List<Thing> ships = new List<Thing>();

        public LordJob_ShuttleTrade()
        {
        }

        public LordJob_ShuttleTrade(Faction faction, IntVec3 chillSpot, Thing shuttle, List<Thing> ships) : base(faction, chillSpot)
        {
            this.faction = faction;
            this.chillSpot = chillSpot;
            this.shuttle = shuttle;
            this.ships = ships;
        }

        public IEnumerable<Thing> Ships => ships ?? Enumerable.Empty<Thing>();

        // 상품을 실은 배의 칸(화물선 먼저, 화물선이 못 내렸을 때는 왕복선).
        public IEnumerable<ThingOwner> Holds()
        {
            if (ships == null)
            {
                yield break;
            }
            for (int i = 0; i < ships.Count; i++)
            {
                Thing ship = ships[i];
                CompTransporter transporter = ship == null || ship.Destroyed ? null : ship.TryGetComp<CompTransporter>();
                if (transporter != null)
                {
                    yield return transporter.innerContainer;
                }
            }
        }

        public IEnumerable<Thing> Goods()
        {
            foreach (ThingOwner hold in Holds())
            {
                for (int i = 0; i < hold.Count; i++)
                {
                    if (!(hold[i] is Pawn))
                    {
                        yield return hold[i];
                    }
                }
            }
        }

        public bool Leaving => lord?.CurLordToil is LordToil_EnterShuttleOrLeave || lord?.CurLordToil is LordToil_ExitMap;

        public override StateGraph CreateGraph()
        {
            Pawn trader = TraderCaravanUtility.FindTrader(lord);
            StateGraph graph = new StateGraph();
            LordToil_Travel travel = new LordToil_Travel(chillSpot);
            graph.StartingToil = travel;
            LordToil defend = DefendToil(null);
            graph.AddToil(defend);
            LordToil chill = DefendToil(chillSpot);
            graph.AddToil(chill);
            LordToil leave = LeaveToil(shuttle);
            graph.AddToil(leave);

            Transition harmed = new Transition(travel, defend);
            harmed.AddTrigger(new Trigger_PawnHarmed());
            harmed.AddPreAction(new TransitionAction_SetDefendTrader());
            harmed.AddPostAction(new TransitionAction_WakeAll());
            harmed.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(harmed);

            Transition calm = new Transition(defend, travel);
            calm.AddTrigger(new Trigger_TicksPassedWithoutHarm(1200));
            graph.AddTransition(calm);

            Transition arrived = new Transition(travel, chill);
            arrived.AddTrigger(new Trigger_Memo("TravelArrived"));
            graph.AddTransition(arrived);

            Transition done = new Transition(chill, leave);
            done.AddTrigger(new Trigger_TicksPassed(DebugSettings.instantVisitorsGift ? 0 : Rand.Range(27000, 45000)));
            done.AddPreAction(new TransitionAction_CheckGiveGift());
            done.AddPreAction(new TransitionAction_Message("Yuudong2.ShuttleTrader.Leaving".Translate(faction.Name)));
            done.AddPreAction(new TransitionAction_Custom(InitiateLoading));
            done.AddPostAction(new TransitionAction_WakeAll());
            graph.AddTransition(done);

            Transition dismissed = new Transition(chill, leave);
            dismissed.AddSource(travel);
            dismissed.AddTrigger(new Trigger_Custom(s => s.type == TriggerSignalType.Tick && ((trader?.mindState)?.traderDismissed ?? false)));
            dismissed.AddPreAction(new TransitionAction_Message("MessageTraderCaravanDismissed".Translate(faction.Name)));
            dismissed.AddPreAction(new TransitionAction_Custom(InitiateLoading));
            dismissed.AddPostAction(new TransitionAction_WakeAll());
            dismissed.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(dismissed);

            Transition flee = new Transition(chill, leave);
            flee.AddSources(travel, defend);
            flee.AddTrigger(new Trigger_ImportantTraderCaravanPeopleLost());
            flee.AddTrigger(new Trigger_BecamePlayerEnemy());
            flee.AddPreAction(new TransitionAction_Custom(InitiateLoading));
            flee.AddPostAction(new TransitionAction_WakeAll());
            flee.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(flee);
            return graph;
        }

        // 바닐라 상단의 "머물며 지키기" 단계는 internal이라 직접 만들 수 없다.
        private static readonly Type DefendTraderCaravanType = AccessTools.TypeByName("RimWorld.LordToil_DefendTraderCaravan");

        private static LordToil DefendToil(IntVec3? spot)
        {
            return spot.HasValue
                ? (LordToil)Activator.CreateInstance(DefendTraderCaravanType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { spot.Value }, null)
                : (LordToil)Activator.CreateInstance(DefendTraderCaravanType, true);
        }

        // 불러온 뒤 왕복선이 없어졌으면(부서짐) 배에 탈 수 없으니 맵을 떠나려 한다. 우주에서 막히면 방문 관리가 맵 밖으로 데려간다.
        public static LordToil LeaveToil(Thing shuttle)
        {
            return shuttle != null && !shuttle.Destroyed
                ? new LordToil_EnterShuttleOrLeave(shuttle, LocomotionUrgency.Walk)
                : (LordToil)new LordToil_ExitMap(LocomotionUrgency.Walk);
        }

        public static void InitiateLoading(Thing shuttle, Lord lord)
        {
            CompTransporter transporter = shuttle?.TryGetComp<CompTransporter>();
            if (transporter != null && shuttle.Spawned && !transporter.LoadingInProgressOrReadyToLaunch)
            {
                TransporterUtility.InitiateLoading(Gen.YieldSingle(transporter));
            }
            ShuttleTraderUtility.RequireLordPawns(shuttle, lord);
        }

        private void InitiateLoading()
        {
            InitiateLoading(shuttle, lord);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref faction, "shuttleFaction");
            Scribe_Values.Look(ref chillSpot, "shuttleChillSpot");
            Scribe_References.Look(ref shuttle, "shuttle");
            Scribe_Collections.Look(ref ships, "ships", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                ships ??= new List<Thing>();
                ships.RemoveAll(t => t == null);
            }
        }
    }
}
