// SILENTIVM by AVGVSTVS. MIT License.
// Reads Escape from Tarkov log files (read only) and fades, mutes, ducks or pauses chosen apps during raids.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("SILENTIVM")]
[assembly: AssemblyProduct("SILENTIVM")]
[assembly: AssemblyDescription("Automatic raid audio control for Escape from Tarkov")]
[assembly: AssemblyCompany("AVGVSTVS")]
[assembly: AssemblyCopyright("Copyright (c) 2026 AVGVSTVS")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace Silentivm
{
    // Simple rotating text log written next to the executable.
    static class Log
    {
        static readonly object lk = new object();
        public static string Path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "silentivm.log");

        public static void W(string s)
        {
            lock (lk)
            {
                try
                {
                    var fi = new FileInfo(Path);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        if (File.Exists(Path + ".old")) File.Delete(Path + ".old");
                        File.Move(Path, Path + ".old");
                    }
                    File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + s + Environment.NewLine);
                }
                catch { }
            }
        }
    }

    // Settings (config.json next to the executable)
    class Config
    {
        public const string ModeFadeMute = "fadeMute";
        public const string ModeFadePause = "fadePause";
        public const string ModeDuck = "duck";
        public const string ModePause = "pause";

        // Custom Tarkov Logs folder. Empty means auto detect (Steam and BSG Launcher installs).
        public string logsPath = "";
        // Optional extra Logs folders for Escape from Tarkov or Arena, added to auto detection.
        public List<string> logDirs = new List<string>();
        // fadeMute, duck or pause.
        public string mode = ModeFadeMute;
        // Duck mode target volume, percent of the current volume.
        public int duckPercent = 15;
        // Length of the volume fade in milliseconds.
        public int fadeMs = 1000;
        // Process names to control, without ".exe".
        public List<string> targets = new List<string> { "chrome" };
        // Every process the tray menu offers. Add your own player here and it shows up in the menu.
        public List<string> processes = new List<string> { "chrome", "Spotify", "msedge", "firefox", "brave", "opera" };
        public bool enabled = true;
        public bool startWithWindows = true;

        public static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        static DateTime lastWrite = DateTime.MinValue;

        public static string CleanProcess(string p)
        {
            if (p == null) return "";
            p = p.Trim();
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = p.Substring(0, p.Length - 4);
            return p;
        }

        public static string NormalizeMode(string m)
        {
            if (m == null) return ModeFadeMute;
            m = m.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
            if (m == "fadepause") return ModeFadePause;
            if (m == "duck" || m == "duckvolume") return ModeDuck;
            if (m == "pause" || m == "pausemedia") return ModePause;
            return ModeFadeMute;
        }

        public void Sanitize()
        {
            if (logsPath == null) logsPath = "";
            logsPath = logsPath.Trim().Trim('"');
            var dirs = new List<string>();
            foreach (var x in logDirs ?? new List<string>())
            {
                if (x == null) continue;
                var t = x.Trim().Trim('"');
                if (t.Length > 0 && !dirs.Contains(t, StringComparer.OrdinalIgnoreCase)) dirs.Add(t);
            }
            logDirs = dirs;
            mode = NormalizeMode(mode);
            if (duckPercent < 0) duckPercent = 0;
            if (duckPercent > 100) duckPercent = 100;
            if (fadeMs < 0) fadeMs = 0;
            if (fadeMs > 10000) fadeMs = 10000;
            processes = CleanList(processes);
            targets = CleanList(targets);
            foreach (var t in targets) if (!processes.Contains(t, StringComparer.OrdinalIgnoreCase)) processes.Add(t);
            if (processes.Count == 0) processes.AddRange(new[] { "chrome", "Spotify", "msedge", "firefox", "brave", "opera" });
        }

        static List<string> CleanList(List<string> src)
        {
            var res = new List<string>();
            if (src == null) return res;
            foreach (var s in src)
            {
                var c = CleanProcess(s);
                if (c.Length > 0 && !res.Contains(c, StringComparer.OrdinalIgnoreCase)) res.Add(c);
            }
            return res;
        }

        public bool HasTarget(string p) { return targets.Contains(p, StringComparer.OrdinalIgnoreCase); }

        public void SetTarget(string p, bool on)
        {
            p = CleanProcess(p);
            targets.RemoveAll(x => x.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (on) targets.Add(p);
        }

        public Config Clone()
        {
            var c = new Config();
            c.logsPath = logsPath; c.mode = mode; c.duckPercent = duckPercent; c.fadeMs = fadeMs;
            c.targets = new List<string>(targets); c.processes = new List<string>(processes);
            c.enabled = enabled; c.startWithWindows = startWithWindows;
            c.logDirs = new List<string>(logDirs);
            return c;
        }

        static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v; return d.TryGetValue(k, out v) && v is string ? (string)v : def;
        }

        static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return def; }
        }

        static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v; return d.TryGetValue(k, out v) && v is bool ? (bool)v : def;
        }

        static List<string> List(Dictionary<string, object> d, string k, List<string> def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || !(v is ArrayList)) return def;
            var res = new List<string>();
            foreach (var o in (ArrayList)v) if (o is string) res.Add((string)o);
            return res;
        }

        // Loads config.json. Creates it with defaults when missing. Returns null when the file is invalid.
        public static Config Load(bool createIfMissing)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    var fresh = new Config();
                    if (createIfMissing) fresh.Save();
                    return fresh;
                }
                string json = null;
                for (int i = 0; i < 5 && json == null; i++)
                {
                    try { json = File.ReadAllText(FilePath); } catch (IOException) { Thread.Sleep(100); }
                }
                if (json == null) return null;
                lastWrite = File.GetLastWriteTimeUtc(FilePath);
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                if (d == null) return null;
                var c = new Config();
                c.logsPath = Str(d, "logsPath", c.logsPath);
                c.mode = Str(d, "mode", c.mode);
                c.duckPercent = Int(d, "duckPercent", c.duckPercent);
                c.fadeMs = Int(d, "fadeMs", c.fadeMs);
                c.targets = List(d, "targets", c.targets);
                c.processes = List(d, "processes", c.processes);
                c.enabled = Bool(d, "enabled", c.enabled);
                c.startWithWindows = Bool(d, "startWithWindows", c.startWithWindows);
                c.logDirs = List(d, "logDirs", c.logDirs);
                string one = Str(d, "logDir", "");
                if (one.Length > 0) c.logDirs.Add(one);
                c.Sanitize();
                return c;
            }
            catch (Exception ex) { Log.W("config load error: " + ex.Message); return null; }
        }

        public static bool ChangedOnDisk()
        {
            try { return File.Exists(FilePath) && File.GetLastWriteTimeUtc(FilePath) != lastWrite; } catch { return false; }
        }

        static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s ?? "")
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        static string Arr(List<string> l)
        {
            return "[ " + string.Join(", ", l.Select(Q).ToArray()) + " ]";
        }

        public void Save()
        {
            try
            {
                Sanitize();
                var sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine("  \"logsPath\": " + Q(logsPath) + ",");
                sb.AppendLine("  \"logDirs\": " + Arr(logDirs) + ",");
                sb.AppendLine("  \"mode\": " + Q(mode) + ",");
                sb.AppendLine("  \"duckPercent\": " + duckPercent.ToString(CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("  \"fadeMs\": " + fadeMs.ToString(CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("  \"targets\": " + Arr(targets) + ",");
                sb.AppendLine("  \"processes\": " + Arr(processes) + ",");
                sb.AppendLine("  \"enabled\": " + (enabled ? "true" : "false") + ",");
                sb.AppendLine("  \"startWithWindows\": " + (startWithWindows ? "true" : "false"));
                sb.AppendLine("}");
                File.WriteAllText(FilePath, sb.ToString());
                lastWrite = File.GetLastWriteTimeUtc(FilePath);
            }
            catch (Exception ex) { Log.W("config save error: " + ex.Message); }
        }
    }

    // Windows Core Audio (per app volume mixer sessions)
    static class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice dev);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr g, uint f, out IntPtr c);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr g, uint f, out IntPtr v);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int n);
            [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int s);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string s);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string s, ref Guid c);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string s);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string s, ref Guid c);
            [PreserveSig] int GetGroupingParam(out Guid g);
            [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid c);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string s);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string s);
            [PreserveSig] int GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference(bool optOut);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
            [PreserveSig] int GetMeteringChannelCount(out int count);
            [PreserveSig] int GetChannelsPeakValues(int count, [Out] float[] peaks);
            [PreserveSig] int QueryHardwareSupport(out int mask);
        }

        public class Sess
        {
            public string Id;
            public uint Pid;
            public string Proc;
            public float Vol;
            public bool Mute;
            public float Peak;
            public ISimpleAudioVolume V;
            public void SetVol(float v) { Guid g = Guid.Empty; V.SetMasterVolume(Math.Max(0f, Math.Min(1f, v)), ref g); }
            public void SetMute(bool m) { Guid g = Guid.Empty; V.SetMute(m, ref g); }
            public bool GetMute() { bool m; V.GetMute(out m); return m; }
            public float GetVol() { float v; V.GetMasterVolume(out v); return v; }
        }

        static string ProcName(uint pid)
        {
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return null; }
        }

        // All active audio sessions on the default output device that belong to one of the given processes.
        public static List<Sess> Sessions(IEnumerable<string> processes)
        {
            var want = new HashSet<string>(processes.Select(Config.CleanProcess).Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);
            var list = new List<Sess>();
            if (want.Count == 0) return list;
            object enumObj = new MMDeviceEnumeratorCo();
            IMMDevice dev = null; object mgrObj = null; IAudioSessionEnumerator se = null;
            try
            {
                var en = (IMMDeviceEnumerator)enumObj;
                if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return list;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out mgrObj) != 0) return list;
                var mgr = (IAudioSessionManager2)mgrObj;
                if (mgr.GetSessionEnumerator(out se) != 0) return list;
                int n; se.GetCount(out n);
                var cache = new Dictionary<uint, string>();
                for (int i = 0; i < n; i++)
                {
                    object so; if (se.GetSession(i, out so) != 0 || so == null) continue;
                    try
                    {
                        var c2 = so as IAudioSessionControl2;
                        var v = so as ISimpleAudioVolume;
                        if (c2 == null || v == null) continue;
                        uint pid; c2.GetProcessId(out pid);
                        if (pid == 0) continue;
                        string nm;
                        if (!cache.TryGetValue(pid, out nm)) { nm = ProcName(pid) ?? ""; cache[pid] = nm; }
                        if (nm.Length == 0 || !want.Contains(nm)) continue;
                        int state; c2.GetState(out state);
                        if (state == 2) continue; // expired session
                        string id; c2.GetSessionInstanceIdentifier(out id);
                        var s = new Sess { Id = id ?? (pid + ":" + i), Pid = pid, Proc = nm, V = v };
                        s.Vol = s.GetVol(); s.Mute = s.GetMute();
                        var meter = so as IAudioMeterInformation;
                        float peak;
                        if (meter != null && meter.GetPeakValue(out peak) == 0) s.Peak = peak;
                        list.Add(s);
                        so = null; // keep the COM object alive through V
                    }
                    finally { if (so != null) Marshal.ReleaseComObject(so); }
                }
            }
            catch (Exception ex) { Log.W("audio enumerate error: " + ex.Message); }
            finally
            {
                if (se != null) Marshal.ReleaseComObject(se);
                if (mgrObj != null) Marshal.ReleaseComObject(mgrObj);
                if (dev != null) Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(enumObj);
            }
            return list;
        }
    }

    // Play/pause media key, used by Pause Media mode.
    static class MediaKeys
    {
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        const byte VK_MEDIA_PLAY_PAUSE = 0xB3;

        public static void PlayPause()
        {
            keybd_event(VK_MEDIA_PLAY_PAUSE, 0, 0, UIntPtr.Zero);
            keybd_event(VK_MEDIA_PLAY_PAUSE, 0, 2, UIntPtr.Zero);
        }
    }

    // Audio controller: applies the raid mode and restores afterwards.
    class AudioCtl
    {
        public static readonly string StatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "restore.state");
        readonly object lk = new object();

        public bool Active { get; private set; }      // we changed audio for a raid (or a test) and owe a restore
        public bool TestActive { get; private set; }
        public string ActiveMode = "";

        string mode = Config.ModeFadeMute;
        List<string> targets = new List<string>();
        int duckPercent = 15;
        int fadeMs = 1000;

        readonly Dictionary<string, float> saved = new Dictionary<string, float>(); // session id -> original volume
        readonly HashSet<string> savedProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        float refVol = 1f;
        bool pausedByKey; // Pause mode: the media key was pressed by us and still needs to be pressed again
        bool sawAudible;  // Pause mode: target audio was seen playing during this raid

        public void Apply(Config c)
        {
            lock (lk)
            {
                mode = c.mode; duckPercent = c.duckPercent; fadeMs = c.fadeMs;
                targets = new List<string>(c.targets);
            }
        }

        List<string> KnownProcesses(Config c) { return c.processes.Concat(c.targets).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        public Config Cfg;

        void Persist()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("mode=" + ActiveMode);
                sb.AppendLine("ref=" + refVol.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("key=" + (pausedByKey ? "1" : "0"));
                sb.AppendLine("audible=" + (sawAudible ? "1" : "0"));
                foreach (var kv in saved) sb.AppendLine("vol=" + kv.Value.ToString(CultureInfo.InvariantCulture) + "\t" + kv.Key);
                foreach (var p in savedProcs) sb.AppendLine("proc=" + p);
                File.WriteAllText(StatePath, sb.ToString());
            }
            catch (Exception ex) { Log.W("persist error: " + ex.Message); }
        }

        void ClearPersist() { try { if (File.Exists(StatePath)) File.Delete(StatePath); } catch { } }

        // If a previous run died while audio was changed by us, undo it.
        public void RecoverIfNeeded()
        {
            lock (lk)
            {
                if (!File.Exists(StatePath)) return;
                try
                {
                    string m = Config.ModeFadeMute; float rv = -1f; bool key = false;
                    var ids = new Dictionary<string, float>();
                    var procs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in File.ReadAllLines(StatePath))
                    {
                        float v;
                        if (line.StartsWith("mode=")) m = line.Substring(5).Trim();
                        else if (line.StartsWith("ref=")) float.TryParse(line.Substring(4), NumberStyles.Float, CultureInfo.InvariantCulture, out rv);
                        else if (line.StartsWith("key=")) key = line.Substring(4).Trim() == "1";
                        else if (line.StartsWith("audible=")) sawAudible = line.Substring(8).Trim() == "1";
                        else if (line.StartsWith("proc=")) procs.Add(line.Substring(5).Trim());
                        else if (line.StartsWith("vol="))
                        {
                            var p = line.Substring(4).Split('\t');
                            if (p.Length == 2 && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) ids[p[1]] = v;
                        }
                    }
                    if (procs.Count == 0 && Cfg != null) foreach (var p in KnownProcesses(Cfg)) procs.Add(p);
                    int n = 0;
                    if (m == Config.ModePause || m == Config.ModeFadePause)
                    {
                        pausedByKey = key;
                        n = ResumePause(procs) ? 1 : 0;
                        pausedByKey = false; sawAudible = false;
                    }
                    if (m != Config.ModePause)
                    {
                        bool wasMute = m == Config.ModeFadeMute;
                        var vols = ids.Values.Where(x => x > 0.001f).ToList();
                        float fallback = rv > 0.001f ? rv : (vols.Count > 0 ? vols.Max() : 1f);
                        foreach (var s in Audio.Sessions(procs))
                        {
                            float v;
                            if (ids.TryGetValue(s.Id, out v)) { s.SetVol(v); if (wasMute) s.SetMute(false); n++; }
                            else if (wasMute && s.Mute && s.Vol <= 0.001f) { s.SetVol(fallback); s.SetMute(false); n++; }
                            else if (!wasMute && s.Vol <= 0.001f && !s.Mute) { s.SetVol(fallback); n++; }
                        }
                    }
                    Log.W("recovered audio left changed by a previous run (" + n + " restored, mode " + m + ")");
                }
                catch (Exception ex) { Log.W("recover error: " + ex.Message); }
                ClearPersist();
            }
        }

        public bool Begin(string why, bool test)
        {
            lock (lk)
            {
                if (Active) { if (!test) TestActive = false; return true; }
                bool ok;
                if (mode == Config.ModePause) ok = BeginPause(why);
                else if (mode == Config.ModeFadePause) ok = BeginFadePause(why);
                else ok = BeginVolume(why, mode == Config.ModeDuck);
                if (ok) { Active = true; TestActive = test; ActiveMode = mode; Persist(); }
                return ok;
            }
        }

        bool BeginVolume(string why, bool duck)
        {
            var all = Audio.Sessions(targets);
            var list = all.Where(s => !s.Mute && s.Vol > 0.0005f).ToList();
            if (list.Count == 0)
            {
                // Nothing is playing yet. Stay armed so audio started later in the raid is still caught.
                saved.Clear(); savedProcs.Clear();
                foreach (var t in targets) savedProcs.Add(t);
                ActiveMode = duck ? Config.ModeDuck : Config.ModeFadeMute;
                Log.W(why + ": no audible session for [" + string.Join(", ", targets.ToArray()) + "] yet, armed for sessions that start during the raid");
                return true;
            }
            saved.Clear(); savedProcs.Clear();
            foreach (var t in list) { saved[t.Id] = t.Vol; savedProcs.Add(t.Proc); }
            refVol = list.Max(t => t.Vol);
            ActiveMode = duck ? Config.ModeDuck : Config.ModeFadeMute;
            Persist();
            FadeTo(list.Select(s => new KeyValuePair<Audio.Sess, float>(s, duck ? s.Vol * duckPercent / 100f : 0f)).ToList(),
                   list.ToDictionary(s => s.Id, s => s.Vol));
            foreach (var t in list)
            {
                try
                {
                    if (duck) t.SetVol(t.Vol * duckPercent / 100f);
                    else { t.SetVol(0f); t.SetMute(true); }
                }
                catch { }
            }
            Log.W(why + ": " + (duck ? "ducked to " + duckPercent + "%" : "faded and muted") + " " + list.Count + " session(s) of [" + string.Join(", ", savedProcs.ToArray()) + "]");
            return true;
        }

        bool BeginPause(string why)
        {
            pausedByKey = false;
            sawAudible = TargetPlaying(targets);
            savedProcs.Clear();
            foreach (var t in targets) savedProcs.Add(t);
            if (sawAudible)
            {
                MediaKeys.PlayPause();
                pausedByKey = true;
                Log.W(why + ": pressed the play/pause media key");
            }
            else Log.W(why + ": no audible target app yet, watching for audio that starts during the raid");
            return true;
        }

        bool BeginFadePause(string why)
        {
            pausedByKey = false;
            saved.Clear(); savedProcs.Clear();
            foreach (var t in targets) savedProcs.Add(t);
            var list = PlayingSessions();
            sawAudible = list.Count > 0;
            if (sawAudible) FadePauseNow(list, why);
            else Log.W(why + ": no target app playing yet, watching for audio that starts during the raid");
            return true;
        }

        List<Audio.Sess> PlayingSessions()
        {
            return Audio.Sessions(targets).Where(x => !x.Mute && x.Vol > 0.0005f && x.Peak > 0.0001f).ToList();
        }

        // Fade down, pause, then put the volume back so playback is at the normal level if the user resumes mid raid.
        void FadePauseNow(List<Audio.Sess> list, string why)
        {
            foreach (var t in list) { saved[t.Id] = t.Vol; savedProcs.Add(t.Proc); }
            refVol = list.Max(t => t.Vol);
            pausedByKey = true;
            ActiveMode = Config.ModeFadePause;
            Persist();
            int savedFade = fadeMs;
            fadeMs = 600;
            FadeTo(list.Select(x => new KeyValuePair<Audio.Sess, float>(x, 0f)).ToList(), list.ToDictionary(x => x.Id, x => x.Vol));
            fadeMs = savedFade;
            foreach (var t in list) { try { t.SetVol(0f); } catch { } }
            MediaKeys.PlayPause();
            Thread.Sleep(150);
            foreach (var t in list) { try { t.SetVol(saved[t.Id]); } catch { } }
            Log.W(why + ": faded out and paused " + list.Count + " session(s), volume restored to the saved level");
        }

        // True when a target app is actually playing sound right now.
        static bool TargetPlaying(IEnumerable<string> procs)
        {
            return Audio.Sessions(procs).Any(x => !x.Mute && x.Vol > 0.0005f && x.Peak > 0.0001f);
        }

        // Catches sessions or players that start later (new tab, next track, app launched mid raid).
        public void Keep()
        {
            lock (lk)
            {
                if (!Active) return;
                try
                {
                    if (ActiveMode == Config.ModeFadePause)
                    {
                        if (!pausedByKey && !sawAudible)
                        {
                            var playing = PlayingSessions();
                            if (playing.Count > 0) { sawAudible = true; FadePauseNow(playing, "audio started during raid"); }
                        }
                        return;
                    }
                    if (ActiveMode == Config.ModePause)
                    {
                        // If the target starts playing after the raid began, pause it once.
                        if (!pausedByKey && !sawAudible && TargetPlaying(targets))
                        {
                            sawAudible = true;
                            MediaKeys.PlayPause();
                            pausedByKey = true;
                            Persist();
                            Log.W("pressed the play/pause media key for audio that started during raid");
                        }
                        return;
                    }
                    bool duck = ActiveMode == Config.ModeDuck;
                    bool changed2 = false;
                    foreach (var s in Audio.Sessions(targets))
                    {
                        if (s.Mute || s.Vol <= 0.0005f) continue;
                        if (duck)
                        {
                            float orig;
                            if (saved.TryGetValue(s.Id, out orig))
                            {
                                // Leave sessions that sit at the ducked level alone.
                                if (Math.Abs(s.Vol - orig * duckPercent / 100f) < 0.005f) continue;
                            }
                            saved[s.Id] = s.Vol; savedProcs.Add(s.Proc); changed2 = true;
                            s.SetVol(s.Vol * duckPercent / 100f);
                        }
                        else
                        {
                            if (!saved.ContainsKey(s.Id)) { saved[s.Id] = s.Vol; savedProcs.Add(s.Proc); }
                            changed2 = true;
                            s.SetVol(0f); s.SetMute(true);
                        }
                    }
                    if (changed2) Persist();
                }
                catch { }
            }
        }

        public void End(string why, bool fade)
        {
            lock (lk)
            {
                if (!Active) { ClearPersist(); return; }
                try
                {
                    if (ActiveMode == Config.ModeFadePause)
                    {
                        Log.W(why + (ResumeFadePause(fade) ? ": resumed and faded back in" : ": nothing to resume"));
                    }
                    else if (ActiveMode == Config.ModePause)
                    {
                        bool resumed = ResumePause(savedProcs.Count > 0 ? savedProcs : new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase));
                        Log.W(why + (resumed ? ": pressed the play/pause media key to resume" : ": nothing to resume"));
                    }
                    else
                    {
                        bool wasMute = ActiveMode == Config.ModeFadeMute;
                        var procs = savedProcs.Count > 0 ? savedProcs : new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
                        var restore = new List<KeyValuePair<Audio.Sess, float>>();
                        foreach (var s in Audio.Sessions(procs))
                        {
                            float v;
                            if (saved.TryGetValue(s.Id, out v)) restore.Add(new KeyValuePair<Audio.Sess, float>(s, v));
                            else if (wasMute && s.Mute) restore.Add(new KeyValuePair<Audio.Sess, float>(s, refVol));
                            else if (!wasMute && s.Vol <= 0.001f) restore.Add(new KeyValuePair<Audio.Sess, float>(s, refVol));
                        }
                        var from = new Dictionary<string, float>();
                        foreach (var kv in restore)
                        {
                            try
                            {
                                if (wasMute) { kv.Key.SetVol(0f); kv.Key.SetMute(false); from[kv.Key.Id] = 0f; }
                                else from[kv.Key.Id] = kv.Key.GetVol();
                            }
                            catch { }
                        }
                        if (fade) FadeTo(restore, from);
                        foreach (var kv in restore) { try { kv.Key.SetVol(kv.Value); } catch { } }
                        Log.W(why + ": restored " + restore.Count + " session(s)");
                    }
                }
                catch (Exception ex) { Log.W("restore error: " + ex.Message); }
                Active = false; TestActive = false; ActiveMode = "";
                saved.Clear(); savedProcs.Clear(); pausedByKey = false; sawAudible = false;
                ClearPersist();
            }
        }

        // Press the media key again only if we paused and the target is still silent, so media the user already resumed is left alone.
        bool ResumePause(IEnumerable<string> procs)
        {
            if (!pausedByKey) return false;
            if (TargetPlaying(procs)) return false;
            MediaKeys.PlayPause();
            return true;
        }

        bool ResumeFadePause(bool fade)
        {
            var procs = savedProcs.Count > 0 ? savedProcs : new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
            var all = Audio.Sessions(procs);
            // Put back any volume left low by an interrupted fade.
            foreach (var x in all)
            {
                float v;
                if (saved.TryGetValue(x.Id, out v) && !x.Mute && x.Vol < v - 0.005f && !(pausedByKey && fade)) { try { x.SetVol(v); } catch { } }
            }
            if (!pausedByKey || TargetPlaying(procs)) return false;
            if (!fade)
            {
                MediaKeys.PlayPause();
                return true;
            }
            var list = all.Where(x => !x.Mute).ToList();
            var target = new Dictionary<string, float>();
            foreach (var x in list)
            {
                float v;
                target[x.Id] = saved.TryGetValue(x.Id, out v) ? v : (refVol > 0.001f ? refVol : 1f);
                try { x.SetVol(0f); } catch { }
            }
            MediaKeys.PlayPause();
            Thread.Sleep(150);
            int savedFade = fadeMs;
            fadeMs = 600;
            FadeTo(list.Select(x => new KeyValuePair<Audio.Sess, float>(x, target[x.Id])).ToList(), list.ToDictionary(x => x.Id, x => 0f));
            fadeMs = savedFade;
            foreach (var x in list) { try { x.SetVol(target[x.Id]); } catch { } }
            return true;
        }

        // Emergency restore, no fade.
        public void RestoreNow(string why) { try { End(why, false); } catch { } }

        public void TestToggle()
        {
            if (Active && TestActive) End("test", true);
            else if (!Active) Begin("test", true);
        }

        // Smooth fade of each session from its current level to its target level.
        void FadeTo(List<KeyValuePair<Audio.Sess, float>> list, Dictionary<string, float> from)
        {
            if (fadeMs <= 0 || list.Count == 0) return;
            int steps = Math.Max(1, fadeMs / 50);
            int delay = Math.Max(1, fadeMs / steps);
            var start = new Dictionary<string, float>();
            foreach (var kv in list)
            {
                float f;
                if (from != null && from.TryGetValue(kv.Key.Id, out f)) start[kv.Key.Id] = f;
                else { try { start[kv.Key.Id] = kv.Key.GetVol(); } catch { start[kv.Key.Id] = kv.Value; } }
            }
            for (int i = 1; i <= steps; i++)
            {
                float t = (float)i / steps;
                foreach (var kv in list)
                {
                    try { kv.Key.SetVol(start[kv.Key.Id] + (kv.Value - start[kv.Key.Id]) * t); } catch { }
                }
                Thread.Sleep(delay);
            }
        }
    }

    // Tarkov log watcher (read only)
    class Watcher
    {
        public string LogsRoot;
        public string CustomLogsPath = "";
        public string ProcessName = "EscapeFromTarkov";
        public bool Arena;
        string curFolder, curFile, lifeFile;
        long lifeOffset;
        string lifePartial = "";
        long offset;
        string partial = "";
        public bool InRaid { get; private set; }
        public Action OnRaidStart, OnRaidEnd;
        DateTime lastProcCheck = DateTime.MinValue;
        DateTime lastRootSearch = DateTime.MinValue;
        bool tarkovRunning;

        static void AddIfDir(List<string> list, string p)
        {
            try { if (!string.IsNullOrEmpty(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p); } catch { }
        }

        static string RegString(RegistryKey root, string sub, string name)
        {
            try { using (var k = root.OpenSubKey(sub)) { return k == null ? null : k.GetValue(name) as string; } } catch { return null; }
        }

        // Steam install folders from the registry.
        static List<string> SteamRoots()
        {
            var roots = new List<string>();
            AddIfDir(roots, RegString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"));
            AddIfDir(roots, RegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
            AddIfDir(roots, RegString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"));
            try
            {
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrEmpty(pf)) AddIfDir(roots, Path.Combine(pf, "Steam"));
            }
            catch { }
            return roots.Select(r => r.Replace('/', '\\')).ToList();
        }

        // Every Steam library folder, read from libraryfolders.vdf (libraries can live on any drive).
        static List<string> SteamLibraries()
        {
            var libs = new List<string>();
            foreach (var root in SteamRoots())
            {
                AddIfDir(libs, root);
                foreach (var vdf in new[] { Path.Combine(root, "steamapps", "libraryfolders.vdf"), Path.Combine(root, "config", "libraryfolders.vdf") })
                {
                    try
                    {
                        if (!File.Exists(vdf)) continue;
                        foreach (var raw in File.ReadAllLines(vdf))
                        {
                            var line = raw.Trim();
                            // New format:  "path"   "D:\\SteamLibrary"
                            // Old format:  "1"      "D:\\SteamLibrary"
                            var m = System.Text.RegularExpressions.Regex.Match(line, "^\"(path|\\d+)\"\\s+\"(.+)\"$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (!m.Success) continue;
                            string p = m.Groups[2].Value.Replace("\\\\", "\\");
                            if (p.Length >= 2 && p[1] == ':') AddIfDir(libs, p);
                        }
                    }
                    catch { }
                }
            }
            return libs;
        }

        // Candidate Logs folders for a game install folder.
        static void AddGameDir(List<string> cands, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            dir = dir.Trim().Trim('"');
            AddIfDir(cands, Path.Combine(dir, "build", "Logs"));
            AddIfDir(cands, Path.Combine(dir, "Logs"));
            AddIfDir(cands, dir);
        }

        static List<string> FindCandidates()
        {
            var cands = new List<string>();
            // BSG Launcher and any other install registered with Windows.
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (var key in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                {
                    try
                    {
                        using (var k = root.OpenSubKey(key))
                        {
                            if (k == null) continue;
                            foreach (var sub in k.GetSubKeyNames())
                            {
                                using (var s = k.OpenSubKey(sub))
                                {
                                    if (s == null) continue;
                                    var dn = s.GetValue("DisplayName") as string;
                                    if (dn == null || dn.IndexOf("Escape from Tarkov", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    AddGameDir(cands, s.GetValue("InstallLocation") as string);
                                    var icon = s.GetValue("DisplayIcon") as string;
                                    if (!string.IsNullOrEmpty(icon))
                                    {
                                        try { AddGameDir(cands, Path.GetDirectoryName(icon.Trim('"'))); } catch { }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
            }

            // Steam libraries on every drive.
            foreach (var lib in SteamLibraries())
            {
                AddGameDir(cands, Path.Combine(lib, "steamapps", "common", "Escape from Tarkov"));
                AddGameDir(cands, Path.Combine(lib, "steamapps", "common", "Escape from Tarkov Arena"));
            }

            // Default BSG Launcher location on every fixed drive.
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    AddGameDir(cands, Path.Combine(d.RootDirectory.FullName, "Battlestate Games", "Escape from Tarkov"));
                    AddGameDir(cands, Path.Combine(d.RootDirectory.FullName, "Battlestate Games", "Escape from Tarkov Arena"));
                }
            }
            catch { }
            return cands;
        }

        static bool HasLogs(string c)
        {
            try { return Directory.Exists(c) && Directory.GetDirectories(c, "log_*").Length > 0; } catch { return false; }
        }

        public string FindLogsRoot()
        {
            if (!string.IsNullOrEmpty(CustomLogsPath))
            {
                var custom = new List<string>();
                AddGameDir(custom, Environment.ExpandEnvironmentVariables(CustomLogsPath));
                foreach (var c in custom) if (HasLogs(c)) return c;
                foreach (var c in custom) if (Directory.Exists(c)) return c;
                Log.W("custom logsPath not found: " + CustomLogsPath + ", falling back to auto detect");
            }
            var cands = FindCandidates();
            foreach (var c in cands) if (HasLogs(c)) return c;
            foreach (var c in cands) if (Directory.Exists(c)) return c;
            return null;
        }

        static bool IsLogsRoot(string c)
        {
            try
            {
                if (!Directory.Exists(c)) return false;
                foreach (var d in Directory.GetDirectories(c, "log_*"))
                    if (Directory.GetFiles(d, "*application*.log").Length > 0) return true;
            }
            catch { }
            return false;
        }

        // All Logs folders that contain game logs: Escape from Tarkov and Escape from Tarkov: Arena.
        public static List<string> FindLogsRoots(string custom, List<string> extra)
        {
            var roots = new List<string>();
            var customPaths = new List<string>();
            if (!string.IsNullOrEmpty(custom)) customPaths.Add(custom);
            if (extra != null) customPaths.AddRange(extra);
            foreach (var cp in customPaths)
            {
                var c = new List<string>();
                AddGameDir(c, Environment.ExpandEnvironmentVariables(cp));
                bool found = false;
                foreach (var x in c) if (IsLogsRoot(x)) { AddIfDir(roots, x); found = true; break; }
                if (!found) Log.W("custom logs folder not found: " + cp);
            }
            foreach (var c in FindCandidates()) if (IsLogsRoot(c)) AddIfDir(roots, c);
            return roots;
        }

        public static bool IsArenaRoot(string root)
        {
            try
            {
                if (root.IndexOf("Arena", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                foreach (var d in Directory.GetDirectories(root, "log_*"))
                    if (Directory.GetFiles(d, "*lifecycle*.log").Length > 0) return true;
            }
            catch { }
            return false;
        }

        static string Newest(IEnumerable<string> paths)
        {
            string best = null; DateTime bt = DateTime.MinValue;
            foreach (var p in paths) { var t = Directory.GetCreationTimeUtc(p); if (t > bt) { bt = t; best = p; } }
            return best;
        }

        // Reads complete new lines from a log file without locking it. Keeps an unfinished last line for the next read.
        static List<string> ReadLines(string file, ref long off, ref string part, bool fromStart)
        {
            var res = new List<string>();
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fromStart) { off = 0; part = ""; }
                if (fs.Length < off) { off = 0; part = ""; }
                if (fs.Length == off) return res;
                fs.Seek(off, SeekOrigin.Begin);
                var buf = new byte[fs.Length - off];
                int read = 0; while (read < buf.Length) { int r = fs.Read(buf, read, buf.Length - read); if (r <= 0) break; read += r; }
                off += read;
                string text = part + Encoding.UTF8.GetString(buf, 0, read);
                int nl = text.LastIndexOf('\n');
                if (nl < 0) { part = text; return res; }
                part = text.Substring(nl + 1);
                foreach (var l in text.Substring(0, nl).Split('\n')) res.Add(l.TrimEnd('\r'));
            }
            return res;
        }

        // Raid start: the game logs "|application|GameStarted:" when the raid begins.
        // Raid end:   the game logs "GC mode switched to Enabled" when leaving the raid, counted only while in a raid
        //             (the same line also appears in the menu and hideout).
        // Returns 1 for raid start, -1 for raid end, 0 otherwise. Updates InRaid.
        int Classify(string ln)
        {
            if (ln.Length < 24 || !char.IsDigit(ln[0])) return 0;
            if (ln.IndexOf("|application|GameStarted:", StringComparison.Ordinal) >= 0)
            {
                if (!InRaid) { InRaid = true; return 1; }
                return 0;
            }
            if (InRaid && ln.IndexOf("GC mode switched to Enabled", StringComparison.Ordinal) >= 0) { InRaid = false; return -1; }
            return 0;
        }

        // Arena does not write "GC mode switched to Enabled" when a match ends. Its lifecycle log writes
        // "ApplicationState: Idle" when returning to the menu, or "ApplicationState: Matching" when queueing
        // the next match right away. Both count as match end, only while a match is open.
        int ClassifyLifecycle(string ln)
        {
            if (!Arena || ln.Length < 24 || !char.IsDigit(ln[0])) return 0;
            if (InRaid && ln.IndexOf("|lifecycle|ApplicationState:", StringComparison.Ordinal) >= 0 &&
                (ln.TrimEnd().EndsWith("ApplicationState: Idle", StringComparison.Ordinal) || ln.TrimEnd().EndsWith("ApplicationState: Matching", StringComparison.Ordinal)))
            {
                InRaid = false;
                return -1;
            }
            return 0;
        }

        static string Ts(string ln) { return ln.Length >= 23 ? ln.Substring(0, 23) : ln; }

        public void ResetRoot()
        {
            LogsRoot = null; curFolder = null; curFile = null;
        }

        public void Tick(bool live)
        {
            if (LogsRoot == null || !Directory.Exists(LogsRoot))
            {
                if ((DateTime.Now - lastRootSearch).TotalSeconds < 10) return;
                lastRootSearch = DateTime.Now;
                LogsRoot = FindLogsRoot();
                if (LogsRoot == null) return;
                Log.W("logs root: " + LogsRoot);
            }
            string folder = null;
            try { folder = Newest(Directory.GetDirectories(LogsRoot, "log_*")); } catch { }
            if (folder == null) return;
            string file = null;
            try
            {
                var files = Directory.GetFiles(folder, "*application*.log");
                if (files.Length > 0) file = files.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
            }
            catch { }
            if (file == null) return;

            if (folder != curFolder || file != curFile)
            {
                bool first = curFolder == null;
                // A new log folder means Tarkov was restarted, so any open raid is over.
                if (!first && InRaid) { InRaid = false; Log.W("RAID END (new Tarkov log folder)"); if (live && OnRaidEnd != null) OnRaidEnd(); }
                curFolder = folder; curFile = file;
                lifeFile = null; lifeOffset = 0; lifePartial = "";
                Log.W("watching " + file);
                // Read the existing content to learn the current state.
                long o = 0; string p = "";
                List<string> lines;
                try { lines = ReadLines(file, ref o, ref p, true); } catch { return; }
                offset = o; partial = p;
                bool was = InRaid; InRaid = false;
                var history = lines.Select(l => new KeyValuePair<string, bool>(l, false)).ToList();
                if (Arena) history.AddRange(ReadLifecycle(true).Select(l => new KeyValuePair<string, bool>(l, true)));
                foreach (var e in history.OrderBy(e => Ts(e.Key), StringComparer.Ordinal))
                {
                    if (e.Value) ClassifyLifecycle(e.Key); else Classify(e.Key);
                }
                bool running = IsGameRunning();
                if (!running && InRaid) InRaid = false;
                if (live && InRaid && !was) { Log.W("RAID START (already in raid when attached)"); if (OnRaidStart != null) OnRaidStart(); }
                if (live && !InRaid && was) { if (OnRaidEnd != null) OnRaidEnd(); }
                return;
            }

            List<string> fresh;
            try { long o = offset; string p = partial; fresh = ReadLines(file, ref o, ref p, false); offset = o; partial = p; }
            catch { return; }
            var events = fresh.Select(l => new KeyValuePair<string, bool>(l, false)).ToList();
            if (Arena) events.AddRange(ReadLifecycle(false).Select(l => new KeyValuePair<string, bool>(l, true)));
            foreach (var e in events.OrderBy(e => Ts(e.Key), StringComparer.Ordinal))
            {
                int c = e.Value ? ClassifyLifecycle(e.Key) : Classify(e.Key);
                if (c == 1) { Log.W("RAID START at " + Ts(e.Key)); if (live && OnRaidStart != null) OnRaidStart(); }
                else if (c == -1) { Log.W((Arena ? "MATCH END at " : "RAID END at ") + Ts(e.Key)); if (live && OnRaidEnd != null) OnRaidEnd(); }
            }

            // If Tarkov closes during a raid, treat the raid as ended.
            if ((DateTime.Now - lastProcCheck).TotalSeconds >= 3)
            {
                lastProcCheck = DateTime.Now;
                bool running = IsGameRunning();
                if (!running && tarkovRunning && InRaid)
                {
                    InRaid = false; Log.W("RAID END (Tarkov closed during raid)");
                    if (live && OnRaidEnd != null) OnRaidEnd();
                }
                tarkovRunning = running;
            }
        }

        public bool IsGameRunning()
        {
            try { var ps = Process.GetProcessesByName(ProcessName); bool r = ps.Length > 0; foreach (var p in ps) p.Dispose(); return r; } catch { return false; }
        }

        List<string> ReadLifecycle(bool fromStart)
        {
            try
            {
                if (lifeFile == null || !File.Exists(lifeFile))
                {
                    var files = Directory.GetFiles(curFolder, "*lifecycle*.log");
                    if (files.Length == 0) return new List<string>();
                    lifeFile = files.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
                    fromStart = true;
                }
                long o = lifeOffset; string p = lifePartial;
                var lines = ReadLines(lifeFile, ref o, ref p, fromStart);
                lifeOffset = o; lifePartial = p;
                return lines;
            }
            catch { return new List<string>(); }
        }

        public string FolderName { get { return curFolder == null ? "" : Path.GetFileName(curFolder); } }
    }

    // Watches every detected Logs folder (Escape from Tarkov and Escape from Tarkov: Arena) at the same time.
    class LogHub
    {
        readonly List<Watcher> watchers = new List<Watcher>();
        public List<string> CustomDirs = new List<string>();
        public string CustomLogsPath = "";
        public Action OnRaidStart, OnRaidEnd;
        DateTime lastSearch = DateTime.MinValue;
        bool inRaid;

        public bool InRaid { get { return inRaid; } }
        public int RootCount { get { return watchers.Count; } }

        public string RootsText()
        {
            return watchers.Count == 0 ? "not found yet" : string.Join("; ", watchers.Select(w => w.LogsRoot).ToArray());
        }

        public void ResetRoots()
        {
            watchers.Clear();
            lastSearch = DateTime.MinValue;
        }

        void Search()
        {
            if ((DateTime.Now - lastSearch).TotalSeconds < 10) return;
            lastSearch = DateTime.Now;
            foreach (var root in Watcher.FindLogsRoots(CustomLogsPath, CustomDirs))
            {
                if (watchers.Any(x => x.LogsRoot.Equals(root, StringComparison.OrdinalIgnoreCase))) continue;
                bool arena = Watcher.IsArenaRoot(root);
                var w = new Watcher { LogsRoot = root, Arena = arena, ProcessName = arena ? "EscapeFromTarkovArena" : "EscapeFromTarkov" };
                w.OnRaidStart = Start;
                w.OnRaidEnd = End;
                watchers.Add(w);
                Log.W("logs root: " + root + (arena ? " (Arena)" : " (Escape from Tarkov)"));
            }
        }

        void Start()
        {
            if (inRaid) return;
            inRaid = true;
            if (OnRaidStart != null) OnRaidStart();
        }

        void End()
        {
            if (!inRaid || watchers.Any(w => w.InRaid)) return;
            inRaid = false;
            if (OnRaidEnd != null) OnRaidEnd();
        }

        public void Tick()
        {
            Search();
            foreach (var w in watchers) w.Tick(true);
        }
    }

    // Tray app
    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray = new NotifyIcon();
        readonly AudioCtl audio = new AudioCtl();
        readonly LogHub watcher = new LogHub();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem miHeader = new ToolStripMenuItem("SILENTIVM");
        readonly ToolStripMenuItem miStatus = new ToolStripMenuItem("Status");
        readonly ToolStripMenuItem miToggle = new ToolStripMenuItem("Disable");
        readonly ToolStripMenuItem miMode = new ToolStripMenuItem("Raid Audio Mode");
        readonly ToolStripMenuItem miFadeMute = new ToolStripMenuItem("Fade && Mute");
        readonly ToolStripMenuItem miFadePause = new ToolStripMenuItem("Fade && Pause");
        readonly ToolStripMenuItem miDuck = new ToolStripMenuItem("Duck Volume");
        readonly ToolStripMenuItem miPause = new ToolStripMenuItem("Pause Media");
        readonly ToolStripMenuItem miDuckLevel = new ToolStripMenuItem("Duck Level");
        readonly ToolStripMenuItem miApps = new ToolStripMenuItem("Apps");
        readonly ToolStripMenuItem miTest = new ToolStripMenuItem("Test");
        readonly ToolStripMenuItem miStartup = new ToolStripMenuItem("Start with Windows");
        readonly ToolStripMenuItem miConfig = new ToolStripMenuItem("Open config.json");
        readonly ToolStripMenuItem miExit = new ToolStripMenuItem("Exit");
        readonly int[] duckLevels = { 5, 10, 15, 20, 25, 30, 50 };
        Icon iconNormal, iconDim;
        Config cfg;
        bool busy;
        int tickCount;
        EventWaitHandle exitSignal;
        readonly Control Control = new Control();

        public TrayApp()
        {
            cfg = Config.Load(true) ?? new Config();
            cfg.Sanitize();
            audio.Cfg = cfg;
            LoadIcons();
            audio.RecoverIfNeeded();
            audio.Apply(cfg);
            ApplyStartup();

            miHeader.Enabled = false;
            miHeader.Font = new Font(miHeader.Font, FontStyle.Bold);
            miStatus.Enabled = false;
            miToggle.Click += (s, e) => ToggleEnabled();
            miFadeMute.Click += (s, e) => SetMode(Config.ModeFadeMute);
            miFadePause.Click += (s, e) => SetMode(Config.ModeFadePause);
            miDuck.Click += (s, e) => SetMode(Config.ModeDuck);
            miPause.Click += (s, e) => SetMode(Config.ModePause);
            miMode.DropDownItems.Add(miFadeMute);
            miMode.DropDownItems.Add(miFadePause);
            miMode.DropDownItems.Add(miDuck);
            miMode.DropDownItems.Add(miPause);
            foreach (int lvl in duckLevels)
            {
                int l = lvl;
                var it = new ToolStripMenuItem(l + "%") { Tag = l };
                it.Click += (s, e) => { cfg.duckPercent = l; cfg.Save(); audio.Apply(cfg); ReapplyIfActive("duck level changed"); };
                miDuckLevel.DropDownItems.Add(it);
            }
            miTest.Click += (s, e) => TestToggle();
            miStartup.Click += (s, e) => { cfg.startWithWindows = !cfg.startWithWindows; cfg.Save(); ApplyStartup(); };
            miConfig.Click += (s, e) => OpenConfig();
            miExit.Click += (s, e) => ExitApp();

            menu.Items.Add(miHeader);
            menu.Items.Add(miStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miToggle);
            menu.Items.Add(miMode);
            menu.Items.Add(miDuckLevel);
            menu.Items.Add(miApps);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miTest);
            menu.Items.Add(miStartup);
            menu.Items.Add(miConfig);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miExit);
            menu.Opening += (s, e) => RefreshUi();

            tray.Icon = iconNormal;
            tray.Text = "SILENTIVM";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;

            watcher.CustomLogsPath = cfg.logsPath;
            watcher.CustomDirs = cfg.logDirs;
            Log.W("SILENTIVM started. logs roots: " + watcher.RootsText() + ", mode=" + cfg.mode + ", targets=[" + string.Join(", ", cfg.targets.ToArray()) + "], enabled=" + cfg.enabled);

            watcher.OnRaidStart = () => { if (cfg.enabled) audio.Begin("raid start", false); };
            watcher.OnRaidEnd = () => { audio.End("raid end", true); };

            exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "SILENTIVM_EXIT");
            var ctl = Control; // create handle on UI thread
            var th = new Thread(() => { exitSignal.WaitOne(); try { ctl.BeginInvoke((Action)ExitApp); } catch { } });
            th.IsBackground = true; th.Start();

            Application.ApplicationExit += (s, e) => audio.RestoreNow("app exit");
            AppDomain.CurrentDomain.ProcessExit += (s, e) => audio.RestoreNow("process exit");
            SystemEvents.SessionEnding += (s, e) => audio.RestoreNow("session ending");

            timer.Interval = 1000;
            timer.Tick += (s, e) => Tick();
            timer.Start();
            Tick();
        }

        static Icon LoadIconResource(string name)
        {
            try
            {
                using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                    if (st != null) return new Icon(st, SystemInformation.SmallIconSize);
            }
            catch { }
            try
            {
                string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
                if (File.Exists(p)) return new Icon(p, SystemInformation.SmallIconSize);
            }
            catch { }
            return null;
        }

        void LoadIcons()
        {
            iconNormal = LoadIconResource("silentium.ico");
            if (iconNormal == null) { try { iconNormal = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { iconNormal = SystemIcons.Application; } }
            iconDim = LoadIconResource("silentium_dim.ico") ?? iconNormal;
        }

        void Tick()
        {
            if (busy) return;
            busy = true;
            try
            {
                if (tickCount % 3 == 0 && Config.ChangedOnDisk()) ReloadConfig();
                watcher.Tick();
                tickCount++;
                if (audio.Active && !audio.TestActive && tickCount % 2 == 0) audio.Keep();
                var want = audio.Active ? iconDim : iconNormal;
                if (tray.Icon != want) tray.Icon = want;
            }
            catch (Exception ex) { Log.W("tick error: " + ex.Message); }
            finally { busy = false; }
        }

        void ReloadConfig()
        {
            var c = Config.Load(false);
            if (c == null) return;
            bool logsChanged = c.logsPath != cfg.logsPath || !c.logDirs.SequenceEqual(cfg.logDirs, StringComparer.OrdinalIgnoreCase);
            bool audioChanged = c.mode != cfg.mode || c.duckPercent != cfg.duckPercent ||
                !c.targets.SequenceEqual(cfg.targets, StringComparer.OrdinalIgnoreCase);
            bool wasEnabled = cfg.enabled;
            cfg = c; audio.Cfg = cfg;
            audio.Apply(cfg);
            ApplyStartup();
            if (logsChanged) { watcher.CustomLogsPath = cfg.logsPath; watcher.CustomDirs = cfg.logDirs; watcher.ResetRoots(); }
            Log.W("config.json reloaded");
            if (wasEnabled && !cfg.enabled) audio.End("disabled", true);
            else if (!wasEnabled && cfg.enabled && watcher.InRaid) audio.Begin("enabled during raid", false);
            else if (audioChanged) ReapplyIfActive("settings changed");
        }

        // If audio is currently changed for a raid, restore it and apply the new settings.
        void ReapplyIfActive(string why)
        {
            if (!audio.Active || audio.TestActive) return;
            audio.End(why, false);
            if (cfg.enabled && watcher.InRaid) audio.Begin(why, false);
        }

        static string ModeName(string m)
        {
            if (m == Config.ModeFadePause) return "Fade & Pause";
            if (m == Config.ModeDuck) return "Duck Volume";
            if (m == Config.ModePause) return "Pause Media";
            return "Fade & Mute";
        }

        static string AppLabel(string p)
        {
            switch (p.ToLowerInvariant())
            {
                case "chrome": return "Chrome";
                case "spotify": return "Spotify";
                case "msedge": return "Edge";
                case "firefox": return "Firefox";
                case "brave": return "Brave";
                case "opera": return "Opera GX";
                default: return p;
            }
        }

        void RefreshUi()
        {
            string st = !cfg.enabled ? "Disabled"
                : watcher.RootCount == 0 ? "Waiting for Tarkov logs"
                : watcher.InRaid ? (audio.Active ? "In raid, audio " + ((audio.ActiveMode == Config.ModePause || audio.ActiveMode == Config.ModeFadePause) ? "paused" : audio.ActiveMode == Config.ModeDuck ? "ducked" : "muted") : "In raid")
                : "Watching, out of raid";
            if (audio.TestActive) st = "Test active";
            miStatus.Text = "Status: " + st;
            miToggle.Text = cfg.enabled ? "Disable" : "Enable";
            miFadeMute.Checked = cfg.mode == Config.ModeFadeMute;
            miFadePause.Checked = cfg.mode == Config.ModeFadePause;
            miDuck.Checked = cfg.mode == Config.ModeDuck;
            miPause.Checked = cfg.mode == Config.ModePause;
            miMode.Text = "Raid Audio Mode: " + ModeName(cfg.mode);
            foreach (ToolStripMenuItem it in miDuckLevel.DropDownItems) it.Checked = (int)it.Tag == cfg.duckPercent;
            miDuckLevel.Text = "Duck Level: " + cfg.duckPercent + "%";
            miApps.DropDownItems.Clear();
            foreach (var p in cfg.processes)
            {
                string proc = p;
                var it = new ToolStripMenuItem(AppLabel(proc)) { Checked = cfg.HasTarget(proc), CheckOnClick = false };
                it.Click += (s, e) =>
                {
                    cfg.SetTarget(proc, !cfg.HasTarget(proc));
                    cfg.Save();
                    Log.W("targets=[" + string.Join(", ", cfg.targets.ToArray()) + "]");
                    ReapplyIfActive("apps changed");
                };
                miApps.DropDownItems.Add(it);
            }
            miTest.Text = audio.TestActive ? "End Test" : "Test " + ModeName(cfg.mode);
            miTest.Enabled = !audio.Active || audio.TestActive;
            miStartup.Checked = cfg.startWithWindows;
            string tip = "SILENTIVM: " + st;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        void SetMode(string m)
        {
            if (cfg.mode == m) return;
            cfg.mode = m; cfg.Save();
            audio.Apply(cfg);
            Log.W("mode=" + m);
            ReapplyIfActive("mode changed");
        }

        void ToggleEnabled()
        {
            cfg.enabled = !cfg.enabled;
            cfg.Save();
            Log.W(cfg.enabled ? "enabled" : "disabled");
            if (!cfg.enabled) audio.End("disabled", true);
            else if (watcher.InRaid) audio.Begin("enabled during raid", false);
        }

        void TestToggle()
        {
            audio.TestToggle();
            if (!audio.Active && cfg.enabled && watcher.InRaid) audio.Begin("still in raid after test", false);
        }

        void OpenConfig()
        {
            try
            {
                if (!File.Exists(Config.FilePath)) cfg.Save();
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + Config.FilePath + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.W("open config error: " + ex.Message); }
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        void ApplyStartup()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) return;
                    if (cfg.startWithWindows) k.SetValue("SILENTIVM", "\"" + Application.ExecutablePath + "\"");
                    else if (k.GetValue("SILENTIVM") != null) k.DeleteValue("SILENTIVM", false);
                }
            }
            catch (Exception ex) { Log.W("startup setting error: " + ex.Message); }
        }

        void ExitApp()
        {
            timer.Stop();
            audio.RestoreNow("exit");
            tray.Visible = false;
            Log.W("SILENTIVM exited");
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { audio.RestoreNow("dispose"); tray.Dispose(); }
            base.Dispose(disposing);
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // SILENTIVM.exe --exit asks the running instance to restore audio and quit.
            if (args.Length >= 1 && args[0] == "--exit")
            {
                try { EventWaitHandle.OpenExisting("SILENTIVM_EXIT").Set(); } catch { }
                return 0;
            }
            // Internal crash safe watchdog. Waits for the main process and restores audio if it died mid raid.
            if (args.Length >= 2 && args[0] == "--watchdog")
            {
                var cc = new AudioCtl();
                cc.Cfg = Config.Load(false) ?? new Config();
                try { var p = Process.GetProcessById(int.Parse(args[1])); p.WaitForExit(); } catch { }
                Thread.Sleep(300);
                cc.RecoverIfNeeded();
                return 0;
            }

            bool created;
            using (var m = new Mutex(true, "SILENTIVM_SINGLE", out created))
            {
                if (!created) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => { Log.W("UI exception: " + e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Log.W("unhandled: " + e.ExceptionObject);
                    try { var c = new AudioCtl(); c.Cfg = Config.Load(false); c.RecoverIfNeeded(); } catch { }
                };
                try
                {
                    var wd = new ProcessStartInfo(Application.ExecutablePath, "--watchdog " + Process.GetCurrentProcess().Id) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                    Process.Start(wd);
                }
                catch (Exception ex) { Log.W("watchdog start failed: " + ex.Message); }
                try { Application.Run(new TrayApp()); }
                catch (Exception ex) { Log.W("fatal: " + ex); try { var c = new AudioCtl(); c.Cfg = Config.Load(false); c.RecoverIfNeeded(); } catch { } }
            }
            return 0;
        }
    }
}
