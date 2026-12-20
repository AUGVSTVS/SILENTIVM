// SILENTIVM
// Automatic raid audio control for Escape from Tarkov.
// Copyright (c) 2026 AVGVSTVS. MIT License.
//
// What it does
//   Watches the plain text log files that Escape from Tarkov writes to its Logs folder.
//   When a raid starts, the chosen apps (Chrome, Spotify, Edge, Firefox, Brave, Opera GX, ...)
//   are faded and muted, ducked, or paused. When the raid ends (extract, death, or leaving),
//   their audio is restored exactly as it was.
//
// Safety
//   Read only log tailing. No game file edits, no memory reading, no injection,
//   no overlays, no network calls. Audio is controlled through the normal Windows
//   Core Audio mixer and the Windows media session controls.
//
// Build
//   Run build.ps1. It uses the csc.exe compiler that ships with .NET Framework 4.x on Windows.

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
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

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

    // ------------------------------------------------------------------
    // Settings (config.json next to the executable)
    // ------------------------------------------------------------------
    class Config
    {
        public const string ModeFadeMute = "fadeMute";
        public const string ModeDuck = "duck";
        public const string ModePause = "pause";

        // Custom Tarkov Logs folder. Empty means auto detect (Steam and BSG Launcher installs).
        public string logsPath = "";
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
            if (m == "duck" || m == "duckvolume") return ModeDuck;
            if (m == "pause" || m == "pausemedia") return ModePause;
            return ModeFadeMute;
        }

        public void Sanitize()
        {
            if (logsPath == null) logsPath = "";
            logsPath = logsPath.Trim().Trim('"');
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

    // ------------------------------------------------------------------
    // Windows Core Audio (per app volume mixer sessions)
    // ------------------------------------------------------------------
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

        public class Sess
        {
            public string Id;
            public uint Pid;
            public string Proc;
            public float Vol;
            public bool Mute;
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

    // ------------------------------------------------------------------
    // Windows media session controls (GSMTC), used by Pause Media mode.
    // Talks to the WinRT API directly so no extra packages are needed.
    // ------------------------------------------------------------------
    static class MediaSessions
    {
        [DllImport("combase.dll")] static extern int RoInitialize(uint type);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int len, out IntPtr h);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);
        [DllImport("combase.dll")] static extern IntPtr WindowsGetStringRawBuffer(IntPtr h, out uint len);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnReqAsync(IntPtr self, out IntPtr op);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetPtr(IntPtr self, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetStatus(IntPtr self, out int status);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetHString(IntPtr self, out IntPtr h);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetSize(IntPtr self, out uint n);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetAt(IntPtr self, uint i, out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint FnRelease(IntPtr self);

        static readonly Guid IID_ManagerStatics = new Guid("2050c4ee-11a0-57de-aed7-c97c70338245");
        static bool roInit;

        static IntPtr Slot(IntPtr obj, int index)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(obj);
            return Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
        }

        static T Fn<T>(IntPtr obj, int index) where T : class
        {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Slot(obj, index), typeof(T));
        }

        static void Release(IntPtr p)
        {
            if (p != IntPtr.Zero) Fn<FnRelease>(p, 2)(p);
        }

        // IAsyncOperation vtable: IInspectable (0..5), IAsyncInfo (6..10), put_Completed (11), get_Completed (12), GetResults (13).
        // IAsyncInfo.get_Status is slot 7. AsyncStatus: 0 Started, 1 Completed, 2 Canceled, 3 Error.
        static bool WaitOp(IntPtr op, out IntPtr result, bool wantResult)
        {
            result = IntPtr.Zero;
            if (op == IntPtr.Zero) return false;
            try
            {
                var getStatus = Fn<FnGetStatus>(op, 7);
                int st = 0;
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    if (getStatus(op, out st) != 0) return false;
                    if (st != 0) break;
                    if (sw.ElapsedMilliseconds > 3000) return false;
                    Thread.Sleep(15);
                }
                if (st != 1) return false;
                if (wantResult && Fn<FnGetPtr>(op, 13)(op, out result) != 0) return false;
                return true;
            }
            finally { Release(op); }
        }

        static IntPtr GetManager()
        {
            if (!roInit) { RoInitialize(1); roInit = true; }
            IntPtr hs, factory = IntPtr.Zero, op;
            if (WindowsCreateString("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager",
                "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager".Length, out hs) != 0) return IntPtr.Zero;
            try
            {
                Guid iid = IID_ManagerStatics;
                if (RoGetActivationFactory(hs, ref iid, out factory) != 0 || factory == IntPtr.Zero) return IntPtr.Zero;
                if (Fn<FnReqAsync>(factory, 6)(factory, out op) != 0) return IntPtr.Zero;
                IntPtr mgr;
                return WaitOp(op, out mgr, true) ? mgr : IntPtr.Zero;
            }
            finally
            {
                Release(factory);
                WindowsDeleteString(hs);
            }
        }

        public class MediaSession
        {
            public IntPtr Ptr;
            public string SourceApp;
            public int Status; // 4 Playing, 5 Paused
        }

        // Known media session ids that do not contain the process name.
        static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "chrome", new[] { "chrome" } },
            { "spotify", new[] { "spotify" } },
            { "msedge", new[] { "msedge", "edge" } },
            { "firefox", new[] { "firefox", "308046b0af4a39cb" } },
            { "brave", new[] { "brave" } },
            { "opera", new[] { "opera" } },
        };

        public static bool Matches(string sourceApp, IEnumerable<string> processes)
        {
            if (string.IsNullOrEmpty(sourceApp)) return false;
            string src = sourceApp.ToLowerInvariant();
            foreach (var p0 in processes)
            {
                string p = Config.CleanProcess(p0).ToLowerInvariant();
                if (p.Length == 0) continue;
                string[] al;
                if (!Aliases.TryGetValue(p, out al)) al = new[] { p };
                foreach (var a in al) if (src.Contains(a)) return true;
            }
            return false;
        }

        static string ReadHString(IntPtr h)
        {
            if (h == IntPtr.Zero) return "";
            uint len;
            IntPtr buf = WindowsGetStringRawBuffer(h, out len);
            string s = buf == IntPtr.Zero ? "" : Marshal.PtrToStringUni(buf, (int)len);
            WindowsDeleteString(h);
            return s ?? "";
        }

        // Returns the current media sessions, or null when GSMTC is unavailable.
        public static List<MediaSession> List()
        {
            IntPtr mgr = IntPtr.Zero, view = IntPtr.Zero;
            try
            {
                mgr = GetManager();
                if (mgr == IntPtr.Zero) return null;
                // IGlobalSystemMediaTransportControlsSessionManager.GetSessions is slot 7.
                if (Fn<FnGetPtr>(mgr, 7)(mgr, out view) != 0 || view == IntPtr.Zero) return null;
                uint n;
                // IVectorView.GetSize is slot 7, GetAt is slot 6.
                if (Fn<FnGetSize>(view, 7)(view, out n) != 0) return null;
                var res = new List<MediaSession>();
                for (uint i = 0; i < n; i++)
                {
                    IntPtr s;
                    if (Fn<FnGetAt>(view, 6)(view, i, out s) != 0 || s == IntPtr.Zero) continue;
                    var ms = new MediaSession { Ptr = s, Status = -1 };
                    IntPtr h;
                    // Session.SourceAppUserModelId is slot 6, GetPlaybackInfo is slot 9.
                    ms.SourceApp = Fn<FnGetHString>(s, 6)(s, out h) == 0 ? ReadHString(h) : "";
                    IntPtr info;
                    if (Fn<FnGetPtr>(s, 9)(s, out info) == 0 && info != IntPtr.Zero)
                    {
                        int st;
                        // PlaybackInfo.PlaybackStatus is slot 7.
                        if (Fn<FnGetStatus>(info, 7)(info, out st) == 0) ms.Status = st;
                        Release(info);
                    }
                    res.Add(ms);
                }
                return res;
            }
            catch (Exception ex) { Log.W("media session error: " + ex.Message); return null; }
            finally { Release(view); Release(mgr); }
        }

        public static void Free(List<MediaSession> list)
        {
            if (list == null) return;
            foreach (var m in list) Release(m.Ptr);
        }

        static bool Command(MediaSession m, int slot)
        {
            try
            {
                IntPtr op;
                if (Fn<FnReqAsync>(m.Ptr, slot)(m.Ptr, out op) != 0) return false;
                IntPtr ignore;
                return WaitOp(op, out ignore, false);
            }
            catch { return false; }
        }

        // Session.TryPlayAsync is slot 10, TryPauseAsync is slot 11.
        public static bool TryPause(MediaSession m) { return Command(m, 11); }
        public static bool TryPlay(MediaSession m) { return Command(m, 10); }
    }

    // Media key fallback for apps that do not expose a Windows media session.
    static class MediaKeys
    {
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        const byte VK_MEDIA_PLAY_PAUSE = 0xB3;

        public static void PlayPause()
        {
            keybd_event(VK_MEDIA_PLAY_PAUSE, 0, 0, UIntPtr.Zero);
            keybd_event(VK_MEDIA_PLAY_PAUSE, 0, 2, UIntPtr.Zero);
        }

        public static bool AnyTargetRunning(IEnumerable<string> processes)
        {
            foreach (var p in processes)
            {
                try
                {
                    var ps = Process.GetProcessesByName(Config.CleanProcess(p));
                    bool r = ps.Length > 0;
                    foreach (var x in ps) x.Dispose();
                    if (r) return true;
                }
                catch { }
            }
            return false;
        }
    }

    // ------------------------------------------------------------------
    // Audio controller: applies the raid mode and restores afterwards.
    // ------------------------------------------------------------------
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
        readonly HashSet<string> pausedByUs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // media session source ids
        bool pausedByKey;

        public void Apply(Config c)
        {
            lock (lk)
            {
                mode = c.mode; duckPercent = c.duckPercent; fadeMs = c.fadeMs;
                targets = new List<string>(c.targets);
            }
        }

        public string CurrentMode { get { lock (lk) { return mode; } } }

        List<string> KnownProcesses(Config c) { return c.processes.Concat(c.targets).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        public Config Cfg;

        // ---------- crash safe state ----------
        void Persist()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("mode=" + ActiveMode);
                sb.AppendLine("ref=" + refVol.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("key=" + (pausedByKey ? "1" : "0"));
                foreach (var kv in saved) sb.AppendLine("vol=" + kv.Value.ToString(CultureInfo.InvariantCulture) + "\t" + kv.Key);
                foreach (var p in savedProcs) sb.AppendLine("proc=" + p);
                foreach (var p in pausedByUs) sb.AppendLine("paused=" + p);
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
                    var paused = new List<string>();
                    foreach (var line in File.ReadAllLines(StatePath))
                    {
                        float v;
                        if (line.StartsWith("mode=")) m = line.Substring(5).Trim();
                        else if (line.StartsWith("ref=")) float.TryParse(line.Substring(4), NumberStyles.Float, CultureInfo.InvariantCulture, out rv);
                        else if (line.StartsWith("key=")) key = line.Substring(4).Trim() == "1";
                        else if (line.StartsWith("proc=")) procs.Add(line.Substring(5).Trim());
                        else if (line.StartsWith("paused=")) paused.Add(line.Substring(7));
                        else if (line.StartsWith("vol="))
                        {
                            var p = line.Substring(4).Split('\t');
                            if (p.Length == 2 && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) ids[p[1]] = v;
                        }
                    }
                    if (procs.Count == 0 && Cfg != null) foreach (var p in KnownProcesses(Cfg)) procs.Add(p);
                    int n = 0;
                    if (m == Config.ModePause)
                    {
                        n = ResumeSessions(paused, key, procs);
                    }
                    else
                    {
                        bool wasMute = m != Config.ModeDuck;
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

        // ---------- raid start ----------
        public bool Begin(string why, bool test)
        {
            lock (lk)
            {
                if (Active) { if (!test) TestActive = false; return true; }
                bool ok;
                if (mode == Config.ModePause) ok = BeginPause(why);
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
            pausedByUs.Clear(); pausedByKey = false;
            var sessions = MediaSessions.List();
            int matched = 0;
            if (sessions != null)
            {
                foreach (var m in sessions)
                {
                    if (!MediaSessions.Matches(m.SourceApp, targets)) continue;
                    matched++;
                    if (m.Status == 4 && MediaSessions.TryPause(m)) pausedByUs.Add(m.SourceApp);
                }
                MediaSessions.Free(sessions);
            }
            if (pausedByUs.Count > 0)
            {
                Log.W(why + ": paused " + pausedByUs.Count + " media session(s): " + string.Join(", ", pausedByUs.ToArray()));
                return true;
            }
            if (matched > 0)
            {
                Log.W(why + ": target media is not playing, armed in case it starts during the raid");
                return true;
            }
            // No Windows media session for the targets. Fall back to the play/pause media key,
            // only when a target app plays audio and no other app owns the current media session.
            bool otherMedia = sessions != null && sessions.Any(m => m.Status == 4);
            bool audible = Audio.Sessions(targets).Any(s => !s.Mute && s.Vol > 0.0005f);
            if (!otherMedia && audible && MediaKeys.AnyTargetRunning(targets))
            {
                MediaKeys.PlayPause();
                pausedByKey = true;
                Log.W(why + ": paused with the media key (no media session found)");
                return true;
            }
            Log.W(why + ": nothing to pause yet, armed in case media starts during the raid");
            return true;
        }

        // ---------- during a raid ----------
        // Catches sessions or players that start later (new tab, next track, app launched mid raid).
        public void Keep()
        {
            lock (lk)
            {
                if (!Active) return;
                try
                {
                    if (ActiveMode == Config.ModePause)
                    {
                        var sessions = MediaSessions.List();
                        if (sessions == null) return;
                        bool changed = false;
                        foreach (var m in sessions)
                        {
                            if (MediaSessions.Matches(m.SourceApp, targets) && m.Status == 4 && MediaSessions.TryPause(m))
                            { pausedByUs.Add(m.SourceApp); changed = true; }
                        }
                        MediaSessions.Free(sessions);
                        if (changed) { Persist(); Log.W("paused target media that started during raid"); }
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

        // ---------- raid end ----------
        public void End(string why, bool fade)
        {
            lock (lk)
            {
                if (!Active) { ClearPersist(); return; }
                try
                {
                    if (ActiveMode == Config.ModePause)
                    {
                        int n = ResumeSessions(pausedByUs.ToList(), pausedByKey, savedProcs.Count > 0 ? savedProcs : new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase));
                        Log.W(why + ": resumed " + n + " media session(s)");
                    }
                    else
                    {
                        bool wasMute = ActiveMode != Config.ModeDuck;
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
                saved.Clear(); savedProcs.Clear(); pausedByUs.Clear(); pausedByKey = false;
                ClearPersist();
            }
        }

        int ResumeSessions(List<string> sources, bool key, IEnumerable<string> procs)
        {
            int n = 0;
            if (sources.Count > 0)
            {
                var sessions = MediaSessions.List();
                if (sessions != null)
                {
                    foreach (var m in sessions)
                        if (sources.Contains(m.SourceApp, StringComparer.OrdinalIgnoreCase) && m.Status != 4 && MediaSessions.TryPlay(m)) n++;
                    MediaSessions.Free(sessions);
                }
            }
            else if (key)
            {
                // Only press play again if the target is still silent, meaning it is still paused.
                bool audible = Audio.Sessions(procs).Any(s => !s.Mute && s.Vol > 0.0005f);
                if (!audible) { MediaKeys.PlayPause(); n++; }
            }
            return n;
        }

        // Emergency restore, no fade.
        public void RestoreNow(string why) { try { End(why, false); } catch { } }

        public void TestToggle()
        {
            bool wasTest = TestActive;
            if (Active && TestActive) End("test", true);
            else if (!Active) Begin("test", true);
            GC.KeepAlive(wasTest);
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

    // ------------------------------------------------------------------
    // Tarkov log watcher (read only)
    // ------------------------------------------------------------------
    class Watcher
    {
        public string LogsRoot;
        public string CustomLogsPath = "";
        string curFolder, curFile;
        long offset;
        string partial = "";
        public bool InRaid { get; private set; }
        public string LastEvent = "none";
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

        public static List<string> FindCandidates(string custom)
        {
            var cands = new List<string>();
            if (!string.IsNullOrEmpty(custom)) AddGameDir(cands, Environment.ExpandEnvironmentVariables(custom));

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
                AddGameDir(cands, Path.Combine(lib, "steamapps", "common", "Escape from Tarkov"));

            // Default BSG Launcher location on every fixed drive.
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    AddGameDir(cands, Path.Combine(d.RootDirectory.FullName, "Battlestate Games", "Escape from Tarkov"));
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
            var cands = FindCandidates(null);
            foreach (var c in cands) if (HasLogs(c)) return c;
            foreach (var c in cands) if (Directory.Exists(c)) return c;
            return null;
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
                if (!first && InRaid) { InRaid = false; LastEvent = "raid end (new game launch)"; Log.W("RAID END (new Tarkov log folder)"); if (live && OnRaidEnd != null) OnRaidEnd(); }
                curFolder = folder; curFile = file;
                Log.W("watching " + file);
                // Read the existing content to learn the current state.
                long o = 0; string p = "";
                List<string> lines;
                try { lines = ReadLines(file, ref o, ref p, true); } catch { return; }
                offset = o; partial = p;
                bool was = InRaid; InRaid = false;
                foreach (var ln in lines) Classify(ln);
                bool running = IsTarkovRunning();
                if (!running && InRaid) InRaid = false;
                if (live && InRaid && !was) { LastEvent = "in raid (detected on attach)"; Log.W("RAID START (already in raid when attached)"); if (OnRaidStart != null) OnRaidStart(); }
                if (live && !InRaid && was) { if (OnRaidEnd != null) OnRaidEnd(); }
                return;
            }

            List<string> fresh;
            try { long o = offset; string p = partial; fresh = ReadLines(file, ref o, ref p, false); offset = o; partial = p; }
            catch { return; }
            foreach (var ln in fresh)
            {
                int c = Classify(ln);
                if (c == 1) { LastEvent = "raid start " + Ts(ln); Log.W("RAID START at " + Ts(ln)); if (live && OnRaidStart != null) OnRaidStart(); }
                else if (c == -1) { LastEvent = "raid end " + Ts(ln); Log.W("RAID END at " + Ts(ln)); if (live && OnRaidEnd != null) OnRaidEnd(); }
            }

            // If Tarkov closes during a raid, treat the raid as ended.
            if ((DateTime.Now - lastProcCheck).TotalSeconds >= 3)
            {
                lastProcCheck = DateTime.Now;
                bool running = IsTarkovRunning();
                if (!running && tarkovRunning && InRaid)
                {
                    InRaid = false; LastEvent = "raid end (Tarkov closed)"; Log.W("RAID END (Tarkov closed during raid)");
                    if (live && OnRaidEnd != null) OnRaidEnd();
                }
                tarkovRunning = running;
            }
        }

        public static bool IsTarkovRunning()
        {
            try { var ps = Process.GetProcessesByName("EscapeFromTarkov"); bool r = ps.Length > 0; foreach (var p in ps) p.Dispose(); return r; } catch { return false; }
        }

        public string FolderName { get { return curFolder == null ? "" : Path.GetFileName(curFolder); } }
    }

    // ------------------------------------------------------------------
    // Tray app
    // ------------------------------------------------------------------
    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray = new NotifyIcon();
        readonly AudioCtl audio = new AudioCtl();
        readonly Watcher watcher = new Watcher();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem miHeader = new ToolStripMenuItem("SILENTIVM");
        readonly ToolStripMenuItem miStatus = new ToolStripMenuItem("Status");
        readonly ToolStripMenuItem miToggle = new ToolStripMenuItem("Disable");
        readonly ToolStripMenuItem miMode = new ToolStripMenuItem("Raid Audio Mode");
        readonly ToolStripMenuItem miFadeMute = new ToolStripMenuItem("Fade && Mute");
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
            miDuck.Click += (s, e) => SetMode(Config.ModeDuck);
            miPause.Click += (s, e) => SetMode(Config.ModePause);
            miMode.DropDownItems.Add(miFadeMute);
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
            watcher.LogsRoot = watcher.FindLogsRoot();
            Log.W("SILENTIVM started. logs root: " + (watcher.LogsRoot ?? "not found yet") + ", mode=" + cfg.mode + ", targets=[" + string.Join(", ", cfg.targets.ToArray()) + "], enabled=" + cfg.enabled);
            if (watcher.LogsRoot == null)
                tray.ShowBalloonTip(6000, "SILENTIVM", "Escape from Tarkov logs not found yet. Set logsPath in config.json if the game is installed in a custom folder.", ToolTipIcon.Info);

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
                watcher.Tick(true);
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
            bool logsChanged = c.logsPath != cfg.logsPath;
            bool audioChanged = c.mode != cfg.mode || c.duckPercent != cfg.duckPercent ||
                !c.targets.SequenceEqual(cfg.targets, StringComparer.OrdinalIgnoreCase);
            bool wasEnabled = cfg.enabled;
            cfg = c; audio.Cfg = cfg;
            audio.Apply(cfg);
            ApplyStartup();
            if (logsChanged) { watcher.CustomLogsPath = cfg.logsPath; watcher.ResetRoot(); }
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
                : watcher.LogsRoot == null ? "Waiting for Tarkov logs"
                : watcher.InRaid ? (audio.Active ? "In raid, audio " + (audio.ActiveMode == Config.ModePause ? "paused" : audio.ActiveMode == Config.ModeDuck ? "ducked" : "muted") : "In raid")
                : "Watching, out of raid";
            if (audio.TestActive) st = "Test active";
            miStatus.Text = "Status: " + st;
            miToggle.Text = cfg.enabled ? "Disable" : "Enable";
            miFadeMute.Checked = cfg.mode == Config.ModeFadeMute;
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
        [DllImport("kernel32.dll")] static extern bool SetProcessShutdownParameters(uint level, uint flags);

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
                try { SetProcessShutdownParameters(0x3FF, 0); } catch { }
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
