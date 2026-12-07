using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Leichen (Ragdolls) fremder Spieler: jede Leiche rechnet ~11 Physik-Koerper plus Schwimm-Pruefung pro Physik-Schritt.
    // Im "Event-Abend"-Test (10 Tode/s, Leichen leben 8 s) kosteten Ragdoll.FixedUpdate 3,2 ms und die Physik 6 ms pro Bild.
    // Jetzt: nur die naechsten MaxActive Leichen innerhalb von NearDist fallen echt um. Alle anderen werden sofort
    // geparkt: Physik aus, Skript aus, unsichtbar. Das Objekt selbst bleibt (Server/Besitzer loescht es wie immer).
    // Eigene Leiche (Besitzer = wir) wird nie angefasst. Abschalten: -crowd_ragdoll 0
    public static class CrowdRagdolls
    {
        public static bool On = true;
        public static float NearDist = 35f;
        public static int MaxActive = 10;
        public static int Parked, Simulated;

        private static readonly List<Ragdoll> s_active = new List<Ragdoll>();
        private static AccessTools.FieldRef<Ragdoll, ZNetView> f_nview;
        private static AccessTools.FieldRef<Ragdoll, Rigidbody[]> f_bodies;

        public static void Init(Harmony h)
        {
            var a = CrowdBench.Arg("-crowd_ragdoll", "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 1)
            {
                NearDist = float.Parse(a[0], CultureInfo.InvariantCulture);
                if (NearDist <= 0f) On = false;
            }
            if (a.Length >= 2) MaxActive = int.Parse(a[1]);
            if (CrowdPlugin.LowEnd) { NearDist = Math.Min(NearDist, 25f); MaxActive = Math.Min(MaxActive, 5); }
            if (!On) { CrowdPlugin.Log.LogInfo("Leichen-Begrenzung: aus"); return; }
            try
            {
                f_nview = AccessTools.FieldRefAccess<Ragdoll, ZNetView>("m_nview");
                f_bodies = AccessTools.FieldRefAccess<Ragdoll, Rigidbody[]>("m_bodies");
                h.Patch(AccessTools.Method(typeof(Ragdoll), "Start"), postfix: new HarmonyMethod(typeof(CrowdRagdolls), nameof(StartPost)));
                CrowdPlugin.Log.LogInfo("Leichen-Begrenzung: an (" + MaxActive + " echte Leichen bis " + NearDist + " m)");
            }
            catch (Exception e) { On = false; CrowdPlugin.Log.LogWarning("Leichen-Begrenzung: " + e.Message); }
        }

        private static void StartPost(Ragdoll __instance)
        {
            if (!On || __instance == null) return;
            try
            {
                var nv = f_nview(__instance);
                if (nv == null || !nv.IsValid() || nv.IsOwner()) return;      // eigene Leiche: normal
                var me = Player.m_localPlayer;
                for (int i = s_active.Count - 1; i >= 0; i--) if (s_active[i] == null) s_active.RemoveAt(i);
                float d = me != null ? Vector3.Distance(me.transform.position, __instance.transform.position) : 0f;
                if (d <= NearDist && s_active.Count < MaxActive) { s_active.Add(__instance); Simulated++; return; }
                Park(__instance);
            }
            catch { }
        }

        private static void Park(Ragdoll r)
        {
            var bodies = f_bodies(r);
            if (bodies != null)
                foreach (var b in bodies)
                {
                    if (b == null) continue;
                    b.isKinematic = true;
                    b.detectCollisions = false;
                }
            foreach (var rb in r.GetComponentsInChildren<Rigidbody>(true)) { rb.isKinematic = true; rb.detectCollisions = false; }
            foreach (var j in r.GetComponentsInChildren<Joint>(true)) j.enableCollision = false;
            foreach (var rend in r.GetComponentsInChildren<Renderer>(true)) rend.enabled = false;
            r.enabled = false;          // kein FixedUpdate (Schwimmen) mehr
            foreach (var zs in r.GetComponentsInChildren<ZSyncTransform>(true)) zs.enabled = false;   // unsichtbar: Position egal
            Parked++;
        }
    }
}

