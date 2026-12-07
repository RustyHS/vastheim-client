using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Einstellungen, die der Server nach der Anmeldung schickt ("RustyCrowdCfg"). Ohne Meldung vom Server: alles Vanilla.
    internal static class ServerCfg
    {
        public static float BossNear;        // > 0: "einer pro Spieler"-Beute zaehlt nur Spieler in diesem Umkreis um den Boss (Vanilla: alle online, max 100)
        public static int BossMaxPlayers;    // > 0: Boss-Lebenspunkte skalieren bis zu so vielen Spielern in 100 m (Vanilla: 5 fuer alle Monster)
        public static int Received;

        public static void OnCfg(ZRpc rpc, ZPackage pkg)
        {
            try
            {
                int n = pkg.ReadInt();
                EventCfg.Begin(); BossNear = 0f; BossMaxPlayers = 0;
                for (int i = 0; i < n; i++)
                {
                    string k = pkg.ReadString(), v = pkg.ReadString();
                    switch (k)
                    {
                        case "bossnear": BossNear = float.Parse(v, System.Globalization.CultureInfo.InvariantCulture); break;
                        case "bossmax": BossMaxPlayers = int.Parse(v); break;
                        default: EventCfg.Set(k, v); break;
                    }
                }
                Received++;
                EventCfg.Applied();
                CrowdPlugin.Log.LogInfo("Server-Einstellungen: Boss-Beute " + (BossNear > 0f ? "Spieler im Umkreis " + BossNear.ToString("0") + " m" : "Vanilla")
                    + ", Boss-Staerke " + (BossMaxPlayers > 0 ? "bis " + BossMaxPlayers + " Spieler" : "Vanilla"));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Server-Einstellungen: " + e.Message); }
        }
        public static void Reset() { BossNear = 0f; BossMaxPlayers = 0; EventCfg.Reset(); }
    }

    internal static class BossScale
    {
        // Spieler im Umkreis: echte Player-Objekte ODER Spieler, die nur als vereinfachte Figur (CrowdNet) bekannt sind
        public static int NearPlayers(Vector3 pos, float r)
        {
            int real = Player.GetPlayersInRangeXZ(pos, r);
            int net = 0; float r2 = r * r, now = Time.time;
            foreach (var kv in CrowdNetClient.States)
            {
                var s = kv.Value;
                if (s == null || s.Gone || now - s.Time > 15f) continue;
                float dx = s.Pos.x - pos.x, dz = s.Pos.z - pos.z;
                if (dx * dx + dz * dz <= r2) net++;
            }
            var lp = Player.m_localPlayer;
            if (lp != null) { var d = lp.transform.position - pos; d.y = 0f; if (d.sqrMagnitude <= r2) net++; }
            return Mathf.Max(real, net);
        }

        [ThreadStatic] private static CharacterDrop s_drop;
        [ThreadStatic] private static Character s_hurt;
        public static long DropsScaled, HitsScaled;
        public static string LastBossDrops = "";

        // ersetzt ZNet.instance.GetNrOfPlayers() in CharacterDrop.GenerateDropList (nur bei "einer pro Spieler"-Beute benutzt)
        public static int DropPlayers(ZNet znet)
        {
            int vanilla = znet != null ? znet.GetNrOfPlayers() : 1;
            if (ServerCfg.BossNear <= 0f || s_drop == null) return vanilla;
            DropsScaled++;
            int n = Mathf.Max(1, NearPlayers(s_drop.transform.position, ServerCfg.BossNear));
            CrowdPlugin.Log.LogInfo("Boss-Beute: " + s_drop.name + " zaehlt " + n + " Spieler im Umkreis " + ServerCfg.BossNear.ToString("0") + " m (online " + vanilla + ")");
            return n;
        }

        [HarmonyPatch(typeof(CharacterDrop), "GenerateDropList")]
        internal static class DropPatch
        {
            static void Prefix(CharacterDrop __instance) { s_drop = __instance; }
            static void Finalizer() { s_drop = null; }
            // Beute-Liste von Bossen ins Log (fuer den Boss-Test und zum Nachsehen beim Event)
            static void Postfix(CharacterDrop __instance, List<KeyValuePair<GameObject, int>> __result)
            {
                try
                {
                    var c = __instance != null ? __instance.GetComponent<Character>() : null;
                    if (c == null || !c.IsBoss() || __result == null) return;
                    var sb = new System.Text.StringBuilder();
                    foreach (var kv in __result) if (kv.Key != null) sb.Append(kv.Key.name).Append(" x").Append(kv.Value).Append(", ");
                    LastBossDrops = sb.ToString();
                    CrowdPlugin.Log.LogInfo("Boss-Beute-Liste: " + __instance.name.Replace("(Clone)", "") + ": " + LastBossDrops);
                }
                catch (Exception) { }
            }
            static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                var target = AccessTools.Method(typeof(ZNet), nameof(ZNet.GetNrOfPlayers));
                var repl = AccessTools.Method(typeof(BossScale), nameof(DropPlayers));
                int n = 0;
                foreach (var ins in code)
                {
                    if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && Equals(ins.operand, target))
                    { n++; yield return new CodeInstruction(OpCodes.Call, repl).MoveLabelsFrom(ins); continue; }
                    yield return ins;
                }
                if (n != 1) CrowdPlugin.Log.LogWarning("Boss-Beute: GetNrOfPlayers " + n + "x gefunden (erwartet 1)");
            }
        }

        // Schaden AN einen Boss: Vanilla teilt durch (1 + 0,3 * (Spieler-1)) mit Spieler max 5 -> mit bossmax bis zu mehr Spielern
        [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
        internal static class HurtPatch
        {
            static void Prefix(Character __instance) { s_hurt = ServerCfg.BossMaxPlayers > 0 && __instance != null && __instance.IsBoss() ? __instance : null; }
            static void Finalizer() { s_hurt = null; }
        }

        [HarmonyPatch(typeof(Game), nameof(Game.GetPlayerDifficulty))]
        internal static class DifficultyPatch
        {
            static bool Prefix(Game __instance, Vector3 pos, ref int __result)
            {
                if (s_hurt == null || ServerCfg.BossMaxPlayers <= 0) return true;
                HitsScaled++;
                __result = Mathf.Clamp(NearPlayers(pos, __instance.m_difficultyScaleRange), 1, ServerCfg.BossMaxPlayers);
                return false;
            }
        }
    }
}
