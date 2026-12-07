using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RustyCrowd
{
    // Szenario "Holzfaeller" (Idee aus dem Vastheim-Discord: "cut down an entire section of map and leave the raw wood on the
    // ground"): um dich herum entsteht ein dichter Wald, der dann Baum fuer Baum gefaellt wird. Staemme fallen (Physik),
    // zerbrechen in Teilstaemme und am Ende in Holz, das liegen bleibt. Dieser PC ist Besitzer (wie ein Spieler, der rodet),
    // 1000 Bots stehen drumherum und bekommen alles synchronisiert.
    internal static class CrowdForest
    {
        public static readonly List<GameObject> Trees = new List<GameObject>();
        public static string Info = "";
        public static int Felled, LogHits, Drops, LogsSeen;
        private static float Ground(Vector3 p) => WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(p.x, p.z) : p.y;

        public static IEnumerator Build(Vector3 center, int count, float msPerFrame, Action<string> status)
        {
            var s = ZNetScene.instance;
            if (s == null) yield break;
            var kinds = new List<GameObject>();
            foreach (var n in new[] { "Beech1", "Birch1", "Oak1", "FirTree", "Pinetree_01", "Birch2" }) { var g = s.GetPrefab(n); if (g != null && g.GetComponent<TreeBase>() != null) kinds.Add(g); }
            Trees.Clear(); Felled = 0; LogHits = 0; Drops = 0; LogsSeen = 0;
            if (kinds.Count == 0) { Info = "keine Baum-Vorlagen gefunden"; CrowdPlugin.Log.LogWarning("Wald: " + Info); yield break; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Ring 14-60 m um dich, Sonnenblumen-Muster (gleichmaessig dicht, ~4 m Abstand bei 400 Baeumen)
            for (int k = 0; k < count; k++)
            {
                float a = k * 2.39996323f, r = 14f + 46f * Mathf.Sqrt((k + 0.5f) / count);
                Vector3 p = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                p.y = Ground(p);
                try { Trees.Add(UnityEngine.Object.Instantiate(kinds[k % kinds.Count], p, Quaternion.Euler(0f, (k * 47) % 360, 0f))); }
                catch (Exception e) { if (Trees.Count == 0) CrowdPlugin.Log.LogWarning("Wald: Baum: " + e.Message); }
                if (sw.Elapsed.TotalMilliseconds > msPerFrame) { status?.Invoke("Wald: " + Trees.Count + " Baeume ..."); yield return null; sw.Reset(); sw.Start(); }
            }
            Info = Trees.Count + " Baeume (" + kinds.Count + " Arten)";
            CrowdPlugin.Log.LogInfo("Wald: gepflanzt, " + Info);
        }

        private static HitData Chop(Vector3 at)
        {
            var hit = new HitData();
            hit.m_damage.m_chop = 1000000f;
            hit.m_toolTier = 10;
            hit.m_point = at + Vector3.up * 1f;
            hit.m_dir = UnityEngine.Random.onUnitSphere; hit.m_dir.y = 0f; hit.m_dir.Normalize();
            return hit;
        }

        // Faellen: treesPerSec Baeume pro Sekunde; liegende Staemme werden nach logDelay s zerhackt (Teilstaemme ebenso),
        // bis nur noch Holz uebrig ist. Laeuft, bis der Test vorbei ist (Spieltest beendet die Koroutine nicht - stoppt von selbst).
        public static IEnumerator Run(Vector3 center, float treesPerSec, float logDelay, float seconds)
        {
            float t0 = Time.unscaledTime, acc = 0f;
            int idx = 0;
            var born = new Dictionary<int, float>();
            float nextLogs = 0f, nextInfo = t0 + 20f;
            int gen = CrowdPlay.TestGen;
            while (Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                if (Time.unscaledTime >= nextInfo) { nextInfo += 20f; CrowdPlugin.Log.LogInfo("Wald: " + Stats()); }
                acc += Time.unscaledDeltaTime * treesPerSec;
                while (acc >= 1f && idx < Trees.Count)
                {
                    acc -= 1f;
                    var g = Trees[idx++];
                    if ((UnityEngine.Object)g == (UnityEngine.Object)null) continue;
                    try { var tb = g.GetComponent<TreeBase>(); if (tb != null) { tb.Damage(Chop(g.transform.position)); Felled++; } }
                    catch (Exception e) { if (Felled == 0) CrowdPlugin.Log.LogWarning("Wald: Faellen: " + e.Message); }
                }
                if (Time.unscaledTime >= nextLogs)
                {
                    nextLogs = Time.unscaledTime + 0.5f;
                    int hits = 0;
                    TreeLog[] logs = null;
                    try { logs = UnityEngine.Object.FindObjectsOfType<TreeLog>(); } catch { }
                    if (logs != null)
                    {
                        LogsSeen = logs.Length;
                        foreach (var l in logs)
                        {
                            if ((UnityEngine.Object)l == (UnityEngine.Object)null) continue;
                            Vector3 lp = l.transform.position;
                            if ((lp - center).sqrMagnitude > 120f * 120f) continue;
                            int id = l.GetInstanceID();
                            if (!born.TryGetValue(id, out float b)) { born[id] = Time.unscaledTime; continue; }
                            if (Time.unscaledTime - b < logDelay || hits >= 12) continue;      // erst liegen lassen, dann zerhacken (max 24/s)
                            var nv = l.GetComponent<ZNetView>();
                            if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                            try { l.Damage(Chop(lp)); hits++; LogHits++; } catch { }
                        }
                    }
                    try { Drops = 0; foreach (var d in s_drops()) if ((UnityEngine.Object)d != (UnityEngine.Object)null && (d.transform.position - center).sqrMagnitude < 120f * 120f) Drops++; } catch { }
                }
                yield return null;
            }
            CrowdPlugin.Log.LogInfo("Wald: gefaellt " + Felled + ", Stamm-Hiebe " + LogHits + ", Staemme gerade " + LogsSeen + ", Holz/Beute am Boden " + Drops);
        }

        private static readonly System.Reflection.FieldInfo s_dropField = typeof(ItemDrop).GetField("s_instances", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        private static List<ItemDrop> s_drops() => (s_dropField != null ? s_dropField.GetValue(null) as List<ItemDrop> : null) ?? new List<ItemDrop>();
        public static string Stats() => "gefaellt " + Felled + "/" + Trees.Count + ", Stamm-Hiebe " + LogHits + ", Staemme " + LogsSeen + ", Holz am Boden " + Drops;
    }
}
