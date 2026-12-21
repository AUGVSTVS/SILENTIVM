// Plain-text log classification for Escape from Tarkov raids and Arena matches.
// No file access and no game memory. Returns 1 for start, -1 for end, 0 otherwise.

using System;

namespace Silentivm
{
    public static class RaidSignals
    {
        // Arena writes this to its lifecycle log when the overall match concludes,
        // before the post-match screens and the return to the lobby.
        public const string ArenaMatchEnd = "GameplayState: MatchEnd";

        // Later than MatchEnd: the player is back at the main menu. Kept so a match
        // that never wrote MatchEnd (leave, disconnect) still restores audio.
        public const string ArenaMenuIdle = "ApplicationState: Idle";

        // Escape from Tarkov application log, and Arena's application log for match start.
        // Raid end is "GC mode switched to Enabled", counted only while a raid is open
        // (the same line also appears in the menu and hideout).
        public static int ClassifyApplication(string line, ref bool inRaid)
        {
            if (line == null || line.Length < 24 || !char.IsDigit(line[0])) return 0;
            if (line.IndexOf("|application|GameStarted:", StringComparison.Ordinal) >= 0)
            {
                if (!inRaid) { inRaid = true; return 1; }
                return 0;
            }
            if (inRaid && line.IndexOf("GC mode switched to Enabled", StringComparison.Ordinal) >= 0)
            {
                inRaid = false;
                return -1;
            }
            return 0;
        }

        // Arena lifecycle log, counted only while a match is open.
        // GameplayState: Finished is one round of a multi-round mode (BlastGang, TeamFight).
        // ApplicationState: Matching is the queue, and it also shows up between rounds of a reconnect.
        // Neither ends the match. GameplayState: MatchEnd does. ApplicationState: Idle is the
        // fallback for a match that ends by leaving to the menu.
        public static int ClassifyArenaLifecycle(string line, ref bool inRaid)
        {
            if (!inRaid || line == null || line.Length < 24 || !char.IsDigit(line[0])) return 0;
            string msg = LifecycleMessage(line);
            if (msg == ArenaMatchEnd || msg == ArenaMenuIdle)
            {
                inRaid = false;
                return -1;
            }
            return 0;
        }

        // The text after the last '|' on a lifecycle line, or null when this is not one.
        public static string LifecycleMessage(string line)
        {
            if (line == null || line.IndexOf("|lifecycle|", StringComparison.Ordinal) < 0) return null;
            int bar = line.LastIndexOf('|');
            if (bar < 0 || bar + 1 >= line.Length) return null;
            return line.Substring(bar + 1).Trim();
        }
    }
}
