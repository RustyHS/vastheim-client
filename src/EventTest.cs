using System;
using System.Collections;
using UnityEngine;

namespace RustyCrowd
{
    // Nur fuer automatische Tests: -crowd_eventtest 1
    // Prueft nach dem Spawnen der Reihe nach (Ergebnis-Zeilen "Event-Test: ..." im Log):
    //  1. Event-Einstellungen vom Server angekommen?
    //  2. Schutzzone: darf man an den Opfersteinen bauen (CheckAccess)? 10 m daneben / 300 m weg?
    //  3. Spawn-Schutz: Treffer von einem "Spieler" (eigene Figur als Angreifer) -> Lebenspunkte gleich?
    //  4. Kinomodus (nur wenn Admin): an, Modus 3 fuer 40 s, Kamera-Wege loggen, aus
    public class EventTest : MonoBehaviour
    {
        public static void Init()
        {
            if (CrowdBench.Arg("-crowd_eventtest", "0") == "0") return;
            var go = new GameObject("RustyEventTest"); DontDestroyOnLoad(go); s_i = go.AddComponent<EventTest>();
            // Treffer-Test auf Zuruf (Regie: "term evtest_hit"): z. B. 600 m vom Spawn weg -> draussen muss Schaden ankommen
            // "evtest_hit zone": Angreifer = ein anderer Spieler, der IN der Schutzzone steht (man selbst steht draussen) -> darf nicht treffen
            new Terminal.ConsoleCommand("evtest_hit", "[test] hit yourself as a player and log the result", args => { if (s_i != null) s_i.StartCoroutine(s_i.HitNow(args.Length >= 2 && args[1] == "zone")); });
            CrowdPlugin.Log.LogInfo("Event-Test: aktiv");
        }

