using UnityEngine;

namespace RustyCrowd
{
    // 11.12. (Test 1: "Ladebildschirm in der Troll-Hoehle geht nicht weg"). Valheim wartet beim Teleport, Respawn und Join, bis um den
    // Zielpunkt jedes Objekt als Spielobjekt existiert (ZNetScene.IsAreaReady) - ohne Zeitgrenze. Haengt das, sieht man nur den
    // Ladebildschirm. Hier nur Diagnose: wartet man laenger als 20 s, steht alle 30 s im Log, worauf gewartet wird
    // (Gebiet geladen?, wie viele Objekte fehlen noch, welche). Aendert nichts am Spiel.
    internal class LoadWatch : MonoBehaviour
    {
        private float m_since = -1f, m_next;
        private int m_logs;
        // 12.12.: wie lange schon gewartet wird (0 = gerade kein Warten) - fuer die Notbremse in CrowdAreaReadyPatch
        public static float WaitSeconds;
        public static int Forced, Aborted;

        private void Update()
        {
            float now = Time.realtimeSinceStartup;
            var lp = Player.m_localPlayer;
            bool waiting = Game.instance != null && ZNet.instance != null && ZNetScene.instance != null
                && (lp == null ? Game.instance.WaitingForRespawn() : lp.IsTeleporting());
            if (!waiting) { m_since = -1f; WaitSeconds = 0f; return; }
            if (m_since < 0f) { m_since = now; m_next = now + 20f; WaitSeconds = 0f; return; }
            WaitSeconds = now - m_since;
            if (now < m_next || m_logs >= 40) return;
            m_next = now + 30f; m_logs++;
            CrowdPlugin.Log.LogInfo("Lade-Waechter: " + (lp == null ? "Spawn" : "Teleport") + " wartet seit " + (now - m_since).ToString("0") + " s - "
                + CrowdDirector.AreaDiag(ZNet.instance.GetReferencePosition()));
        }
    }
}
