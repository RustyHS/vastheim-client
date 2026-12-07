using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine.LowLevel;

namespace RustyCrowd
{
    // Misst, wie lange jeder Schritt von Unitys Frame-Schleife dauert (Animation, Physik, Rendern, Skripte ...),
    // indem zwischen alle Schritte kleine Zeitstempel-Systeme gehaengt werden. Nur im Messlauf.
    public static class PhaseTimer
    {
        private struct MarkerTag { }

        private static readonly Dictionary<string, long> s_ticks = new Dictionary<string, long>();
        private static string s_cur;
        private static long s_curStart;
        public static bool Installed;

        public static void Install()
        {
            if (Installed) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var top = loop.subSystemList;
            for (int t = 0; t < top.Length; t++)
            {
                var phase = top[t];
                var subs = phase.subSystemList;
                if (subs == null || subs.Length == 0) continue;
                string pn = phase.type != null ? phase.type.Name : "?";
                var list = new List<PlayerLoopSystem>(subs.Length * 2 + 1);
                foreach (var sub in subs)
                {
                    string name = pn + "." + (sub.type != null ? sub.type.Name : "?");
                    list.Add(new PlayerLoopSystem { type = typeof(MarkerTag), updateDelegate = () => Mark(name) });
                    list.Add(sub);
                }
                list.Add(new PlayerLoopSystem { type = typeof(MarkerTag), updateDelegate = () => Mark(null) });
                phase.subSystemList = list.ToArray();
                top[t] = phase;
            }
            loop.subSystemList = top;
            PlayerLoop.SetPlayerLoop(loop);
            Installed = true;
        }

        // Langsame Frames einzeln festhalten: welche Schritte haben in GENAU diesem Frame die Zeit gefressen?
        public static readonly List<string> Slow = new List<string>();
        public static bool CaptureSlow;
        public static float SlowMs = 28f;
        private static readonly Dictionary<string, long> s_ft = new Dictionary<string, long>();
        private static long s_frameStart;
        private const string FirstPhase = "TimeUpdate.WaitForLastPresentationAndUpdateTime";

        private static void Mark(string next)
        {
            long now = Stopwatch.GetTimestamp();
            if (s_cur != null)
            {
                long d = now - s_curStart;
                s_ticks.TryGetValue(s_cur, out long v);
                s_ticks[s_cur] = v + d;
                if (CaptureSlow) { s_ft.TryGetValue(s_cur, out long w); s_ft[s_cur] = w + d; }
            }
            if (next == FirstPhase) FrameBoundary(now);
            s_cur = next;
            s_curStart = now;
        }

        private static void FrameBoundary(long now)
        {
            if (CaptureSlow && s_frameStart > 0)
            {
                double ms = (now - s_frameStart) * 1000.0 / Stopwatch.Frequency;
                if (ms > SlowMs && Slow.Count < 40)
                {
                    var l = new List<KeyValuePair<string, long>>(s_ft);
                    l.Sort((a, b) => b.Value.CompareTo(a.Value));
                    var sb = new System.Text.StringBuilder();
                    sb.Append(ms.ToString("0.0")).Append(" ms (Frame ").Append(UnityEngine.Time.frameCount).Append("):");
                    for (int i = 0; i < l.Count && i < 7; i++)
                        sb.Append(' ').Append(l[i].Key.Replace("PostLateUpdate.", "PLU.").Replace("PreLateUpdate.", "PreLU.")).Append('=').Append((l[i].Value * 1000.0 / Stopwatch.Frequency).ToString("0.0"));
                    sb.Append(" | ").Append(Prof.Current());
                    string mt = ScriptProbe.FrameTop(6);
                    if (mt != "") sb.Append(" | Methoden:").Append(mt);
                    Slow.Add(sb.ToString());
                }
            }
            s_ft.Clear();
            ScriptProbe.FrameClear();
            s_frameStart = now;
        }

        public static void Reset()
        {
            s_ticks.Clear();
            ScriptProbe.Reset();
            ListTimes.Clear();
        }

        // ms pro Frame, groesste zuerst
        public static List<KeyValuePair<string, double>> Top(int frames, int n)
        {
            var res = new List<KeyValuePair<string, double>>();
            double f = 1000.0 / Stopwatch.Frequency / Math.Max(1, frames);
            foreach (var kv in s_ticks) res.Add(new KeyValuePair<string, double>(kv.Key, kv.Value * f));
            foreach (var kv in ListTimes) res.Add(new KeyValuePair<string, double>("list." + kv.Key, kv.Value.Elapsed.TotalMilliseconds / Math.Max(1, frames)));
            ScriptProbe.AddTo(res, frames);
            res.Sort((a, b) => b.Value.CompareTo(a.Value));
            if (res.Count > n) res.RemoveRange(n, res.Count - n);
            return res;
        }

        // Zeit pro Valheim-Update-Liste (Character, BaseAI, MeleeWeaponTrail ...)
        public static readonly Dictionary<string, Stopwatch> ListTimes = new Dictionary<string, Stopwatch>();

