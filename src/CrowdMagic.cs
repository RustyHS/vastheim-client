using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RustyCrowd
{
    // Szenario "Magie-Schlacht" (Idee aus dem Vastheim-Discord: "curious how mass fireball will handle on performance",
    // "magic n summons gonna be crazy"): 1000 dicht um dich, Feuerbaelle fliegen kreuz und quer durch die Menge (mit Explosion
    // und Flaechenschaden beim Einschlag), dazu beschworene Skelette. Dieser PC ist Besitzer der Geschosse und Beschwoerungen.
    internal static class CrowdMagic
    {
        public static string Info = "";
        public static int Shots, Summons, Fails;
        // Boden, auf See die Wasseroberflaeche (Seeschlacht)
        private static float Ground(Vector3 p) => WorldGenerator.instance != null ? Mathf.Max(WorldGenerator.instance.GetHeight(p.x, p.z), ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f) : p.y;

        private static GameObject Find(ZNetScene s, string[] exact, string contains, Func<GameObject, bool> ok)
        {
            foreach (var n in exact) { var g = s.GetPrefab(n); if (g != null && ok(g)) return g; }
            foreach (var g in s.m_prefabs)
                if (g != null && g.name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0 && ok(g)) return g;
            return null;
        }

        public static IEnumerator Run(Vector3 center, float shotsPerSec, int summons, float seconds)
        {
            var s = ZNetScene.instance;
            if (s == null) yield break;
            Shots = 0; Summons = 0; Fails = 0;
            var proj = Find(s, new[] { "staff_fireball_projectile", "projectile_fireball" }, "fireball", g => g.GetComponent<Projectile>() != null && g.GetComponent<ZNetView>() != null);
            var sk = Find(s, new[] { "Skeleton_Friendly" }, "Skeleton_Friendly", g => g.GetComponent<Character>() != null);
            Info = "Geschoss " + (proj != null ? proj.name : "-") + ", Beschwoerung " + (sk != null ? sk.name : "-");
            CrowdPlugin.Log.LogInfo("Magie: " + Info);
            if (sk != null)
            {
                for (int k = 0; k < summons; k++)
                {
                    float a = k * 2.39996323f, r = 8f + 32f * Mathf.Sqrt((k + 0.5f) / summons);
                    Vector3 p = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                    p.y = Ground(p) + 0.3f;
                    try { var go = UnityEngine.Object.Instantiate(sk, p, Quaternion.Euler(0f, k * 37f, 0f)); var ch = go.GetComponent<Character>(); if (ch != null) ch.SetTamed(true); Summons++; }
                    catch (Exception e) { if (Summons == 0) CrowdPlugin.Log.LogWarning("Magie: Beschwoerung: " + e.Message); }
                    if (k % 20 == 19) yield return null;
                }
            }
            if (proj == null) yield break;
            var rng = new System.Random(11);
            float t0 = Time.unscaledTime, acc = 0f, nextLog = t0 + 20f;
            int gen = CrowdPlay.TestGen;
            while (Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                if (Time.unscaledTime >= nextLog) { nextLog += 20f; CrowdPlugin.Log.LogInfo("Magie: bisher " + Shots + " Feuerbaelle, " + Summons + " Skelette, Fehler " + Fails); }
                acc += Time.unscaledDeltaTime * shotsPerSec;
                int n = 0;
                while (acc >= 1f && n < 20)
                {
                    acc -= 1f; n++;
                    // von einem Punkt in der Menge zu einem anderen (10-55 m um dich), flacher Bogen wie ein Stab-Schuss
                    float a1 = (float)(rng.NextDouble() * Math.PI * 2), r1 = 10f + 45f * (float)rng.NextDouble();
                    float a2 = (float)(rng.NextDouble() * Math.PI * 2), r2 = 10f + 45f * (float)rng.NextDouble();
                    Vector3 from = center + new Vector3(Mathf.Cos(a1) * r1, 0f, Mathf.Sin(a1) * r1); from.y = Ground(from) + 1.6f;
                    Vector3 to = center + new Vector3(Mathf.Cos(a2) * r2, 0f, Mathf.Sin(a2) * r2); to.y = Ground(to) + 0.5f;
                    Vector3 dir = (to - from); float dist = dir.magnitude; if (dist < 3f) continue;
                    dir /= dist;
                    try
                    {
                        var go = UnityEngine.Object.Instantiate(proj, from, Quaternion.LookRotation(dir));
                        var pr = go.GetComponent<Projectile>();
                        var hit = new HitData();
                        hit.m_damage.m_fire = 30f; hit.m_damage.m_blunt = 10f; hit.m_pushForce = 5f;
                        pr.Setup(Player.m_localPlayer, dir * 25f + Vector3.up * Mathf.Min(6f, dist * 0.12f), 10f, hit, null, null);
                        Shots++;
                    }
                    catch (Exception e) { Fails++; if (Fails == 1) CrowdPlugin.Log.LogWarning("Magie: Schuss: " + e.Message); }
                }
                yield return null;
            }
            CrowdPlugin.Log.LogInfo("Magie: Schuesse " + Shots + ", Beschwoerungen " + Summons + ", Fehler " + Fails);
        }
    }
}
