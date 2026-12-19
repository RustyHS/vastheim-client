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

        // 12.12. (Test 1: "Ladebildschirm in der Troll-Hoehle geht nicht weg"): Valheim wartet ohne Zeitgrenze, bis JEDES Objekt
        // um den Zielpunkt als Spielobjekt existiert. Ein einziges Objekt, das nie erscheint, haelt einen fuer immer im Ladebildschirm.
        // Notbremse: nach 20 s Warten zaehlt nur noch, dass das Gebiet selbst geladen ist; was fehlte, steht einmal im Log.
        public const float ForceAfter = 20f;
        private static bool s_inDiag;
        private static bool Prefix(ZNetScene __instance, Vector3 point, ref bool __result)
        {
            if (ZoneSystem.instance == null || ZDOMan.instance == null) return true;
            var zone = ZoneSystem.GetZone(point);
            if (LoadWatch.WaitSeconds > ForceAfter)
            {
                __result = ZoneSystem.instance.IsZoneLoaded(zone);
                if (__result)
                {
                    bool really = false; try { really = Vanilla(__instance, zone); } catch { }
                    if (!really && !s_inDiag)
                    {
                        LoadWatch.Forced++;
                        if (LoadWatch.Forced <= 5)
                        {
                            s_inDiag = true;
                            try { CrowdPlugin.Log.LogWarning("Lade-Waechter: nach " + LoadWatch.WaitSeconds.ToString("0") + " s nicht mehr auf fehlende Objekte gewartet - " + CrowdDirector.AreaDiag(point)); }
                            finally { s_inDiag = false; }
                        }
                    }
                }
                return false;
            }
            if (CrowdLod.I == null || !CrowdLod.I.S.Any) return true;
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

        private static bool Vanilla(ZNetScene scene, Vector2s zone)
        {
            s_tmp.Clear();
            ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 0), s_tmp);
            foreach (var z in s_tmp)
            {
                if (z.GetPrefab() == s_player && !z.IsOwner()) continue;
                if (scene.IsPrefabZDOValid(z) && scene.FindInstance(z) == null) return false;
            }
            return true;
        }
    }

    // 12.12.: Hoehlen-Eingang (kurzer Teleport) haengt trotzdem (Gebiet wird nie fertig): nach 45 s zurueck zum Eingang statt
    // fuer immer Ladebildschirm - wie Vanilla, wenn am Ziel kein Boden ist ("$msg_portal_blocked").
    [HarmonyPatch(typeof(Player), "UpdateTeleport")]
    internal static class TeleportGiveUpPatch
    {
        private static readonly AccessTools.FieldRef<Player, bool> f_tele = AccessTools.FieldRefAccess<Player, bool>("m_teleporting");
        private static readonly AccessTools.FieldRef<Player, bool> f_distant = AccessTools.FieldRefAccess<Player, bool>("m_distantTeleport");
        private static readonly AccessTools.FieldRef<Player, float> f_timer = AccessTools.FieldRefAccess<Player, float>("m_teleportTimer");
        private static readonly AccessTools.FieldRef<Player, Vector3> f_fromPos = AccessTools.FieldRefAccess<Player, Vector3>("m_teleportFromPos");
        private static readonly AccessTools.FieldRef<Player, Quaternion> f_fromRot = AccessTools.FieldRefAccess<Player, Quaternion>("m_teleportFromRot");
        private static readonly AccessTools.FieldRef<Player, Vector3> f_target = AccessTools.FieldRefAccess<Player, Vector3>("m_teleportTargetPos");
        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer || !f_tele(__instance) || f_distant(__instance) || f_timer(__instance) < 45f) return;
                LoadWatch.Aborted++;
                CrowdPlugin.Log.LogWarning("Lade-Waechter: Hoehle/Tuer nach " + f_timer(__instance).ToString("0") + " s nicht fertig, zurueck zum Eingang - " + CrowdDirector.AreaDiag(f_target(__instance)));
                ((Component)__instance).transform.position = f_fromPos(__instance);
                ((Component)__instance).transform.rotation = f_fromRot(__instance);
                f_timer(__instance) = 0f; f_tele(__instance) = false;
                __instance.Message(MessageHud.MessageType.Center, "$msg_portal_blocked");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Lade-Waechter: " + e.Message); }
        }
    }
}
