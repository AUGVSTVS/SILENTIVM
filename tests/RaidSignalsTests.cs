// Checks for Arena match-end detection and unchanged Escape from Tarkov raid detection.
// Build and run on Windows with:  powershell -ExecutionPolicy Bypass -File .\tests\run.ps1
// C# 5, so this file compiles with the same compiler as SILENTIVM.

using System;
using Silentivm;

class RaidSignalsTests
{
    static int failed;

    static void Check(bool ok, string name)
    {
        if (ok) return;
        Console.WriteLine("FAIL " + name);
        failed++;
    }

    static string Life(string ts, string msg)
    {
        return ts + "|0.6.3.0.49246|Info|lifecycle|" + msg;
    }

    static string App(string ts, string msg)
    {
        return ts + "|0.16.1.0.34861|Info|application|" + msg;
    }

    class Step
    {
        public string Line;
        public bool Lifecycle;
        public Step(string line, bool lifecycle) { Line = line; Lifecycle = lifecycle; }
    }

    // Same decisions Watcher makes: application lines through the raid classifier,
    // Arena lifecycle lines through the match classifier. One -1 is one audio restore
    // for Fade & Mute, Fade & Pause, Duck Volume, and Pause Media.
    static void Replay(Step[] steps, out int starts, out int ends, out bool inRaid)
    {
        inRaid = false;
        starts = 0;
        ends = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            int c = steps[i].Lifecycle
                ? RaidSignals.ClassifyArenaLifecycle(steps[i].Line, ref inRaid)
                : RaidSignals.ClassifyApplication(steps[i].Line, ref inRaid);
            if (c == 1) starts++;
            else if (c == -1) ends++;
        }
    }

    static void EftRaidIsUnchanged()
    {
        bool inRaid = false;
        Check(RaidSignals.ClassifyApplication("short", ref inRaid) == 0, "eft ignores a short line");
        Check(!inRaid, "eft short line stays out of raid");

        string menuGc = App("2026-12-18 12:00:00.000", "GC mode switched to Enabled");
        Check(RaidSignals.ClassifyApplication(menuGc, ref inRaid) == 0, "eft GC in the menu is not a raid end");
        Check(!inRaid, "eft still out of raid after menu GC");

        string start = App("2026-12-18 12:01:00.000", "GameStarted:");
        Check(RaidSignals.ClassifyApplication(start, ref inRaid) == 1, "eft GameStarted starts the raid");
        Check(inRaid, "eft in raid after GameStarted");
        Check(RaidSignals.ClassifyApplication(start, ref inRaid) == 0, "eft second GameStarted is not another start");
        Check(inRaid, "eft stays in raid");

        string matchEnd = Life("2026-12-18 12:05:00.000", "GameplayState: MatchEnd");
        Check(RaidSignals.ClassifyApplication(matchEnd, ref inRaid) == 0, "eft application classifier ignores Arena MatchEnd");
        Check(inRaid, "eft still in raid after an Arena lifecycle line");

        string end = App("2026-12-18 12:40:00.000", "GC mode switched to Enabled");
        Check(RaidSignals.ClassifyApplication(end, ref inRaid) == -1, "eft GC while in raid ends it");
        Check(!inRaid, "eft out of raid");
        Check(RaidSignals.ClassifyApplication(end, ref inRaid) == 0, "eft GC after the raid does not end again");
    }

    static void ArenaMatchEndIsTheOverallMatch()
    {
        // BlastGang / TeamFight: several rounds, a reconnect queue between them, then the match.
        Step[] blast = new Step[]
        {
            new Step(Life("2026-12-18 16:52:23.441", "ApplicationState: Idle"), true),
            new Step(Life("2026-12-18 16:53:11.175", "ApplicationState: Matching"), true),
            new Step(App("2026-12-18 16:54:00.500", "GameStarted:"), false),
            new Step(Life("2026-12-18 16:54:00.733", "ApplicationState: Gameplay"), true),
            new Step(Life("2026-12-18 16:54:01.000", "GameplayState: Running"), true),
            new Step(Life("2026-12-18 16:54:35.000", "GameplayState: Dead"), true),
            new Step(Life("2026-12-18 16:54:40.000", "GameplayState: Finished"), true),
            new Step(Life("2026-12-18 16:54:41.000", "ApplicationState: Matching"), true),
            new Step(Life("2026-12-18 16:54:50.000", "GameplayState: Running"), true),
            new Step(Life("2026-12-18 16:55:10.000", "GameplayState: Finished"), true),
            new Step(Life("2026-12-18 16:55:20.000", "GameplayState: Running"), true),
            new Step(Life("2026-12-18 17:01:30.184", "GameplayState: MatchEnd"), true),
            new Step(Life("2026-12-18 17:01:50.733", "ApplicationState: Idle"), true),
            new Step(Life("2026-12-18 17:02:10.000", "ApplicationState: Matching"), true),
        };
        int starts, ends;
        bool inRaid;
        Replay(blast, out starts, out ends, out inRaid);
        Check(starts == 1, "arena match starts once");
        Check(ends == 1, "arena match ends once, on MatchEnd, for every audio mode");
        Check(!inRaid, "arena is out of match after MatchEnd");

        bool open = true;
        string finished = Life("2026-12-18 16:54:40.000", "GameplayState: Finished");
        Check(RaidSignals.ClassifyArenaLifecycle(finished, ref open) == 0, "Finished is a round, not the match");
        Check(open, "still in the match after Finished");

        string matching = Life("2026-12-18 16:54:41.000", "ApplicationState: Matching");
        Check(RaidSignals.ClassifyArenaLifecycle(matching, ref open) == 0, "Matching between rounds does not end the match");
        Check(open, "still in the match after a reconnect queue");

        string dead = Life("2026-12-18 16:54:35.000", "GameplayState: Dead");
        Check(RaidSignals.ClassifyArenaLifecycle(dead, ref open) == 0, "a death does not end the match");

        string running = Life("2026-12-18 16:54:50.000", "GameplayState: Running");
        Check(RaidSignals.ClassifyArenaLifecycle(running, ref open) == 0, "the next round starting does not end the match");

        string end = Life("2026-12-18 17:01:30.184", "GameplayState: MatchEnd");
        Check(RaidSignals.LifecycleMessage(end) == "GameplayState: MatchEnd", "log names the MatchEnd token");
        Check(RaidSignals.ClassifyArenaLifecycle(end, ref open) == -1, "MatchEnd ends the open match");
        Check(!open, "match closed");
        Check(RaidSignals.ClassifyArenaLifecycle(Life("2026-12-18 17:01:50.733", "ApplicationState: Idle"), ref open) == 0, "Idle after MatchEnd is not a second end");
    }

    static void LeavingToTheMenuStillEnds()
    {
        bool inRaid = false;
        Check(RaidSignals.ClassifyApplication(App("2026-12-18 18:03:49.000", "GameStarted:"), ref inRaid) == 1, "leave-match starts");
        string idle = Life("2026-12-18 18:10:00.000", "ApplicationState: Idle");
        Check(RaidSignals.ClassifyArenaLifecycle(idle, ref inRaid) == -1, "Idle ends a match that never wrote MatchEnd");
        Check(!inRaid, "left to the menu");

        inRaid = false;
        Check(RaidSignals.ClassifyArenaLifecycle(Life("2026-12-18 16:52:23.441", "ApplicationState: Idle"), ref inRaid) == 0, "Idle in the menu before a match is ignored");
        Check(RaidSignals.ClassifyArenaLifecycle(Life("2026-12-18 16:53:11.175", "ApplicationState: Matching"), ref inRaid) == 0, "queueing before a match is ignored");
        Check(RaidSignals.ClassifyArenaLifecycle(Life("2026-12-18 17:01:30.184", "GameplayState: MatchEnd"), ref inRaid) == 0, "MatchEnd with no open match is ignored");
    }

    static void NearMissLinesDoNotEnd()
    {
        bool inRaid = true;
        Check(RaidSignals.ClassifyArenaLifecycle(Life("2026-12-18 17:01:30.184", "GameplayState: MatchEnd extra"), ref inRaid) == 0, "extra MatchEnd text is not the token");
        Check(RaidSignals.ClassifyArenaLifecycle(Life("2026-12-18 17:01:30.184", "GameplayState: Finished"), ref inRaid) == 0, "Finished stays ignored");
        Check(RaidSignals.ClassifyArenaLifecycle("2026-12-18 17:01:30.184|0.6.3.0.49246|Info|application|GameplayState: MatchEnd", ref inRaid) == 0, "MatchEnd in the application log is not a lifecycle end");
        Check(RaidSignals.ClassifyArenaLifecycle("not a log line GameplayState: MatchEnd", ref inRaid) == 0, "a bare token is not a log line");
        Check(inRaid, "near misses leave the match open");
        Check(RaidSignals.LifecycleMessage(Life("2026-12-18 17:01:50.733", "ApplicationState: Idle")) == "ApplicationState: Idle", "Idle message is read from the lifecycle field");
    }

    static void Main()
    {
        EftRaidIsUnchanged();
        ArenaMatchEndIsTheOverallMatch();
        LeavingToTheMenuStillEnds();
        NearMissLinesDoNotEnd();
        if (failed != 0)
        {
            Console.WriteLine(failed + " failed");
            Environment.Exit(1);
        }
        Console.WriteLine("ok");
    }
}