        private static EventTest s_i;
        private static string F(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        // Ein Treffer von einem "Spieler" (anderer geladener Spieler, sonst man selbst), ohne Gott-Modus, mit Ergebnis im Log
        private IEnumerator HitNow(bool fromZone = false)
        {
            var p = Player.m_localPlayer;
            if (p == null) { L("Treffer jetzt: keine Figur"); yield break; }
            bool god = p.InGodMode(); p.SetGodMode(false);
            bool pvp = p.IsPVPEnabled(); p.SetPVP(true);      // Vanilla ignoriert Spieler-Treffer, solange das Opfer PvP aus hat
            int blocked0 = SpawnGuard.Blocked;
            float hp0 = p.GetHealth();
            var hit = new HitData(); hit.m_damage.m_blunt = 7f; hit.m_point = p.GetCenterPoint();
            Character att = p;
            foreach (var o in Player.GetAllPlayers())
                if (o != null && (object)o != p && (!fromZone || SpawnGuard.InSafeZone(((Component)o).transform.position))) { att = o; break; }
            if (fromZone && att == p) { L("Treffer jetzt: kein anderer Spieler in der Schutzzone geladen (" + Player.GetAllPlayers().Count + " Spieler-Objekte)"); p.SetPVP(pvp); p.SetGodMode(god); yield break; }
            hit.SetAttacker(att);
            try { p.Damage(hit); } catch (Exception e) { L("Treffer-Fehler " + e.Message); }
            yield return new WaitForSeconds(1.5f);
            float hp1 = p.GetHealth();
            L("Treffer jetzt: Leben " + F(hp0) + " -> " + F(hp1) + ", Angreifer " + (att == p ? "selbst" : (fromZone ? "anderer Spieler in der Zone" : "anderer Spieler")) + ", Schutz " + SpawnGuard.IsProtected + ", in Zone " + SpawnGuard.InZone
              + ", geblockt +" + (SpawnGuard.Blocked - blocked0) + ", Abstand zum Spawn " + Vector3.Distance(new Vector3(((Component)p).transform.position.x, 0f, ((Component)p).transform.position.z), new Vector3(EventCfg.SafeCenter.x, 0f, EventCfg.SafeCenter.z)).ToString("0") + " m");
            if (hp1 < hp0) p.Heal(hp0 - hp1, false);
            p.SetPVP(pvp);
            p.SetGodMode(god);
        }

        private static void L(string s) => CrowdPlugin.Log.LogInfo("Event-Test: " + s);

        private bool m_started;
        private void Update()
        {
            if (m_started) return;
            var p = Player.m_localPlayer;
            if (p == null || p.InIntro() || !EventNet.Connected) return;
            m_started = true;
            StartCoroutine(Run());
        }

        private IEnumerator Run()
        {
            yield return new WaitForSeconds(12f);
            var p = Player.m_localPlayer;
            if (p == null) { L("keine Figur"); yield break; }
            L("Einstellungen: Version " + EventCfg.Version + ", voice " + EventCfg.Voice + " " + EventCfg.VoiceRange + " m, spawnprot " + EventCfg.SpawnProtect + ", safe " + EventCfg.SafeRadius
              + " bei " + EventCfg.SafeCenter.x.ToString("0") + "," + EventCfg.SafeCenter.z.ToString("0") + ", admin " + EventCfg.Admin + ", motd '" + EventCfg.Motd + "'");

            // 2. Schutzzone
            if (EventCfg.SafeRadius > 0f)
            {
                Vector3 c = EventCfg.SafeCenter; c.y = 40f;
                bool inside = PrivateArea.CheckAccess(c, 0f, false);
                bool edge = PrivateArea.CheckAccess(c + new Vector3(EventCfg.SafeRadius - 5f, 0f, 0f), 0f, false);
                bool outside = PrivateArea.CheckAccess(c + new Vector3(EventCfg.SafeRadius + 300f, 0f, 0f), 0f, false);
                L("Schutzzone: bauen in der Mitte " + inside + ", am Rand innen " + edge + ", 300 m draussen " + outside + " (erwartet: " + (EventCfg.Admin ? "True True True (Admin)" : "False False True") + ")");
            }

            // 3. Spawn-Schutz / PvP in der Zone: eigener Treffer mit "Spieler" als Angreifer
            // (Test-Clients laufen im Gott-Modus -> fuer die Treffer aus, sonst sagt "Leben gleich" nichts)
            bool godBefore = p.InGodMode(); p.SetGodMode(false);
            bool pvpBefore = p.IsPVPEnabled(); p.SetPVP(true);      // sonst blockt schon Vanilla (PvP aus) und der Test sagt nichts ueber unsere Zone
            float hp0 = p.GetHealth();
            var hit = new HitData();
            hit.m_damage.m_blunt = 7f;
            hit.m_point = p.GetCenterPoint();
            Character att = p;
            foreach (var o in Player.GetAllPlayers()) if (o != null && (object)o != p) { att = o; break; }
            hit.SetAttacker(att);
            L("Angreifer fuer den Test: " + (att == p ? "ich selbst (kein zweiter Spieler da)" : "anderer Spieler"));
            try { p.Damage(hit); } catch (Exception e) { L("Treffer-Fehler " + e.Message); }
            yield return new WaitForSeconds(1.5f);
            float hp1 = p.GetHealth();
            L("Treffer (7 stumpf, Angreifer = Spieler): Leben " + F(hp0) + " -> " + F(hp1) + ", Schutz " + SpawnGuard.IsProtected + ", in Zone " + SpawnGuard.InZone + ", geblockt " + SpawnGuard.Blocked);
            if (hp1 < hp0) p.Heal(hp0 - hp1, false);

            // 3b. nach dem Spawn-Schutz: Treffer von einem anderen Spieler in der Schutzzone
            float until = Time.time + 60f;
            while (SpawnGuard.IsProtected && Time.time < until) yield return new WaitForSeconds(1f);
            Character other = null;
            foreach (var o in Player.GetAllPlayers()) if (o != null && (object)o != p) { other = o; break; }
            if (other != null)
            {
                hp0 = p.GetHealth();
                var hit2 = new HitData(); hit2.m_damage.m_blunt = 7f; hit2.m_point = p.GetCenterPoint(); hit2.SetAttacker(other);
                try { p.Damage(hit2); } catch (Exception e) { L("Treffer-Fehler " + e.Message); }
                yield return new WaitForSeconds(1.5f);
                hp1 = p.GetHealth();
                L("PvP-Treffer nach dem Schutz: Leben " + F(hp0) + " -> " + F(hp1) + ", in Zone " + SpawnGuard.InZone + " (erwartet: in Zone gleich, draussen weniger), geblockt " + SpawnGuard.Blocked);
                if (hp1 < hp0) p.Heal(hp0 - hp1, false);
            }
            else L("PvP-Test uebersprungen: kein zweiter Spieler geladen");
            p.SetPVP(pvpBefore);
            p.SetGodMode(godBefore);

            // 3b. PvP-Zwang (nur wenn der Server ihn eingeschaltet hat): der Schalter ist gesperrt, und Abschalten haelt nicht
            if (EventCfg.PvpForce)
            {
                bool can = p.CanSwitchPVP();
                p.SetPVP(false);
                yield return new WaitForSeconds(2.5f);
                L("PvP-Zwang: Schalter frei " + can + ", nach Abschalten-Versuch PvP an " + p.IsPVPEnabled() + " (erwartet: False, True)");
            }
            else L("PvP-Zwang: aus (Server)");

            // 4. Kinomodus
            if (EventCfg.Admin)
            {
                Cinema.Toggle();
                L("Kino an: " + Cinema.Active);
                yield return new WaitForSeconds(6f);
                L("Kino-Daten: " + Cinema.Feeds + " mal, Spieler " + Cinema.Players.Count + ", Hotspots " + Cinema.Spots.Count);
                for (int m = 1; m <= 3; m++)
                {
                    var t = typeof(Cinema).GetMethod("SetMode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    t.Invoke(null, new object[] { m });
                    for (int k = 0; k < 4; k++)
                    {
                        yield return new WaitForSeconds(m == 3 ? 10f : 4f);
                        var cam = GameCamera.instance != null ? GameCamera.instance.transform.position : Vector3.zero;
                        L("Kino Modus " + m + ": Kamera " + cam.ToString("F0") + ", Figur " + ((Component)p).transform.position.ToString("F0") + ", freie Kamera " + GameCamera.InFreeFly() + ", HUD aus " + (Hud.instance != null && Hud.instance.m_userHidden));
                    }
                }
                Cinema.Toggle();
                yield return new WaitForSeconds(2f);
                L("Kino aus: " + !Cinema.Active + ", Figur wieder bei " + ((Component)p).transform.position.ToString("F0") + ", fliegt " + p.IsDebugFlying() + ", god " + p.InGodMode());
            }
            L("fertig");
        }
    }
}