namespace RustyCrowd
{
    // Grabsteine: jeder hat ein schwebendes Namensschild (Welt-Canvas). Bei vielen Toden liegen schnell Hunderte herum
    // (Test "Sterben": PlayerUpdateCanvases 3,7 ms pro Bild). Jetzt: Namensschilder nur an den naechsten MaxTexts
    // Grabsteinen innerhalb von TextDist, alle 0,5 s neu verteilt. Der Grabstein selbst bleibt voll benutzbar.
    // Abschalten: -crowd_tombtext 0
    public static class CrowdTombs
    {
        public static bool On = true;
        public static float TextDist = 20f;
        public static int MaxTexts = 12;
        public static int Tracked, TextsOn;

        private class T { public TombStone Ts; public Behaviour[] Canvases; public ZSyncTransform Sync; public bool Shown = true, SyncOn = true; public float D, Born; }
        public static float SyncDist = 30f;     // weiter weg: Grabstein-Position nicht mehr jeden Physik-Schritt nachziehen
        public static int SyncOff;
        private static readonly List<T> s_list = new List<T>();
        private static float s_next;
        private static System.Reflection.MethodInfo s_isOwner;

        public static void Init(HarmonyLib.Harmony h)
        {
            var a = CrowdBench.Arg("-crowd_tombtext", "").Split(new[] { ' ', ',' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 1) { TextDist = float.Parse(a[0], System.Globalization.CultureInfo.InvariantCulture); if (TextDist <= 0f) On = false; }
            if (a.Length >= 2) MaxTexts = int.Parse(a[1]);
            if (!On) return;
            try { h.Patch(HarmonyLib.AccessTools.Method(typeof(TombStone), "Start"), postfix: new HarmonyLib.HarmonyMethod(typeof(CrowdTombs), nameof(StartPost))); }
            catch (System.Exception e) { On = false; CrowdPlugin.Log.LogWarning("Grabstein-Schilder: " + e.Message); }
        }

        private static void StartPost(TombStone __instance)
        {
            if (!On || __instance == null) return;
            try
            {
                // eigener Grabstein: Schild immer an (den sucht man ja)
                if (s_isOwner == null) s_isOwner = HarmonyLib.AccessTools.Method(typeof(TombStone), "IsOwner");
                if (s_isOwner != null && s_isOwner.Invoke(__instance, null) is bool own && own) return;
                // Canvas ohne Verweis auf das UI-Modul finden (ist ein Behaviour)
                var cs = System.Array.FindAll(__instance.GetComponentsInChildren<Behaviour>(true), b => b != null && b.GetType().Name == "Canvas");
                if (cs.Length == 0) return;
                s_list.Add(new T { Ts = __instance, Canvases = cs, Sync = __instance.GetComponent<ZSyncTransform>(), Born = Time.unscaledTime });
                s_next = 0f;        // gleich einsortieren
            }
            catch { }
        }

        private static readonly System.Comparison<T> s_byDist = (x, y) => x.D.CompareTo(y.D);

        public static void Tick()
        {
            if (!On || Time.unscaledTime < s_next) return;
            s_next = Time.unscaledTime + 0.5f;
            var me = Player.m_localPlayer;
            for (int i = s_list.Count - 1; i >= 0; i--) if (s_list[i].Ts == null) s_list.RemoveAt(i);
            Tracked = s_list.Count;
            if (me == null || s_list.Count == 0) { TextsOn = 0; return; }
            Vector3 p = me.transform.position;
            foreach (var t in s_list) t.D = (t.Ts.transform.position - p).sqrMagnitude;
            s_list.Sort(s_byDist);
            int on = 0;
            float lim = TextDist * TextDist;
            foreach (var t in s_list)
            {
                bool show = on < MaxTexts && t.D <= lim;
                if (show) on++;
                // erst nach 10 s (ist dann gelandet), und nur weit weg
                bool sync = t.D <= SyncDist * SyncDist || Time.unscaledTime - t.Born < 10f;
                if (t.Sync != null && sync != t.SyncOn) { t.SyncOn = sync; t.Sync.enabled = sync; }
                if (show == t.Shown) continue;
                t.Shown = show;
                foreach (var c in t.Canvases) if (c != null) c.enabled = show;
            }
            TextsOn = on;
            int off = 0; foreach (var t in s_list) if (!t.SyncOn) off++;
            SyncOff = off;
        }
    }
}
