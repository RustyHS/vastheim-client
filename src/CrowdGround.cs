using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Bodenhoehe aus den geladenen Gelaende-Kacheln (Heightmap), auch aus Worker-Threads lesbar.
    // Wofuer: ferne Spieler werden zwischen zwei Netz-Updates vorhergesagt (Position + Tempo). Die Hoehe blieb dabei
    // gleich -> wer bergauf lief, versank bis zum naechsten Update im Hang, bergab schwebte er. Jetzt folgt die
    // Vorhersage dem Gelaende, und wer laut Netz "am Boden" ist, steht nie unter dem Boden.
    public static class CrowdGround
    {
        private class Tile { public List<float> H; public float Ox, Oy, Oz, Scale, Half; public int Num; }
        private static volatile Dictionary<long, Tile> s_snap;
        private static volatile Tile[] s_far = new Tile[0];   // grobe Fern-Kacheln (was man in der Ferne sieht)
        public static int FarTiles, FarHits;
        private static float s_builtAt = -99f;
        private static readonly AccessTools.FieldRef<Heightmap, List<float>> s_heights = AccessTools.FieldRefAccess<Heightmap, List<float>>("m_heights");
        private static readonly System.Reflection.FieldInfo s_all = AccessTools.Field(typeof(Heightmap), "s_heightmaps");
        public static int Tiles, Clamped, Hits, Misses;
        // Wie weit liegen ankommende "am Boden"-Positionen unter/ueber dem Gelaende (Messung)
        public static double ErrSum; public static int ErrN; public static float ErrMax, ErrMin;
        public static void Err(float e) { ErrSum += e; ErrN++; if (e > ErrMax) ErrMax = e; if (e < ErrMin) ErrMin = e; }
        public static string ErrText()
        {
            string t = ErrN > 0 ? ("Netz-Hoehe minus Boden: Ø " + (ErrSum / ErrN).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " m, min " + ErrMin.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ", max " + ErrMax.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " (" + ErrN + ")") : "keine Daten";
            ErrSum = 0; ErrN = 0; ErrMax = float.MinValue; ErrMin = float.MaxValue;
            return t;
        }
        public static bool Enabled = CrowdBench.Arg("-crowd_ground", "1") != "0";     // fuer A/B-Messung abschaltbar

        // Hauptthread, hoechstens 2x pro Sekunde
        public static void Refresh(float now)
        {
            if (now - s_builtAt < 0.5f) return;
            s_builtAt = now;
            try
            {
                var all = s_all != null ? s_all.GetValue(null) as List<Heightmap> : null;
                if (all == null) return;
                var d = new Dictionary<long, Tile>(all.Count);
                var far = new List<Tile>();
                foreach (var hm in all)
                {
                    if (hm == null) continue;
                    var h = s_heights(hm);
                    int num = hm.m_width + 1;
                    if (h == null || h.Count != num * num) continue;
                    Vector3 o = hm.transform.position;
                    var tile = new Tile { H = h, Ox = o.x, Oy = o.y, Oz = o.z, Scale = hm.m_scale, Half = hm.m_width / 2, Num = num };
                    if (hm.IsDistantLod) { far.Add(tile); continue; }
                    int zx = Mathf.FloorToInt((o.x + 32f) / 64f), zz = Mathf.FloorToInt((o.z + 32f) / 64f);
                    d[Key(zx, zz)] = tile;
                }
                s_snap = d;
                s_far = far.ToArray();
                Tiles = d.Count; FarTiles = far.Count;
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Boden: " + e.Message); }
        }

        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        // Gelaendehoehe wie HeightmapBuilder: Biomhoehen der 4 Zonenecken weich ueberblendet (thread-sicher)
        private static readonly Dictionary<long, Heightmap.Biome[]> s_corner = new Dictionary<long, Heightmap.Biome[]>();
        private static float Smooth(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }
        public static bool Formula(float x, float z, out float h)
        {
            h = 0f;
            var wg = WorldGenerator.instance;
            if (wg == null) return false;
            try
            {
                int zx = Mathf.FloorToInt((x + 32f) / 64f), zz = Mathf.FloorToInt((z + 32f) / 64f);
                float x0 = zx * 64f - 32f, z0 = zz * 64f - 32f;
                long key = Key(zx, zz);
                Heightmap.Biome[] cb;
                lock (s_corner)
                {
                    if (!s_corner.TryGetValue(key, out cb))
                    {
                        cb = new[] { wg.GetBiome(x0, z0), wg.GetBiome(x0 + 64f, z0), wg.GetBiome(x0, z0 + 64f), wg.GetBiome(x0 + 64f, z0 + 64f) };
                        if (s_corner.Count > 20000) s_corner.Clear();
                        s_corner[key] = cb;
                    }
                }
                Color m;
                if (cb[1] == cb[0] && cb[2] == cb[0] && cb[3] == cb[0]) { h = wg.GetBiomeHeight(cb[0], x, z, out m); return true; }
                float tx = Smooth((x - x0) / 64f), tz = Smooth((z - z0) / 64f);
                float h0 = wg.GetBiomeHeight(cb[0], x, z, out m), h1 = wg.GetBiomeHeight(cb[1], x, z, out m);
                float h2 = wg.GetBiomeHeight(cb[2], x, z, out m), h3 = wg.GetBiomeHeight(cb[3], x, z, out m);
                h = Mathf.Lerp(Mathf.Lerp(h0, h1, tx), Mathf.Lerp(h2, h3, tx), tz);
                return true;
            }
            catch { return false; }
        }

        // Thread-sicher (nur verwaltete Daten), bilinear zwischen den Gelaende-Punkten
        public static bool Height(float x, float z, out float h) => Height(x, z, out h, out _);
        public static bool Height(float x, float z, out float h, out bool coarse)
        {
            h = 0f; coarse = false;
            var snap = s_snap;
            if (snap == null) return false;
            int zx = Mathf.FloorToInt((x + 32f) / 64f), zz = Mathf.FloorToInt((z + 32f) / 64f);
            if (!snap.TryGetValue(Key(zx, zz), out var t))
            {
                // keine Kachel (weiter weg als das geladene Gebiet, z. B. hinter der Kuppe): Hoehe direkt aus dem
                // Weltgenerator, genau wie Valheim sie fuer das Gelaende rechnet (geprueft: +-0,1 m)
                coarse = true;
                if (Formula(x, z, out h)) { FarHits++; return true; }
                Misses++; return false;
            }
            float fx = (x - t.Ox) / t.Scale + t.Half, fz = (z - t.Oz) / t.Scale + t.Half;
            int ix = Mathf.FloorToInt(fx), iz = Mathf.FloorToInt(fz);
            int n = t.Num;
            if (ix < 0) ix = 0; if (iz < 0) iz = 0;
            if (ix > n - 2) ix = n - 2; if (iz > n - 2) iz = n - 2;
            float tx = Mathf.Clamp01(fx - ix), tz = Mathf.Clamp01(fz - iz);
            try
            {
                var H = t.H;
                float a = H[iz * n + ix], b = H[iz * n + ix + 1], c = H[(iz + 1) * n + ix], d = H[(iz + 1) * n + ix + 1];
                h = (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * tz + t.Oy;
                Hits++;
                return true;
            }
            catch { return false; }       // Kachel wird gerade neu gebaut
        }
    }
}
