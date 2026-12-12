using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Test
{
    // 게임을 -y2test로 켰을 때만 동작한다. 세이브(autostart)를 불러오면 틱을 돌리고, 검사 결과를 보고서로 남긴 뒤 게임을 끈다.
    // 옵션: -y2ticks=<틱 수>(기본 5000), -y2report=<보고서 경로>(기본 저장 폴더/Yuudong2Test.txt)
    [StaticConstructorOnStartup]
    public static class TestRunner
    {
        public static readonly bool Active = GenCommandLine.CommandLineArgPassed("y2test");
        public static readonly List<string> LoadErrors = new List<string>();
        public static readonly List<string> TickErrors = new List<string>();
        public static readonly List<string> TickWarnings = new List<string>();
        public static bool ticking;

        static TestRunner()
        {
            if (!Active)
            {
                return;
            }

            Harmony harmony = new Harmony("yuudong2.yuudong2test");
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Error), new[] { typeof(string) }), prefix: new HarmonyMethod(typeof(TestRunner), nameof(OnError)));
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Warning), new[] { typeof(string) }), prefix: new HarmonyMethod(typeof(TestRunner), nameof(OnWarning)));
            Log.Message("[Yuudong2Test] test mode on");
        }

        // -y2probes=insult-raid,quality-durability: 이름(공백은 -)이 맞는 검사만 돈다. 없으면 모두 돈다.
        public static readonly HashSet<string> OnlyProbes = GenCommandLine.TryGetCommandLineArg("y2probes", out string value) && !value.NullOrEmpty()
            ? new HashSet<string>(value.Split(',').Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0))
            : null;

        public static string ProbeKey(string name)
        {
            return name.Replace(' ', '-').ToLowerInvariant();
        }

        public static bool ProbeSelected(string name)
        {
            return OnlyProbes == null || OnlyProbes.Contains(ProbeKey(name));
        }

        public static int TicksToRun => GenCommandLine.TryGetCommandLineArg("y2ticks", out string value) && int.TryParse(value, out int n) ? n : 5000;

        public static string ReportPath => GenCommandLine.TryGetCommandLineArg("y2report", out string value) && !value.NullOrEmpty()
            ? value
            : Path.Combine(GenFilePaths.SaveDataFolderPath, "Yuudong2Test.txt");

        private static void OnError(string text)
        {
            // 바닐라 데이터에 아이·아기용 옷 텍스처가 없는 경우(예: Vacsuit_Child, Duster_Baby). 모드와 상관없는 잡음이라 세지 않는다.
            if (text.StartsWith("Failed to find any textures at Things/Pawn/Humanlike/Apparel/") && (text.Contains("_Child") || text.Contains("_Baby")))
            {
                return;
            }
            (ticking ? TickErrors : LoadErrors).Add(text);
            if (text.Contains("is not hauling anything"))
            {
                DescribeHauler(text);
            }
        }

        // "들고 있는 게 없다" 오류를 낸 폰의 일과 단계, 소지품을 기록한다.
        private static void DescribeHauler(string text)
        {
            try
            {
                foreach (Map map in Find.Maps)
                {
                    foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
                    {
                        if (!text.StartsWith(pawn.LabelShort + " "))
                        {
                            continue;
                        }
                        Verse.AI.Job job = pawn.CurJob;
                        Verse.AI.JobDriver driver = pawn.jobs?.curDriver;
                        var toils = HarmonyLib.Traverse.Create(driver).Field("toils").GetValue<List<Verse.AI.Toil>>();
                        string names = toils == null ? "?" : string.Join(",", toils.Select((t, i) => i + ":" + t.debugName));
                        HaulerNotes.Add($"{pawn.LabelShort}: job {job} driver {driver?.GetType().Name} toil {driver?.CurToilIndex} [{names}] A {job?.targetA} B {job?.targetB} C {job?.targetC} queueA {job?.targetQueueA?.Count} queueB {(job?.targetQueueB == null ? "-" : string.Join("/", job.targetQueueB.Select(t => t.Thing?.ToString() ?? t.ToString())))} count {job?.count} bill {job?.bill?.LabelCap} carried {pawn.carryTracker?.CarriedThing} inventory {string.Join(",", pawn.inventory.innerContainer.Select(t => t.ToString()))}");
                    }
                }
            }
            catch (Exception e)
            {
                HaulerNotes.Add("describe failed: " + e.Message);
            }
        }

        public static readonly List<string> HaulerNotes = new List<string>();

        private static void OnWarning(string text)
        {
            if (ticking)
            {
                TickWarnings.Add(text);
            }
        }
    }

    public class GameComponent_Yuudong2Test : GameComponent
    {
        private const int TicksPerFrame = 250;

        private bool loaded;
        private bool finished;
        private int ticksDone;
        private bool cutsceneStarted;
        private bool cutsceneEnded;
        private float cutsceneDeadline;
        private DateTime tickStart;

        public GameComponent_Yuudong2Test(Game game)
        {
        }

        public override void LoadedGame()
        {
            if (TestRunner.Active)
            {
                loaded = true;
            }
        }

        public override void GameComponentUpdate()
        {
            if (!loaded || finished || LongEventHandler.AnyEventNowOrWaiting)
            {
                return;
            }

            if (ticksDone == 0)
            {
                TestRunner.ticking = true;
                tickStart = DateTime.UtcNow;
            }

            int target = TestRunner.TicksToRun;
            for (int i = 0; i < TicksPerFrame && ticksDone < target; i++)
            {
                Find.TickManager.DoSingleTick();
                ticksDone++;
            }

            if (ticksDone >= target)
            {
                if (!cutsceneStarted)
                {
                    cutsceneStarted = true;
                    cutsceneDeadline = UnityEngine.Time.realtimeSinceStartup + 90f;
                    if (TestRunner.ProbeSelected("enemy gravship") && Probes.BeginGravshipCutscene())
                    {
                        return;
                    }
                }
                else if (!cutsceneEnded)
                {
                    bool running = Yuudong2Mod.EnemyGravshipLanding.Active;
                    if (running && UnityEngine.Time.realtimeSinceStartup < cutsceneDeadline)
                    {
                        return;
                    }

                    cutsceneEnded = true;
                    Probes.EndGravshipCutscene(running);
                }

                finished = true;
                TestRunner.ticking = false;
                WriteReport((DateTime.UtcNow - tickStart).TotalSeconds);
                Root.Shutdown();
            }
        }

        private void WriteReport(double seconds)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Yuudong2Mod test report");
            sb.AppendLine($"ticks: {ticksDone} in {seconds:F1}s ({(seconds > 0 ? ticksDone / seconds : 0):F0} TPS), game tick now {Find.TickManager.TicksGame}");
            sb.AppendLine();
            Section(sb, "load errors", TestRunner.LoadErrors);
            Section(sb, "errors while ticking", TestRunner.TickErrors);
            Section(sb, "warnings while ticking", TestRunner.TickWarnings);
            // 잘못 적은 검사 이름은 아무것도 돌지 않아 깨끗한 보고서처럼 보이므로 실패로 적는다.
            foreach (string unknown in TestRunner.OnlyProbes?.Where(k => !Probes.All.Any(p => TestRunner.ProbeKey(p.Item1) == k)) ?? Enumerable.Empty<string>())
            {
                sb.AppendLine($"FAIL: unknown probe {unknown}");
            }
            foreach ((string name, Action<StringBuilder> probe) in Probes.All)
            {
                if (!TestRunner.ProbeSelected(name))
                {
                    continue;
                }
                sb.AppendLine("## " + name);
                Log.Message("[Yuudong2Test] probe " + name);
                int before = TestRunner.TickErrors.Count;
                TestRunner.ticking = true;
                try
                {
                    probe(sb);
                }
                catch (Exception e)
                {
                    sb.AppendLine("PROBE FAILED: " + e);
                }
                finally
                {
                    TestRunner.ticking = false;
                }
                if (TestRunner.TickErrors.Count != before)
                    Section(sb, "errors during " + name, TestRunner.TickErrors.Skip(before).ToList());

                sb.AppendLine();
            }

            if (TestRunner.HaulerNotes.Count > 0)
            {
                Section(sb, "hauler notes", TestRunner.HaulerNotes);
            }

            string path = TestRunner.ReportPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Log.Message("[Yuudong2Test] report written: " + path);
        }

        // 같은 메시지는 한 번만, 횟수와 함께 적는다. 스택 트레이스는 첫 줄 몇 개만 남긴다.
        private static void Section(StringBuilder sb, string title, List<string> messages)
        {
            sb.AppendLine($"## {title}: {messages.Count}");
            foreach (IGrouping<string, string> group in messages.GroupBy(m => m).OrderByDescending(g => g.Count()).Take(30))
            {
                string[] lines = group.Key.Split('\n');
                sb.AppendLine($"- x{group.Count()} {string.Join("\n    ", lines.Take(6)).TrimEnd()}");
            }

            sb.AppendLine();
        }
    }
}
