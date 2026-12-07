using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Test-Werkzeug: schlechte Verbindung des eigenen Clients nachstellen (nur mit -crowd_netlag "Verzoegerung Schwankung HaengerAlle HaengerDauer").
    // Alles, was vom Server kommt oder zum Server geht, wird um "Verzoegerung + Zufall(Schwankung)" ms aufgehalten; alle "HaengerAlle"
    // Sekunden steht die Leitung "HaengerDauer" Sekunden komplett (WLAN-Aussetzer) und liefert danach alles auf einmal - wie eine echte
    // zuverlaessige Verbindung (Reihenfolge bleibt erhalten).
    internal static class NetLag
    {
        public static bool On;
        private static float s_delay, s_jitter, s_stallEvery, s_stallLen, s_nextStall, s_stallUntil;
        public static int Stalls; public static long Delayed;
        private struct Item { public ZPackage P; public float At; }
        private static readonly Dictionary<ZSteamSocket, Queue<Item>> s_in = new Dictionary<ZSteamSocket, Queue<Item>>();
        private static readonly Dictionary<ZSteamSocket, Queue<Item>> s_out = new Dictionary<ZSteamSocket, Queue<Item>>();
        private static bool s_pass;
        private static Func<ZSteamSocket, ZPackage> s_recv;
        private static Action<ZSteamSocket, ZPackage> s_send;
        private static readonly System.Random s_rng = new System.Random(4711);

        public static void Init(Harmony h, string arg)
        {
            if (string.IsNullOrEmpty(arg)) return;
            try
            {
                var p = arg.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                s_delay = float.Parse(p[0], ci) / 1000f;
                s_jitter = p.Length > 1 ? float.Parse(p[1], ci) / 1000f : 0f;
                s_stallEvery = p.Length > 2 ? float.Parse(p[2], ci) : 0f;
                s_stallLen = p.Length > 3 ? float.Parse(p[3], ci) : 0f;
                var mr = AccessTools.Method(typeof(ZSteamSocket), "Recv");
                var ms = AccessTools.Method(typeof(ZSteamSocket), "Send");
                s_recv = AccessTools.MethodDelegate<Func<ZSteamSocket, ZPackage>>(mr);
                s_send = AccessTools.MethodDelegate<Action<ZSteamSocket, ZPackage>>(ms);
                h.Patch(mr, postfix: new HarmonyMethod(typeof(NetLag), nameof(RecvPost)));
                h.Patch(ms, prefix: new HarmonyMethod(typeof(NetLag), nameof(SendPre)));
                s_nextStall = Time.realtimeSinceStartup + 45f;       // erst nach dem Einloggen
                On = true;
                CrowdPlugin.Log.LogInfo("Netz-Test: Verzoegerung " + (s_delay * 1000f) + " ms, Schwankung " + (s_jitter * 1000f) + " ms, Haenger alle " + s_stallEvery + " s fuer " + s_stallLen + " s");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Netz-Test: " + e.Message); }
        }

        private static float Due()
        {
            float now = Time.realtimeSinceStartup;
            if (s_stallEvery > 0f && s_stallLen > 0f && now >= s_nextStall)
            {
                s_stallUntil = now + s_stallLen;
                s_nextStall = now + s_stallLen + s_stallEvery * (0.6f + 0.8f * (float)s_rng.NextDouble());
                Stalls++;
            }
            float at = now + s_delay + (float)s_rng.NextDouble() * s_jitter;
            return at > s_stallUntil ? at : s_stallUntil;
        }

        private static Queue<Item> Q(Dictionary<ZSteamSocket, Queue<Item>> d, ZSteamSocket s)
        {
            if (!d.TryGetValue(s, out var q)) { q = new Queue<Item>(); d[s] = q; }
            return q;
        }

        private static void RecvPost(ZSteamSocket __instance, ref ZPackage __result)
        {
            if (!On || s_pass) return;
            var q = Q(s_in, __instance);
            if (__result != null)
            {
                q.Enqueue(new Item { P = __result, At = Due() }); Delayed++;
                s_pass = true;
                try
                {
                    ZPackage p; int guard = 0;
                    while (guard++ < 5000 && (p = s_recv(__instance)) != null) { q.Enqueue(new Item { P = p, At = Due() }); Delayed++; }
                }
                finally { s_pass = false; }
            }
            else Due();     // Haenger auch ohne Verkehr ausloesen
            float now = Time.realtimeSinceStartup;
            // ausgehende, deren Zeit gekommen ist
            if (s_out.TryGetValue(__instance, out var o) && o.Count > 0)
            {
                s_pass = true;
                try { while (o.Count > 0 && o.Peek().At <= now) s_send(__instance, o.Dequeue().P); }
                finally { s_pass = false; }
            }
            __result = (q.Count > 0 && q.Peek().At <= now) ? q.Dequeue().P : null;
        }

        private static bool SendPre(ZSteamSocket __instance, ZPackage pkg)
        {
            if (!On || s_pass) return true;
            if (pkg == null || pkg.Size() == 0) return true;
            Q(s_out, __instance).Enqueue(new Item { P = new ZPackage(pkg.GetArray()), At = Due() });
            return false;
        }

        public static string Text() => On ? ", Netz-Test: " + Stalls + " Haenger, " + Delayed + " Pakete verzoegert" : "";
    }
}