        private static Stopwatch Sw(string scope)
        {
            if (!ListTimes.TryGetValue(scope, out var sw)) { sw = new Stopwatch(); ListTimes[scope] = sw; }
            return sw;
        }

        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.CustomFixedUpdate))]
        [HarmonyPrefix] private static void FPre(string profileScope) => Sw(profileScope).Start();
        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.CustomFixedUpdate))]
        [HarmonyPostfix] private static void FPost(string profileScope) => Sw(profileScope).Stop();

        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.CustomUpdate))]
        [HarmonyPrefix] private static void UPre(string profileScope) => Sw(profileScope).Start();
        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.CustomUpdate))]
        [HarmonyPostfix] private static void UPost(string profileScope) => Sw(profileScope).Stop();

        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.CustomLateUpdate))]
        [HarmonyPrefix] private static void LPre(string profileScope) => Sw(profileScope).Start();
        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.CustomLateUpdate))]
        [HarmonyPostfix] private static void LPost(string profileScope) => Sw(profileScope).Stop();

        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.UpdateAI))]
        [HarmonyPrefix] private static void APre(string profileScope) => Sw(profileScope).Start();
        [HarmonyPatch(typeof(MonoUpdatersExtra), nameof(MonoUpdatersExtra.UpdateAI))]
        [HarmonyPostfix] private static void APost(string profileScope) => Sw(profileScope).Stop();
    }
}

namespace RustyCrowd
{
    // Misst generisch alle Update/LateUpdate/FixedUpdate-Methoden von Spiel-Skripten (nur im Messlauf)
    public static class ScriptProbe
    {
        private static readonly System.Collections.Generic.Dictionary<System.Reflection.MethodBase, long> s_ticks =
            new System.Collections.Generic.Dictionary<System.Reflection.MethodBase, long>();
        public static int Patched;

        public static void Install(HarmonyLib.Harmony h)
        {
            var pre = new HarmonyLib.HarmonyMethod(typeof(ScriptProbe), nameof(Pre));
            var post = new HarmonyLib.HarmonyMethod(typeof(ScriptProbe), nameof(Post));
            foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = asm.GetName().Name;
                if (an.StartsWith("Unity") || an.StartsWith("System") || an.StartsWith("Mono") || an.StartsWith("BepInEx")
                    || an.StartsWith("0Harmony") || an.StartsWith("mscorlib") || an.StartsWith("netstandard") || an == "RustyCrowd") continue;
                System.Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                {
                    if (t == null || !typeof(UnityEngine.MonoBehaviour).IsAssignableFrom(t) || t.IsGenericTypeDefinition) continue;
                    foreach (var mn in new[] { "Update", "LateUpdate", "FixedUpdate" })
                    {
                        var m = t.GetMethod(mn, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly, null, System.Type.EmptyTypes, null);
                        if (m == null || m.IsAbstract || m.GetMethodBody() == null) continue;
                        try { h.Patch(m, pre, post); Patched++; } catch { }
                    }
                }
            }
        }

        // Gezielt einzelne Spielmethoden messen ("Typ.Methode", alle Ueberladungen), z. B. die Mob-KI
        public static void InstallNamed(HarmonyLib.Harmony h, string[] names)
        {
            var pre = new HarmonyLib.HarmonyMethod(typeof(ScriptProbe), nameof(Pre));
            var post = new HarmonyLib.HarmonyMethod(typeof(ScriptProbe), nameof(Post));
            foreach (var full in names)
            {
                int dot = full.LastIndexOf('.');
                if (dot <= 0) continue;
                var t = HarmonyLib.AccessTools.TypeByName(full.Substring(0, dot));
                string mn = full.Substring(dot + 1);
                if (t == null) continue;
                foreach (var m in HarmonyLib.AccessTools.GetDeclaredMethods(t))
                {
                    if (m.Name != mn || m.IsAbstract || m.IsGenericMethodDefinition || m.GetMethodBody() == null) continue;
                    try { h.Patch(m, pre, post); Patched++; } catch { }
                }
            }
        }

        private static void Pre(out long __state) => __state = System.Diagnostics.Stopwatch.GetTimestamp();

        private static void Post(System.Reflection.MethodBase __originalMethod, long __state)
        {
            long d = System.Diagnostics.Stopwatch.GetTimestamp() - __state;
            s_ticks.TryGetValue(__originalMethod, out long v);
            s_ticks[__originalMethod] = v + d;
            if (PhaseTimer.CaptureSlow) { s_frame.TryGetValue(__originalMethod, out long w); s_frame[__originalMethod] = w + d; }
        }
        // pro Frame (fuer die Ruckler-Liste)
        private static readonly System.Collections.Generic.Dictionary<System.Reflection.MethodBase, long> s_frame =
            new System.Collections.Generic.Dictionary<System.Reflection.MethodBase, long>();
        public static string FrameTop(int n)
        {
            if (s_frame.Count == 0) return "";
            var l = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<System.Reflection.MethodBase, long>>(s_frame);
            l.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < l.Count && i < n; i++)
                sb.Append(' ').Append(l[i].Key.DeclaringType.Name).Append('.').Append(l[i].Key.Name).Append('=').Append((l[i].Value * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("0.0"));
            return sb.ToString();
        }
        public static void FrameClear() => s_frame.Clear();

        public static void Reset() => s_ticks.Clear();

        public static void AddTo(System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, double>> res, int frames)
        {
            double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency / System.Math.Max(1, frames);
            foreach (var kv in s_ticks)
                res.Add(new System.Collections.Generic.KeyValuePair<string, double>("mb." + kv.Key.DeclaringType.Name + "." + kv.Key.Name + (kv.Key.GetParameters().Length > 0 ? "/" + kv.Key.GetParameters().Length : ""), kv.Value * f));
        }
    }
}
