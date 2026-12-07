using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace RustyCrowd
{
    // Szenario "Farmen" (Idee aus dem Vastheim-Discord): hunderte gezaehmte Tiere in Gehegen + tausende Feldpflanzen um dich.
    // Dieser PC ist Besitzer (rechnet Tiere/Pflanzen wie ein echter Spieler mit grosser Farm), 1000 Bots stehen drumherum
    // und bekommen alles synchronisiert.
    internal static class CrowdFarm
    {
        public static readonly List<GameObject> Spawned = new List<GameObject>();
        public static string Info = "";
        private static GameObject First(ZNetScene s, params string[] names)
        {
            foreach (var n in names) { var g = s.GetPrefab(n); if (g != null) return g; }
            return null;
        }
        private static float Ground(Vector3 p) => WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(p.x, p.z) : p.y;

        public static IEnumerator Build(Vector3 center, int animals, int crops, float msPerFrame, Action<string> status)
        {
            var s = ZNetScene.instance;
            if (s == null) yield break;
            var beasts = new List<GameObject>();
            foreach (var n in new[] { "Boar", "Hen", "Wolf", "Lox" }) { var g = s.GetPrefab(n); if (g != null) beasts.Add(g); }
            var plants = new List<GameObject>();
            foreach (var n in new[] { "sapling_barley", "sapling_carrot", "sapling_turnip", "sapling_onion", "sapling_flax" }) { var g = s.GetPrefab(n); if (g != null) plants.Add(g); }
            Info = "Tiere-Vorlagen " + beasts.Count + ", Pflanzen-Vorlagen " + plants.Count;
            CrowdPlugin.Log.LogInfo("Farm: " + Info);
            int madeA = 0, madeC = 0, tamed = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Felder: Raster mit 1 m Abstand in einem Ring 12-60 m um dich (Pflanzen brauchen ~0,5-1 m Platz)
            if (plants.Count > 0)
            {
                int side = Mathf.CeilToInt(Mathf.Sqrt(crops * 1.4f));
                for (int ix = 0; ix < side && madeC < crops; ix++)
                    for (int iz = 0; iz < side && madeC < crops; iz++)
                    {
                        Vector3 p = center + new Vector3((ix - side / 2f) * 1.05f, 0f, (iz - side / 2f) * 1.05f);
                        float d = new Vector2(p.x - center.x, p.z - center.z).magnitude;
                        if (d < 12f) continue;
                        p.y = Ground(p);
                        try { Spawned.Add(UnityEngine.Object.Instantiate(plants[(ix / 6 + iz / 6) % plants.Count], p, Quaternion.Euler(0f, (ix * 37 + iz * 11) % 360, 0f))); madeC++; }
                        catch (Exception e) { if (madeC == 0) CrowdPlugin.Log.LogWarning("Farm: Pflanze: " + e.Message); }
                        if (sw.Elapsed.TotalMilliseconds > msPerFrame) { status?.Invoke("Farm: " + madeC + " Pflanzen ..."); yield return null; sw.Reset(); sw.Start(); }
                    }
            }
            // Tiere: Gehege mit je 6 Tieren derselben Art, im Kreis 15-55 m um dich, alle gezaehmt (pflanzen sich fort)
            if (beasts.Count > 0)
            {
                int pens = Mathf.Max(1, animals / 6);
                for (int k = 0; k < pens && madeA < animals; k++)
                {
                    float a = k * 2.39996323f, r = 15f + 40f * Mathf.Sqrt((k + 0.5f) / pens);
                    Vector3 pc = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                    var pf = beasts[k % beasts.Count];
                    for (int j = 0; j < 6 && madeA < animals; j++)
                    {
                        Vector3 p = pc + new Vector3((j % 3 - 1) * 1.5f, 0f, (j / 3 - 0.5f) * 1.5f);
                        p.y = Ground(p) + 0.3f;
                        GameObject go = null;
                        try { go = UnityEngine.Object.Instantiate(pf, p, Quaternion.Euler(0f, j * 60f, 0f)); Spawned.Add(go); madeA++; }
                        catch (Exception e) { if (madeA == 0) CrowdPlugin.Log.LogWarning("Farm: Tier: " + e.Message); }
                        if (go != null)
                        {
                            try { var ch = go.GetComponent<Character>(); if (ch != null && go.GetComponent<Tameable>() != null) { ch.SetTamed(true); tamed++; } } catch { }
                        }
                    }
                    if (sw.Elapsed.TotalMilliseconds > msPerFrame) { status?.Invoke("Farm: " + madeC + " Pflanzen, " + madeA + " Tiere ..."); yield return null; sw.Reset(); sw.Start(); }
                }
            }
            Info = madeC + " Pflanzen, " + madeA + " Tiere (" + tamed + " gezaehmt)";
            CrowdPlugin.Log.LogInfo("Farm: gebaut, " + Info);
        }

        public static int Alive(out int animals)
        {
            int n = 0; animals = 0;
            foreach (var g in Spawned)
            {
                if ((UnityEngine.Object)g == (UnityEngine.Object)null) continue;
                n++;
                if (g.GetComponent<Character>() != null) animals++;
            }
            return n;
        }
    }
}
