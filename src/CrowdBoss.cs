using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace RustyCrowd
{
    // Boss-Test: Boss neben dem Spieler erscheinen lassen, mit festen Treffern totschlagen, Treffer und Beute zaehlen.
    // Zeigt, was Vanilla bei vielen Spielern macht (Beute "einer pro Spieler" = online, max 100; Staerke max 5 Spieler)
    // und was die Server-Einstellungen -lt_bossnear / -lt_bossmax daraus machen.
    internal static class CrowdBoss
    {
        public static string Info = "";
        public static IEnumerator Run(Vector3 center, string prefabName, float hitDamage, float seconds)
        {
            var s = ZNetScene.instance;
            // Nebenbei (Discord-Frage Enterhaken): welche Vorlagen blocken Enterhaken / sind Enterhaken-Punkte
            try
            {
                var blk = new List<string>(); var pts = new List<string>();
                foreach (var g in s.m_prefabs)
                {
                    if (g == null) continue;
                    if (g.GetComponentInChildren<GrapplingBlocker>(true) != null) blk.Add(g.name);
                    if (g.GetComponentInChildren<GrapplingPoint>(true) != null) pts.Add(g.name);
                }
                CrowdPlugin.Log.LogInfo("Enterhaken: blocken " + blk.Count + ": " + string.Join(", ", blk.ToArray()));
                CrowdPlugin.Log.LogInfo("Enterhaken: Punkte " + pts.Count + ": " + string.Join(", ", pts.ToArray()));
            }
            catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Enterhaken: " + e.Message); }
            var pf = s != null ? s.GetPrefab(prefabName) : null;
            if (pf == null || pf.GetComponent<Character>() == null) { Info = "Boss " + prefabName + " fehlt"; CrowdPlugin.Log.LogWarning("Boss-Test: " + Info); yield break; }
            var me = Player.m_localPlayer;
            Vector3 p = center + new Vector3(14f, 0f, 0f);
            p.y = WorldGenerator.instance.GetHeight(p.x, p.z) + 0.5f;
            var go = Object.Instantiate(pf, p, Quaternion.identity);
            var boss = go.GetComponent<Character>();
            var drops = go.GetComponent<CharacterDrop>();
            BossScale.LastBossDrops = "";
            var onePer = new List<string>();
            if (drops != null) foreach (var d in drops.m_drops) if (d != null && d.m_prefab != null && d.m_onePerPlayer) onePer.Add(d.m_prefab.name);
            var ai = go.GetComponent<BaseAI>();
            yield return new WaitForSeconds(1f);
            if (ai != null) ai.enabled = false;   // nicht weglaufen/angreifen, nur Treffer zaehlen
            float hp0 = boss.GetMaxHealth();
            CrowdPlugin.Log.LogInfo("Boss-Test: " + prefabName + " steht, Lebenspunkte " + hp0.ToString("0") + ", Beute pro Spieler: " + (onePer.Count > 0 ? string.Join(", ", onePer.ToArray()) : "-")
                + " | Server-Einstellung Beute " + (ServerCfg.BossNear > 0f ? ServerCfg.BossNear.ToString("0") + " m" : "Vanilla") + ", Staerke " + (ServerCfg.BossMaxPlayers > 0 ? "bis " + ServerCfg.BossMaxPlayers : "Vanilla")
                + " | Spieler in 100 m: " + BossScale.NearPlayers(p, 100f) + ", Player-Objekte in 100 m: " + Player.GetPlayersInRangeXZ(p, 100f) + ", online: " + (ZNet.instance != null ? ZNet.instance.GetNrOfPlayers() : 0));
            int gen = CrowdPlay.TestGen, hits = 0;
            float t0 = Time.unscaledTime;
            while (boss != null && !boss.IsDead() && Time.unscaledTime - t0 < seconds && gen == CrowdPlay.TestGen)
            {
                var hit = new HitData();
                hit.m_damage.m_blunt = hitDamage;
                hit.m_point = boss.transform.position + Vector3.up;
                hit.m_dir = Vector3.forward;
                if (me != null) hit.SetAttacker(me);
                try { boss.Damage(hit); hits++; } catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Boss-Test: " + e.Message); break; }
                yield return new WaitForSeconds(0.1f);
            }
            bool dead = boss == null || boss.IsDead();
            float took = Time.unscaledTime - t0;
            Info = prefabName + (dead ? " tot nach " + hits + " Treffern (" + took.ToString("0") + " s)" : " lebt noch nach " + hits + " Treffern");
            CrowdPlugin.Log.LogInfo("Boss-Test: " + Info + ", je Treffer " + hitDamage.ToString("0") + " stumpf -> Vanilla ohne Skalierung waeren " + Mathf.CeilToInt(hp0 / hitDamage) + " Treffer");
            if (!dead) yield break;
            yield return new WaitForSeconds(2f);
            CrowdPlugin.Log.LogInfo("Boss-Test: Beute laut Spiel: " + (BossScale.LastBossDrops.Length > 0 ? BossScale.LastBossDrops : "-") + " (Beute pro Spieler: " + string.Join(", ", onePer.ToArray()) + ")");
        }
    }
}
