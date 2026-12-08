using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // 07.12. abends (t2mem): die Zahl der Meshes waechst von Test zu Test und faellt nie (23.000 -> 80.000 in 6 Tests, +400 MB).
    // Verdacht: Valheim legt fuer jede Waffe mit Schwung-Spur (MeleeWeaponTrail.Start) ein eigenes Mesh an und loescht es nie
    // (nur das stuendliche "Unloading unused assets" raeumt es weg). Mit 1000 Spielern entstehen bei jedem Wechsel Geist <-> echt
    // neue Waffen-Objekte -> tausende verwaiste Meshes. Hier: jede Spur merken und ihr Mesh loeschen, sobald die Waffe weg ist.
    // Ausschalten: -crowd_trailfix 0
    internal static class TrailMeshFix
    {
        public static bool On = true;
        public static long Freed, Tracked;
        private static readonly AccessTools.FieldRef<MeleeWeaponTrail, Mesh> f_mesh = AccessTools.FieldRefAccess<MeleeWeaponTrail, Mesh>("m_trailMesh");
        private static readonly List<Object> s_owner = new List<Object>();
        private static readonly AccessTools.FieldRef<MineRock5, MeshFilter> f_rockMf = AccessTools.FieldRefAccess<MineRock5, MeshFilter>("m_meshFilter");
        private static readonly List<Mesh> s_mesh = new List<Mesh>();
        private static float s_next;

        public static void Init(Harmony h)
        {
            On = CrowdBench.Arg("-crowd_trailfix", "1") != "0";
            if (!On) return;
            try { h.Patch(AccessTools.Method(typeof(MeleeWeaponTrail), "Start"), postfix: new HarmonyMethod(typeof(TrailMeshFix), nameof(StartPostfix))); }
            catch (System.Exception e) { On = false; CrowdPlugin.Log.LogWarning("Spur-Meshes: " + e.Message); }
            // gleiches Muster: grosse Erz-Felsen (MineRock5) bauen in Awake ein eigenes Mesh und loeschen es nie
            try { h.Patch(AccessTools.Method(typeof(MineRock5), "Awake"), postfix: new HarmonyMethod(typeof(TrailMeshFix), nameof(RockPostfix))); }
            catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Fels-Meshes: " + e.Message); }
        }

        private static void StartPostfix(MeleeWeaponTrail __instance)
        {
            try
            {
                var m = f_mesh(__instance);
                if (m == null) return;
                s_owner.Add(__instance); s_mesh.Add(m); Tracked++;
            }
            catch { }
        }

        private static void RockPostfix(MineRock5 __instance)
        {
            try
            {
                var mf = f_rockMf(__instance);
                var m = mf != null ? mf.sharedMesh : null;
                if (m == null) return;
                s_owner.Add(__instance); s_mesh.Add(m); Tracked++;
            }
            catch { }
        }

        // alle 5 s: Spuren, deren Waffe zerstoert ist -> Mesh freigeben
        public static void Tick()
        {
            if (!On || Time.unscaledTime < s_next) return;
            s_next = Time.unscaledTime + 5f;
            for (int i = s_owner.Count - 1; i >= 0; i--)
            {
                if (s_owner[i] != null) continue;            // Unity-Vergleich: true auch fuer zerstoerte Objekte
                var m = s_mesh[i];
                if (m != null) { Object.Destroy(m); Freed++; }
                int last = s_owner.Count - 1;
                s_owner[i] = s_owner[last]; s_mesh[i] = s_mesh[last];
                s_owner.RemoveAt(last); s_mesh.RemoveAt(last);
            }
        }

        public static string Status() => On ? "Spur-/Fels-Meshes verfolgt " + Tracked + ", freigegeben " + Freed + ", offen " + s_owner.Count : "Spur-Meshes: aus";
    }
}
