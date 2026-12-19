using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Immer aktiv (tun nichts, solange das LOD aus ist)
    internal static class LodPatches
    {
        // Ausruestung/Farben ferner Spieler nicht jeden Frame neu pruefen
        [HarmonyPatch(typeof(VisEquipment), nameof(VisEquipment.CustomUpdate))]
        [HarmonyPrefix]
        private static bool VisPrefix(VisEquipment __instance)
        {
            var l = CrowdLod.I;
            return l == null || !l.SkipVis(__instance);
        }

        // Fuss-IK (Raycasts) und Kopfdrehung bei fernen Spielern auslassen
        [HarmonyPatch(typeof(CharacterAnimEvent), "OnAnimatorIK")]
        [HarmonyPrefix]
        private static bool IkPrefix(CharacterAnimEvent __instance)
        {
            var l = CrowdLod.I;
            var a = l != null ? l.SkipIK(__instance) : null;
            if (a == null) return true;
            {
                a.SetIKPositionWeight(AvatarIKGoal.LeftFoot, 0f);
                a.SetIKPositionWeight(AvatarIKGoal.RightFoot, 0f);
                a.SetIKRotationWeight(AvatarIKGoal.LeftFoot, 0f);
                a.SetIKRotationWeight(AvatarIKGoal.RightFoot, 0f);
                a.SetLookAtWeight(0f);
            }
            return false;
        }
    }

    // Netz: Valheim laesst JEDEN Client fuer JEDEN sichtbaren Spieler, der loslaeuft, ein "Umhang zuruecksetzen"
    // an ALLE schicken (N x N Nachrichten). Fuer fremde Spieler machen wir das nur noch lokal.
    internal static class NetFixPatches
    {
        public static long RemoteResetCloth;

        [HarmonyPatch(typeof(Character), nameof(Character.ResetCloth))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool ResetClothPrefix(Character __instance)
        {
            if (!(__instance is Player p) || p == Player.m_localPlayer) return true;
            RemoteResetCloth++;
            var l = CrowdLod.I;
            if (l == null || !l.S.Any || !l.S.NetFix) return true;
            l.ResetClothSuppressed++;
            if (l.S.Cloth && l.ByPlayer.TryGetValue(p, out var st) && st.Tier >= l.S.ClothMinTier) return false;
            foreach (var c in p.GetComponentsInChildren<Cloth>())
            {
                if (c.enabled) { c.enabled = false; c.enabled = true; }
            }
            return false;
        }
    }

    // Fixed-Update-Arbeit fremder Spieler hoechstens einmal pro Frame
    internal static class FixedGuardPatches
    {
        [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.CustomFixedUpdate))]
        [HarmonyPrefix]
        private static bool CharPrefix(Humanoid __instance, ref float fixedDeltaTime)
        {
            var l = CrowdLod.I;
            if (l == null || !(__instance is Player p) || !l.ByPlayer.TryGetValue(p, out var st)) return true;
            return !l.SkipFixed(ref st.FxChar, ref st.FxCharT, ref fixedDeltaTime);
        }

        [HarmonyPatch(typeof(ZSyncAnimation), nameof(ZSyncAnimation.CustomFixedUpdate))]
        [HarmonyPrefix]
        private static bool ZsaPrefix(ZSyncAnimation __instance, ref float fixedDeltaTime)
        {
            var l = CrowdLod.I;
            if (l == null || !l.ByZsa.TryGetValue(__instance, out var st)) return true;
            return !l.SkipFixed(ref st.FxZsa, ref st.FxZsaT, ref fixedDeltaTime);
        }

        [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.CustomFixedUpdate))]
        [HarmonyPrefix]
        private static bool CaePrefix(CharacterAnimEvent __instance, ref float fixedDeltaTime)
        {
            var l = CrowdLod.I;
            if (l == null || !l.ByCae.TryGetValue(__instance, out var st)) return true;
            return !l.SkipFixed(ref st.FxCae, ref st.FxCaeT, ref fixedDeltaTime);
        }

        [HarmonyPatch(typeof(Player), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool PlayerPrefix(Player __instance)
        {
            var l = CrowdLod.I;
            if (l == null || !l.ByPlayer.TryGetValue(__instance, out var st)) return true;
            float dummyT = 0f, dummy = 0f;
            return !l.SkipFixed(ref st.FxPlayer, ref dummyT, ref dummy);
        }
    }

    internal static class TriggerPatches
    {
        [HarmonyPatch(typeof(ZSyncAnimation), "RPC_SetTrigger")]
        [HarmonyPrefix]
        private static void Prefix(ZSyncAnimation __instance, string name)
        {
            var l = CrowdLod.I;
            if (l != null && l.ByZsa.TryGetValue(__instance, out var st)) l.OnTrigger(st, name);
        }
    }

    // Chat bei 1000 Spielern: jeder Ruf/Ping erzeugt ein eigenes Schild in der Welt, das jeden Frame neu gesetzt wird.
    // Rufen viele gleichzeitig (Event-Start!), kostet das spuerbar FPS (gemessen: 15 Rufe/s -> 49 auf 31 FPS).
    // Deshalb hoechstens ChatCap Schilder gleichzeitig; ist es voll, kommen nur noch Nahe (bis 30 m) dazu.
    // Im Chat-Fenster steht weiterhin jeder Ruf.
    [HarmonyPatch(typeof(Chat), "AddInworldText")]
    internal static class ChatCapPatch
    {
        public static int Cap = int.Parse(CrowdBench.Arg("-crowd_chatcap", "12"));
        public static long Skipped;
        private static bool Prefix(Chat __instance, long senderID, Vector3 position, Talker.Type type)
        {
            if (Cap <= 0 || (type != Talker.Type.Shout && type != Talker.Type.Ping)) return true;
            var list = __instance.WorldTexts;
            if (list == null || list.Count < Cap) return true;
            for (int i = 0; i < list.Count; i++) if (list[i].m_talkerID == senderID) return true;      // hat schon ein Schild: wird nur aktualisiert
            var me = Player.m_localPlayer;
            if (me != null && list.Count < Cap * 2 && (position - me.transform.position).sqrMagnitude < 30f * 30f) return true;
            Skipped++;
            return false;
        }
    }

    internal static class NamePatches
    {
        // Namensschilder anderer Spieler nur fuer die naechsten paar
        [HarmonyPatch(typeof(EnemyHud), "TestShow")]
        [HarmonyPostfix]
        private static void TestShowPostfix(Character c, ref bool __result)
        {
            if (!__result || !(c is Player)) return;
            var l = CrowdLod.I;
            if (l == null || !l.S.Any || !l.S.LimitNames) return;
            if (!l.NameAllowed.Contains(c)) __result = false;
        }
    }

    // Nur im Messlauf
    internal static class BenchPatches
    {
        public static readonly Stopwatch SwUpdate = new Stopwatch();
        public static readonly Stopwatch SwFixed = new Stopwatch();
        public static readonly Stopwatch SwLate = new Stopwatch();
        public static readonly Stopwatch SwScene = new Stopwatch();
        public static readonly Stopwatch SwNet = new Stopwatch();
        public static int FixedSteps;

        // Testfigur "CrowdTest" anlegen, damit der eigene Charakter unberuehrt bleibt
        [HarmonyPatch(typeof(FejdStartup), "ParseArguments")]
        [HarmonyPrefix]
        private static void ParseArgsPrefix()
        {
            try
            {
                string name = CrowdBench.Arg("-crowd_char", "crowdtest").ToLowerInvariant();
                if (PlayerProfile.HaveProfile(name)) return;
                var prof = new PlayerProfile(name, FileHelpers.FileSource.Local);
                prof.SetName("CrowdTest");
                prof.m_firstSpawn = false;
                prof.Save();
                CrowdPlugin.Log.LogInfo("Crowd: Testfigur angelegt: " + name);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Crowd: Testfigur: " + e); }
        }

        [HarmonyPatch(typeof(MonoUpdaters), "Update")]
        [HarmonyPrefix] private static void UPre() => SwUpdate.Start();
        [HarmonyPatch(typeof(MonoUpdaters), "Update")]
        [HarmonyPostfix] private static void UPost() => SwUpdate.Stop();

        [HarmonyPatch(typeof(MonoUpdaters), "FixedUpdate")]
        [HarmonyPrefix] private static void FPre() { SwFixed.Start(); FixedSteps++; }
        [HarmonyPatch(typeof(MonoUpdaters), "FixedUpdate")]
        [HarmonyPostfix] private static void FPost() => SwFixed.Stop();

        [HarmonyPatch(typeof(MonoUpdaters), "LateUpdate")]
        [HarmonyPrefix] private static void LPre() => SwLate.Start();
        [HarmonyPatch(typeof(MonoUpdaters), "LateUpdate")]
        [HarmonyPostfix] private static void LPost() => SwLate.Stop();

        [HarmonyPatch(typeof(ZNetScene), "Update")]
        [HarmonyPrefix] private static void SPre() => SwScene.Start();
        [HarmonyPatch(typeof(ZNetScene), "Update")]
        [HarmonyPostfix] private static void SPost() => SwScene.Stop();

        [HarmonyPatch(typeof(ZNet), "Update")]
        [HarmonyPrefix] private static void NPre() => SwNet.Start();
        [HarmonyPatch(typeof(ZNet), "Update")]
        [HarmonyPostfix] private static void NPost() => SwNet.Stop();
    }

    // Eigenes Spieler-Objekt seltener voll hochschicken (Bewegung geht kompakt ueber CrowdNet)
    [HarmonyPatch(typeof(ZDOMan), "CreateSyncList")]
    internal static class UpSyncPatch
    {
        private static void Postfix(List<ZDO> toSync)
        {
            if (ZNet.instance == null || ZNet.instance.IsServer()) return;
            try { CrowdNetClient.FilterSync(toSync); } catch { }
        }
    }

    // Karte: bei 1000 Spielern 1000 Markierungen (und jeder Join/Leave baut alle neu) -> nur die naechsten zeigen
    [HarmonyPatch(typeof(ZNet), "GetOtherPublicPlayers")]
    internal static class MapPinPatch
    {
        // 11.12. (Test 1: "Spielermarker auf der Karte zappeln"): Valheim ordnet Markierung Nr. i dem Spieler Nr. i der Liste zu.
        // Die Liste wurde hier jedes Bild nach Entfernung sortiert - sobald zwei Spieler die Reihenfolge tauschten, sprangen ihre
        // Markierungen hin und her (Name wechselt -> Valheim setzt die Markierung sofort um). Jetzt: die naechsten auswaehlen, dann
        // fest nach Spieler sortieren. Und wer in der Naehe geladen ist, bekommt seine echte Position (die Liste vom Server kommt
        // bei vielen Spielern nur alle 10 s).
        // 11.12. nachts (A/B-Messung: mit Live-Positionen 1000 Spieler dicht -16 % FPS): Valheim baut die Karten-Markierungen neu,
        // sobald sich eine Position aendert oder in einem Platz ein anderer Name steht (Wortfilter + Namensschild). Live-Positionen
        // jedes Bild und eine Auswahl, die jedes Bild neu sortiert wird, hiessen: jedes Bild alles neu. Jetzt: Auswahl und Positionen
        // nur 1x pro Sekunde, und wer in der Auswahl bleibt, behaelt seinen Platz (= seine Markierung).
        private static float s_next;
        private static readonly List<ZNet.PlayerInfo> s_cache = new List<ZNet.PlayerInfo>();
        private static readonly List<ZDOID> s_slots = new List<ZDOID>();
        private static readonly Dictionary<ZDOID, ZNet.PlayerInfo> s_pick = new Dictionary<ZDOID, ZNet.PlayerInfo>();
        private static readonly List<ZNet.PlayerInfo> s_new = new List<ZNet.PlayerInfo>();
        private static readonly Comparison<ZNet.PlayerInfo> s_byUser = (a, b) =>
        {
            int c = a.m_characterID.UserID.CompareTo(b.m_characterID.UserID);
            return c != 0 ? c : a.m_characterID.ID.CompareTo(b.m_characterID.ID);
        };
        private static void Postfix(List<ZNet.PlayerInfo> playerList)
        {
            float now = Time.time;
            if (now < s_next && now > s_next - 5f)
            {
                playerList.Clear(); playerList.AddRange(s_cache);
                return;
            }
            s_next = now + 1f;
            try
            {
                var man = ZDOMan.instance;
                if (man != null)
                    for (int i = 0; i < playerList.Count; i++)
                    {
                        var pi = playerList[i];
                        if (pi.m_characterID.IsNone()) continue;
                        var z = man.GetZDO(pi.m_characterID);
                        if (z == null) continue;
                        pi.m_position = z.GetPosition(); playerList[i] = pi;
                    }
            }
            catch { }
            int max = CrowdPlugin.CfgMapPins != null ? CrowdPlugin.CfgMapPins.Value : 40;
            if (max > 0 && playerList.Count > max)
            {
                var me = Player.m_localPlayer;
                if (me != null)
                {
                    Vector3 p = me.transform.position;
                    playerList.Sort((a, b) => (a.m_position - p).sqrMagnitude.CompareTo((b.m_position - p).sqrMagnitude));
                }
                playerList.RemoveRange(max, playerList.Count - max);
            }
            // feste Plaetze: wer bleibt, behaelt seinen Platz; Neue fuellen freie Plaetze (nach Spieler sortiert)
            s_pick.Clear();
            foreach (var pi in playerList) s_pick[pi.m_characterID] = pi;
            s_new.Clear();
            for (int i = s_slots.Count - 1; i >= 0; i--) if (!s_pick.ContainsKey(s_slots[i])) s_slots[i] = ZDOID.None;
            var have = new HashSet<ZDOID>(s_slots);
            foreach (var pi in playerList) if (!have.Contains(pi.m_characterID)) s_new.Add(pi);
            s_new.Sort(s_byUser);
            int k = 0;
            for (int i = 0; i < s_slots.Count && k < s_new.Count; i++) if (s_slots[i].IsNone()) s_slots[i] = s_new[k++].m_characterID;
            while (k < s_new.Count) s_slots.Add(s_new[k++].m_characterID);
            s_slots.RemoveAll(id => id.IsNone());      // Luecken schliessen (passiert nur, wenn die Auswahl kleiner wird)
            playerList.Clear();
            foreach (var id in s_slots) if (s_pick.TryGetValue(id, out var pi)) playerList.Add(pi);
            s_cache.Clear(); s_cache.AddRange(playerList);
        }
    }
}
