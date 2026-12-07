using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Mob-KI in grossen Menschenmengen. Vanilla-FindEnemy prueft fuer JEDEN Charakter, ob der Mob ihn sieht/hoert
    // (Sichtstrahl), und nimmt dann den naechsten. Mit 150 Spielern um 60 Mobs: 26 ms pro Frame nur fuer die Mob-KI
    // (gemessen, der PC des Mob-Besitzers lief mit 3,5-7 FPS). Gleiches Ergebnis, viel billiger: Kandidaten nach
    // Entfernung sortieren und beim ersten wahrgenommenen aufhoeren (meist 1-3 Pruefungen statt 150).
    [HarmonyPatch(typeof(BaseAI), "FindEnemy")]
    internal static class CrowdFindEnemyPatch
    {
        private static readonly AccessTools.FieldRef<BaseAI, Character> s_char = AccessTools.FieldRefAccess<BaseAI, Character>("m_character");
        private static readonly List<KeyValuePair<float, Character>> s_cand = new List<KeyValuePair<float, Character>>(256);
        private static readonly Comparison<KeyValuePair<float, Character>> s_cmp = (a, b) => a.Key.CompareTo(b.Key);
        public static long Calls, Checks;

        private static bool Prefix(BaseAI __instance, ref Character __result)
        {
            var all = Character.GetAllCharacters();
            if (all.Count < 40) return true;        // kleine Gruppen: Vanilla
            var me = s_char(__instance);
            if (me == null) return true;
            Calls++;
            Vector3 pos = __instance.transform.position;
            bool cine = CinematicsManager.IsPlaying();
            s_cand.Clear();
            foreach (var item in all)
            {
                if (item == null || !BaseAI.IsEnemy(me, item) || item.IsDead() || item.m_aiSkipTarget) continue;
                if (cine && item == Player.m_localPlayer) continue;
                var ai = item.GetBaseAI();
                if (ai != null && ai.IsSleeping()) continue;
                s_cand.Add(new KeyValuePair<float, Character>((item.transform.position - pos).sqrMagnitude, item));
            }
            s_cand.Sort(s_cmp);
            for (int i = 0; i < s_cand.Count; i++)
            {
                Checks++;
                if (__instance.CanSenseTarget(s_cand[i].Value)) { __result = s_cand[i].Value; return false; }
            }
            __result = null;
            if (__instance.HuntPlayer())
            {
                Player closest = Player.GetClosestPlayer(pos, 200f);
                if (closest != null && (closest.InDebugFlyMode() || closest.InGhostMode())) return false;
                __result = closest;
            }
            return false;
        }
    }

    // Schlafende/aufwachende Mobs fragen JEDEN Physik-Schritt "naechster Spieler?" (MonsterAI.UpdateSleep) und laufen
    // dabei durch alle Spieler-Objekte mit transform.position. Gemessen: 15,7 ms pro Frame bei 60 Mobs.
    // Positionen einmal pro Frame in ein Feld kopieren, dann nur noch rechnen.
    [HarmonyPatch]
    internal static class CrowdClosestPlayerPatch
    {
        private static Player[] s_pl = new Player[256];
        private static Vector3[] s_pos = new Vector3[256];
        private static int s_n, s_frame = -1, s_fixed = -1;
        public static long Calls;

        private static void Refresh()
        {
            int ff = Mathf.RoundToInt(Time.fixedTime / Mathf.Max(0.001f, Time.fixedDeltaTime));
            if (Time.frameCount == s_frame && ff == s_fixed) return;
            s_frame = Time.frameCount; s_fixed = ff;
            var list = Player.GetAllPlayers();
            if (s_pl.Length < list.Count) { s_pl = new Player[list.Count * 2]; s_pos = new Vector3[list.Count * 2]; }
            s_n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p == null) continue;
                s_pl[s_n] = p; s_pos[s_n] = p.transform.position; s_n++;
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.GetClosestPlayer))]
        [HarmonyPrefix]
        private static bool Closest(Vector3 point, float maxRange, ref Player __result)
        {
            if (Player.GetAllPlayers().Count < 48) return true;
            Refresh();
            Calls++;
            Player best = null;
            float bd = maxRange * maxRange;
            for (int i = 0; i < s_n; i++)
            {
                Vector3 d = s_pos[i] - point;
                float d2 = d.x * d.x + d.y * d.y + d.z * d.z;
                if (d2 < bd) { bd = d2; best = s_pl[i]; }
            }
            __result = best;
            return false;
        }

        [HarmonyPatch(typeof(Player), nameof(Player.GetPlayerNoiseRange))]
        [HarmonyPrefix]
        private static bool Noise(Vector3 point, float maxNoiseRange, ref Player __result)
        {
            if (Player.GetAllPlayers().Count < 48) return true;
            Refresh();
            Calls++;
            for (int i = 0; i < s_n; i++)
            {
                var p = s_pl[i];
                if (p == null) continue;
                float r = Mathf.Min(p.GetNoiseRange(), maxNoiseRange);
                Vector3 d = s_pos[i] - point;
                if (d.x * d.x + d.y * d.y + d.z * d.z < r * r) { __result = p; return false; }
            }
            __result = null;
            return false;
        }
    }

    // Ladebildschirm/Teleport warten, bis ALLE Objekte um den Spawnpunkt als Spielobjekt existieren - auch fremde
    // Spieler. Die halten wir aber bewusst als Geister ohne Objekt -> stehen Bots/Spieler am Spawnpunkt, endet der
    // Ladebildschirm nie (gefunden, als ein Spieler in eine Menge aus 300 Bots joinen wollte). Fremde Spieler zaehlen
    // deshalb nicht mehr mit; alles andere (Gelaende, Baeume, Gebaeude) wie Vanilla.
    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.IsAreaReady))]
    internal static class CrowdAreaReadyPatch
    {
        private static readonly int s_player = "Player".GetStableHashCode();
        private static readonly List<ZDO> s_tmp = new List<ZDO>();
        public static int Skipped;

        private static bool Prefix(ZNetScene __instance, Vector3 point, ref bool __result)
        {
            if (CrowdLod.I == null || !CrowdLod.I.S.Any || ZoneSystem.instance == null || ZDOMan.instance == null) return true;
            var zone = ZoneSystem.GetZone(point);
            if (!ZoneSystem.instance.IsZoneLoaded(zone)) { __result = false; return false; }
            s_tmp.Clear();
            ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 0), s_tmp);
            foreach (var z in s_tmp)
            {
                if (z.GetPrefab() == s_player && !z.IsOwner()) { Skipped++; continue; }
                if (__instance.IsPrefabZDOValid(z) && __instance.FindInstance(z) == null) { __result = false; return false; }
            }
            __result = true;
            return false;
        }
    }
}
