using System;
using System.Collections;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // 18.12.: Aufnahmen fuer die Erklaervideos: die eigene Figur laeuft wirklich (z. B. mit angespanntem Karren) bzw. steuert ein Schiff
    // zu einem Ziel - auch wenn das Spielfenster im Hintergrund ist (PlayerController setzt dann sonst jede Physik-Runde "stehen").
    //   walk <x> <z> [run 0|1] [sekunden]        laufen bis 2,5 m vor dem Ziel (blockiert die Regie nicht; Log "walk: ... m" alle 4 s)
    //   board                                    aufs naechste Schiff ans Steuer stellen und Steuer uebernehmen
    //   sailto <x> <z> [sekunden]                Schiff auf volle Fahrt, Ruder Richtung Ziel
    //   walk stop
    public static class CrowdWalk
    {
        public static bool Active, Sail, Run; public static Vector3 To; public static float Until, Started;
        private static float s_pulse, s_nextLog, s_chkAt, s_unstickUntil; private static Vector3 s_chkPos; private static int s_stuck, s_side = 1;
        private static readonly AccessTools.FieldRef<Character, Quaternion> s_yaw = AccessTools.FieldRefAccess<Character, Quaternion>("m_lookYaw");
        private static void Log(string s) => CrowdPlugin.Log.LogInfo("Regie: " + s);
        private static string N(float v) => v.ToString("0", CultureInfo.InvariantCulture);

        public static void Begin(float x, float z, bool run, bool sail, float secs)
        {
            To = new Vector3(x, 0f, z); Run = run; Sail = sail; Started = Time.time; Until = Time.time + Mathf.Max(3f, secs); s_nextLog = 0f; s_pulse = 0f; Active = true;
            s_chkAt = Time.time + 2.5f; s_chkPos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero; s_stuck = 0; s_unstickUntil = 0f;
            Log((sail ? "sailto " : "walk ") + N(x) + "," + N(z) + " los");
        }

        public static void Stop(string why)
        {
            if (!Active) return;
            Active = false;
            var p = Player.m_localPlayer;
            try { if (p != null) p.SetControls(Vector3.zero, false, false, false, false, false, false, false, false, false, false); } catch { }
            Log("walk: Ende (" + why + ") bei " + (p != null ? N(p.transform.position.x) + "," + N(p.transform.position.z) : "?") + " nach " + (Time.time - Started).ToString("0", CultureInfo.InvariantCulture) + " s");
        }

        internal static void Tick(Player p)
        {
            if (!Active || p == null || p != Player.m_localPlayer) return;
            if (p.IsDead() || p.IsTeleporting()) return;
            Vector3 d = To - p.transform.position; d.y = 0f; float dist = d.magnitude;
            if (Time.time >= s_nextLog) { s_nextLog = Time.time + 4f; Log("walk: noch " + N(dist) + " m, Tempo " + (p.GetVelocity().magnitude).ToString("0.0", CultureInfo.InvariantCulture)); }
            if (Time.time > Until) { Stop("Zeit"); return; }
            if (Sail)
            {
                var sc = p.GetDoodadController() as ShipControlls;
                if (sc == null || sc.m_ship == null) { Stop("nicht am Steuer"); return; }
                if (dist < 14f) { Stop("Ziel"); return; }
                var s = sc.m_ship; Vector3 f = s.transform.forward; f.y = 0f;
                float ang = Vector3.SignedAngle(f, d, Vector3.up);
                float x = Mathf.Clamp(ang / 30f, -1f, 1f), zz = 0f;
                if (s.GetSpeedSetting() != Ship.Speed.Full && Time.time >= s_pulse) { zz = 1f; s_pulse = Time.time + 0.7f; }
                p.SetControls(new Vector3(x, 0f, zz), false, false, false, false, false, false, false, false, false, false);
                return;
            }
            if (dist < 2.5f) { Stop("Ziel"); return; }
            // festgefahren (Stein, Kante, Karren haengt): kurz seitlich-rueckwaerts, abwechselnd links/rechts
            if (Time.time >= s_chkAt)
            {
                Vector3 mv = p.transform.position - s_chkPos; mv.y = 0f;
                if (mv.magnitude < 0.8f && Time.time >= s_unstickUntil)
                {
                    s_stuck++; s_side = -s_side; s_unstickUntil = Time.time + 1.4f;
                    Log("walk: festgefahren bei noch " + N(dist) + " m (" + s_stuck + "x) - weiche aus");
                    if (s_stuck > 12) { Stop("festgefahren"); return; }
                }
                s_chkPos = p.transform.position; s_chkAt = Time.time + 2.5f;
            }
            s_yaw(p) = Quaternion.LookRotation(d / Mathf.Max(0.001f, dist));
            p.SetMouseLook(Vector2.zero);
            Vector3 md = Time.time < s_unstickUntil ? new Vector3(s_side, 0f, -0.35f) : Vector3.forward;
            p.SetControls(md, false, false, false, false, false, false, false, false, Run, false);
        }

        // aufs naechste Schiff ans Steuer
        internal static IEnumerator Board()
        {
            var me = Player.m_localPlayer; if (me == null) yield break;
            ShipControlls best = null; float bd = 1e9f;
            foreach (var sc in UnityEngine.Object.FindObjectsOfType<ShipControlls>())
            {
                if (sc == null || sc.m_ship == null) continue;
                float dd = Vector3.Distance(sc.transform.position, me.transform.position); if (dd < bd) { bd = dd; best = sc; }
            }
            if (best == null) { Log("board: kein Schiff in der Naehe"); yield break; }
            var nv = best.m_ship.GetComponent<ZNetView>(); if (nv != null) nv.ClaimOwnership();
            Vector3 at = (best.m_attachPoint != null ? best.m_attachPoint.position : best.transform.position) + Vector3.up * 0.4f;
            var rb = me.GetComponent<Rigidbody>();
            for (int k = 0; k < 6; k++)
            {
                me.transform.position = at; if (rb != null) { rb.position = at; rb.velocity = Vector3.zero; }
                yield return new WaitForSeconds(0.25f);
            }
            yield return new WaitForSeconds(1f);
            bool ok = false;
            for (int k = 0; k < 8 && me.GetDoodadController() == null; k++)
            {
                try { best.Interact(me, false, false); ok = true; } catch (Exception e) { Log("board: " + e.Message); }
                yield return new WaitForSeconds(0.8f);
            }
            Log("board: " + bd.ToString("0") + " m entfernt, an Bord " + (me.GetStandingOnShip() == best.m_ship) + ", am Steuer " + (me.GetDoodadController() != null) + " (Interact " + ok + ")");
        }
    }

    [HarmonyPatch(typeof(PlayerController), "FixedUpdate")]
    public static class CrowdWalkPatch
    {
        static void Postfix(PlayerController __instance)
        {
            if (!CrowdWalk.Active) return;
            try { CrowdWalk.Tick(__instance.GetComponent<Player>()); } catch (Exception e) { CrowdWalk.Active = false; CrowdPlugin.Log.LogWarning("Regie walk: " + e.Message); }
        }
    }
}
