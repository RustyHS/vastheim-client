using System;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // ---------------------------------------------------------------------------------------------
    // Regie fuers Video: Kamera faehrt vorgegebene Wege (Kreisen, Fahrt, Verfolgen, Kran) und nimmt dabei fluessig auf.
    // Befehle kommen zeilenweise ueber eine Datei (-crowd_director <ordner> -> <ordner>\director.txt) und laufen nacheinander:
    //   hud 0|1                     HUD, Chat und eigene Figur aus/an
    //   env Clear | tod 0.42 | tod off | fov 60
    //   goto x z [warten]           eigene (unsichtbare) Figur hinteleportieren, Gebiet laden lassen
    //   ctl <befehl>                an die Bots (control.txt)
    //   clear x z r | clear x z richtung hinten vorne halbebreite   Baeume/Steine wegraeumen (Gebiet muss geladen sein)
    //   wait s
    //   shot <name> <sekunden> orbit cx cz r hoehe a0 a1 [blickhoehe]
    //   shot <name> <sekunden> line x0 z0 h0 x1 z1 h1 lx0 lz0 lh0 lx1 lz1 lh1
    //   shot <name> <sekunden> follow gx gz suchradius richtung abstand hoehe seite [vorne] [blickhoehe]
    //   shot <name> <sekunden> crane x z h0 h1 richtung neigung0 neigung1
    //   shot <name> <sekunden> pan x z h richtung0 richtung1 neigung
    //   (Hoehen immer ueber Grund; Winkel in Grad, 0 = Norden/+z; "-" vor dem Namen = nur Probefahrt ohne Aufnahme)
    // Ergebnis: <out>\show\<name>\f00000.jpg ... und <name>.done
    // ---------------------------------------------------------------------------------------------
    public class CrowdDirector : MonoBehaviour
    {
        public static CrowdDirector I;
        public static bool CamActive;
        public static bool ShowSelf;
        public static bool Clean;           // keine eigenen Einblendungen (Testpanel, LOD-Zeile)
        public static Vector3 CamPos;
        public static Quaternion CamRot = Quaternion.identity;
        public static float CamFov = 60f;

        private string m_cmdFile, m_outDir, m_control;
        private readonly Queue<string> m_q = new Queue<string>();
        private bool m_busy, m_hideHud;
        private float m_waitSince = -1f, m_nextWaitLog;
        private bool m_hideAfterDeath;
        private float m_nextPoll;
        private int m_capPending;

        private static void Log(string s) => CrowdPlugin.Log.LogInfo("Regie: " + s);
        private static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        private static float H(float x, float z)
        {
            float h = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(x, z) : 30f;
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(new Vector3(x, 500f, z), out float gh)) h = gh;
            return Mathf.Max(h, 30f);         // Wasser
        }

        private void Awake()
        {
            I = this;
            string dir = CrowdBench.Arg("-crowd_director", "");
            m_cmdFile = Path.Combine(dir, "director.txt");
            m_outDir = Path.Combine(CrowdBench.Arg("-crowd_out", dir), "show");
            m_control = CrowdBench.Arg("-crowd_control", "");
            Directory.CreateDirectory(m_outDir);
            Log("bereit, Befehle aus " + m_cmdFile + ", Aufnahmen nach " + m_outDir);
        }

        private void Update()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= m_nextPoll)
            {
                m_nextPoll = now + 0.5f;
                try
                {
                    if (File.Exists(m_cmdFile))
                    {
                        string all = File.ReadAllText(m_cmdFile);
                        File.Delete(m_cmdFile);
                        foreach (var l in all.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string t = l.Trim();
                            if (t.Length == 0 || t.StartsWith("#")) continue;
                            if (t == "stop") { m_q.Clear(); StopAllCoroutines(); m_busy = false; CamActive = false; Log("gestoppt"); continue; }
                            m_q.Enqueue(t);
                        }
                    }
                }
                catch (Exception e) { Log("Befehlsdatei: " + e.Message); }
            }
            if (!m_busy && m_q.Count > 0 && Player.m_localPlayer != null && !Player.m_localPlayer.InIntro() && !Player.m_localPlayer.IsTeleporting()) StartCoroutine(Run(m_q.Dequeue()));
            if (m_hideHud) Hide();
            // Lade-Waechter: im Spiel, aber ohne lebende Figur (Laden/Respawn) oder im Teleport -> alle 20 s ins Log, worauf gewartet wird
            var lp = Player.m_localPlayer;
            bool waiting = Game.instance != null && ZNet.instance != null && (lp == null || lp.IsDead() || lp.IsTeleporting());
            if (!waiting) m_waitSince = -1f;
            else if (m_waitSince < 0f) { m_waitSince = now; m_nextWaitLog = now + 20f; }
            else if (now >= m_nextWaitLog) { m_nextWaitLog = now + 20f; Log("Lade-Waechter: wartet seit " + (now - m_waitSince).ToString("0") + " s (" + (lp == null ? "keine Figur" : lp.IsDead() ? "tot" : "Teleport") + ") - " + AreaDiag(ZNet.instance.GetReferencePosition())); }
        }

        private void Hide()
        {
            var p = Player.m_localPlayer;
            if (p != null)
            {
                var vis = p.GetVisual();
                if (ShowSelf) { if (vis != null && !vis.activeSelf) vis.SetActive(true); if (p.InGhostMode()) p.SetGhostMode(false); }
                else
                {
                    if (vis != null && vis.activeSelf) vis.SetActive(false);
                    p.SetGhostMode(true);
                }
                p.SetGodMode(true);
            }
            if (Hud.instance != null) Hud.instance.m_userHidden = true;
            try { if (Chat.instance != null) Chat.instance.m_hideDelay = 0f; } catch { }
        }

        private IEnumerator Run(string line)
        {
            m_busy = true;
            var t = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            Log("> " + line);
            IEnumerator job = null;
            try
            {
                switch (t[0])
                {
                    case "hud":
                        m_hideHud = t.Length > 1 && (t[1] == "0" || t[1] == "2");
                        ShowSelf = t.Length > 1 && t[1] == "2";        // 18.12.: HUD weg, eigene Figur sichtbar (Karren ziehen, Schiff steuern)
                        Clean = m_hideHud;
                        if (!m_hideHud)
                        {
                            var p = Player.m_localPlayer;
                            if (p != null && p.GetVisual() != null) p.GetVisual().SetActive(true);
                            if (Hud.instance != null) Hud.instance.m_userHidden = false;
                        }
                        break;
                    case "env":
                        if (EnvMan.instance != null) EnvMan.instance.SetForceEnvironment(t.Length > 1 ? t[1] : "");
                        break;
                    case "tod":
                        if (EnvMan.instance != null)
                        {
                            if (t.Length > 1 && t[1] != "off") { EnvMan.instance.m_debugTimeOfDay = true; EnvMan.instance.m_debugTime = F(t[1]); }
                            else EnvMan.instance.m_debugTimeOfDay = false;
                        }
                        break;
                    case "fov": CamFov = F(t[1]); break;
                    case "info":    // Test: wo bin ich, was denkt ZNet
                        {
                            var pl = Player.m_localPlayer;
                            Vector3 rp = ZNet.instance != null ? ZNet.instance.GetReferencePosition() : Vector3.zero;
                            var tr = pl != null ? pl.GetComponent<Tracker>() : null;
                            Log("Info: Figur " + (pl != null ? pl.transform.position.ToString("0") : "-") + ", ZNet-Bezug " + rp.ToString("0")
                                + ", Tracker " + (tr != null ? (tr.enabled ? "an" : "aus") : "fehlt") + ", teleportiert " + (pl != null && pl.IsTeleporting())
                                + ", Geist " + (pl != null && pl.InGhostMode()) + ", Peers " + (ZNet.instance != null ? ZNet.instance.GetPeers().Count : -1)
                                + ", tot " + (pl != null && pl.IsDead()) + ", Intro " + (pl != null && pl.InIntro()) + ", angehaengt " + (pl != null && pl.IsAttached())
                                + ", TP-Abklingzeit " + (pl != null ? HarmonyLib.Traverse.Create(pl).Field("m_teleportCooldown").GetValue<float>().ToString("0.0") : "-")
                                + ", Koerper " + (pl != null && pl.GetComponent<Rigidbody>() != null ? (pl.GetComponent<Rigidbody>().isKinematic ? "kinematisch" : "frei") : "-"));
                        }
                        break;
                    case "fps":     // Test: schwachen PC nachstellen (0 = aus)
                        FpsCap.Cap = (int)F(t[1]);
                        if (FpsCap.Cap > 0 && GetComponent<FpsCap>() == null) gameObject.AddComponent<FpsCap>();
                        Log("Bildrate begrenzt auf " + FpsCap.Cap);
                        break;
                    case "ctl": Control(line.Substring(4).Trim()); break;
                    case "term":    // Test: Konsolen-/Chatbefehl ausfuehren (z.B. "term vgroup join test")
                        try { (Console.instance != null ? (Terminal)Console.instance : Chat.instance)?.TryRunCommand(line.Substring(5).Trim(), false, true); Log("Befehl: " + line.Substring(5).Trim()); }
                        catch (Exception e) { Log("Befehl fehlgeschlagen: " + e.Message); }
                        break;
                    case "wait": job = Wait(F(t[1])); break;
                    case "goto": job = Goto(F(t[1]), F(t[2]), t.Length > 3 ? F(t[3]) : 6f); break;
                    case "shot": job = Shot(t); break;
                    case "free": CamActive = false; break;
                    case "junk": Log("Bot-Reste weg: " + Junk(new Vector3(F(t[1]), 0f, F(t[2])), F(t[3]))); break;
                    case "clear":
                        if (t.Length >= 7) Log("weggeraeumt " + CrowdScenes.ClearRect(new Vector3(F(t[1]), 0f, F(t[2])), F(t[3]), F(t[4]), F(t[5]), F(t[6])));
                        else Log("weggeraeumt " + CrowdScenes.ClearCircle(new Vector3(F(t[1]), 0f, F(t[2])), F(t[3])));
                        break;
                    // 11.12. Test "Aufheben/Pfluecken" (PickFast): Dinge hinlegen, die DIESER Spieler besitzt; ein anderer hebt sie auf
                    case "spawnpick": Log("Pflueck-Test: " + SpawnNear(t[1], (int)F(t[2]), 3.5f) + "x " + t[1] + " hingestellt"); break;
                    case "dropitems": Log("Pflueck-Test: " + SpawnNear(t[1], (int)F(t[2]), 2.5f) + "x " + t[1] + " hingelegt"); break;
                    case "picktest": job = PickTest(F(t[1]), F(t[2])); break;
                    // 11.12. Raid-Test: Bauteile im Umkreis treffen (wie mit einer Waffe), bzw. sterben
                    case "hitpieces": job = HitPieces(F(t[1]), F(t[2]), (int)F(t[3]), t.Length > 4 && t[4] == "ward"); break;
                    case "emote":      // 16.12.: Odin-sagt-Test
                        {
                            var me = Player.m_localPlayer; bool one = t.Length < 2 || t[1] != "sit";
                            bool ok = me != null && t.Length > 1 && me.StartEmote(t[1], one);
                            Log("Emote " + (t.Length > 1 ? t[1] : "?") + (ok ? " ok" : " ging nicht"));
                            break;
                        }
                    case "mortal":      // 16.12.: Gott-/Geistmodus aus (Kill-Feed-Test: Bots sollen die Figur wirklich toeten koennen)
                        {
                            var me = Player.m_localPlayer;
                            if (me != null) { me.SetGodMode(t.Length > 1 && t[1] == "off"); me.SetGhostMode(false); Log("sterblich: " + !me.InGodMode()); }
                            break;
                        }
                    case "die":
                        {
                            var me = Player.m_localPlayer;
                            if (me != null && !me.IsDead())
                            {
                                bool god = me.InGodMode(), ghost = me.InGhostMode();     // Testfiguren laufen im Gottmodus: da stirbt man nicht richtig
                                // Regie-Modus "ohne HUD" versteckt die eigene Figur und setzt jedes Bild den Gottmodus: ohne sichtbare Figur
                                // laeuft keine Todes-Animation -> Valheim ruft OnDeath nie auf -> kein Respawn. Fuer den Tod aus.
                                m_hideAfterDeath = m_hideHud; m_hideHud = false;
                                var vis0 = me.GetVisual(); if (vis0 != null && !vis0.activeSelf) vis0.SetActive(true);
                                me.SetGodMode(false); me.SetGhostMode(false);
                                Log("Raid-Test: vor dem Tod " + AnimDiag(me) + ", " + InvInfo());
                                // ohne Treffer ist m_lastHit leer -> Player.OnDeath bricht mit NullReference ab (kein Respawn). Wie ein echter Tod:
                                try { s_lastHit.SetValue(me, new HitData { m_hitType = HitData.HitType.Undefined, m_point = me.transform.position }); } catch (Exception e) { Log("Raid-Test: m_lastHit: " + e.Message); }
                                me.SetHealth(0f); Log("Raid-Test: gestorben" + (god || ghost ? " (Gottmodus dafuer aus)" : ""));
                                StartCoroutine(WaitRespawn(me, god, ghost));
                            }
                            else Log("Raid-Test: schon tot");
                        }
                        break;
                    case "support": job = SupportCheck(F(t[1])); break;
                    // 11.12. abends: Raid-Test Wiederaufbau / Inventar bei Raid-Toden
                    case "inv": Log("Raid-Test: " + InvInfo()); break;
                    case "loottomb": job = LootTomb(F(t[1])); break;
                    case "gravetest": job = GraveTest(F(t[1]), t.Length > 2 ? t[2] : "ui"); break;
                    case "tp":
                        {
                            // 12.12. Lade-Test: kurzer/weiter Teleport (x z [distant]) und messen, wann er fertig ist
                            var me = Player.m_localPlayer; if (me == null) break;
                            float x = F(t[1]), z = F(t[2]);
                            bool far = t.Length > 3 && t[3] == "1";
                            me.TeleportTo(new Vector3(x, H(x, z) + 1f, z), me.transform.rotation, far);
                            job = TeleWait("tp " + t[1] + " " + t[2] + (far ? " weit" : " kurz"));
                        }
                        break;
                    case "door":
                        {
                            // naechste Tuer/Hoehleneingang (Teleport) im Umkreis benutzen
                            var me = Player.m_localPlayer; if (me == null) break;
                            Teleport best = null; float bd = F(t[1]) * F(t[1]);
                            foreach (var tp in UnityEngine.Object.FindObjectsOfType<Teleport>()) { if (tp == null) continue; float d2 = (tp.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = tp; } }
                            if (best == null) { Log("Teleport-Test: keine Tuer im Umkreis " + t[1]); break; }
                            bool ok = best.Interact(me, false, false);
                            job = TeleWait("Tuer " + best.name + " bei " + best.transform.position.ToString("0") + (ok ? "" : " (Interact nein)"));
                        }
                        break;
                    case "cine":
                        {
                            // 12.12. Kinomodus-Test: on | off | next [-1] | raid | mode <n> | where
                            string c = t.Length > 1 ? t[1] : "where";
                            if (c == "on" && !Cinema.Active) Cinema.Toggle();
                            else if (c == "off" && Cinema.Active) Cinema.Toggle();
                            else if (c == "next") Cinema.TestNext(t.Length > 2 ? (int)F(t[2]) : 1);
                            else if (c == "raid") Cinema.TestRaid();
                            else if (c == "mode") Cinema.TestMode((int)F(t[2]));
                            else if (c == "slot") Cinema.TestSlot((int)F(t[2]) - 1);
                            else if (c == "shot") Cinema.TestShot(t[2]);
                            else if (c == "map") { if ((t.Length > 2 && t[2] == "on") != RegieUi.MapOpen) RegieUi.ToggleMap(); }
                            else if (c == "search") { RegieUi.OpenSearch(); RegieUi.TestQuery(t.Length > 2 ? string.Join(" ", t, 2, t.Length - 2) : ""); }
                            else if (c == "searchgo") RegieUi.TestPickFirst();
                            else if (c == "clean") Cinema.CleanFeed = t.Length > 2 && t[2] == "on";
                            else if (c == "follow") Cinema.FollowName(string.Join(" ", t, 2, t.Length - 2));
                            job = CineWhere(c, c == "next" || c == "raid" || c == "slot" || c == "shot" || c == "follow" || c == "searchgo" ? 6f : 0.5f);
                        }
                        break;
                    case "clanui":
                        {
                            // 12.12. Menue-Test: open | banner [r] | sel <n> | tab <n> | press <Knopf> | close | info
                            string c = t.Length > 1 ? t[1] : "info";
                            if (c == "open") ClanUi.OpenClan();
                            else if (c == "banner")
                            {
                                var me = Player.m_localPlayer; RaidBanner best = null; float bd = (t.Length > 2 ? F(t[2]) : 15f); bd *= bd;
                                foreach (var rb in UnityEngine.Object.FindObjectsOfType<RaidBanner>()) { float d2 = (rb.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = rb; } }
                                if (best != null) best.Interact(me, false, false); else Log("Menue-Test: kein Kriegsbanner in der Naehe");
                            }
                            else if (c == "sel") ClanUi.TestSelect((int)F(t[2]));
                            else if (c == "tab") ClanUi.TestTab((int)F(t[2]));
                            else if (c == "press") Log("Menue-Test: Knopf '" + string.Join(" ", t, 2, t.Length - 2) + "' " + (ClanUi.TestPress(string.Join(" ", t, 2, t.Length - 2)) ? "gedrueckt" : "NICHT da"));
                            else if (c == "close") ClanUi.Close();
                            else if (c == "create") ClanUi.TestCreate(t[2], t[3]);
                            else if (c == "map") { Log("Menue-Test: Karte " + ClanMap.TestInfo()); break; }
                            else if (c == "count") { var me = Player.m_localPlayer; Log("Menue-Test: Inventar " + t[2] + " " + (me != null ? me.GetInventory().CountItems(ObjectDB.instance.GetItemPrefab(t[2]).GetComponent<ItemDrop>().m_itemData.m_shared.m_name) : -1)); break; }
                            job = MenuInfo(c == "info" ? 0.2f : 2.5f);
                        }
                        break;
                    case "mobinfo":
                        {
                            // 12.12. Besitz-Test: mobinfo <Name-Teil> <r> - naechste Kreatur: wo, wem gehoert sie
                            var me = Player.m_localPlayer; float r = t.Length > 2 ? F(t[2]) : 60f; Character best = null; float bd = r * r;
                            foreach (var c in Character.GetAllCharacters())
                            {
                                if (c == null || c is Player || c.gameObject.name.IndexOf(t[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                                float d2 = (c.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = c; }
                            }
                            if (best == null) { Log("Tier-Test: kein " + t[1] + " im Umkreis " + r.ToString("0")); break; }
                            var nv = best.GetComponent<ZNetView>(); bool mine = nv != null && nv.IsValid() && nv.IsOwner();
                            Log("Tier-Test: " + best.gameObject.name.Replace("(Clone)", "") + " bei " + best.transform.position.x.ToString("0") + "," + best.transform.position.z.ToString("0") + ", Abstand " + Mathf.Sqrt(bd).ToString("0") + " m, Besitzer " + (mine ? "ich" : "anderer " + (nv != null && nv.IsValid() ? nv.GetZDO().GetOwner().ToString() : "?")));
                        }
                        break;
                    case "terraform":
                        {
                            // 12.12. Gelaende-Test: terraform <prefab> <x> <z> - Hacken-/Spitzhacken-Operation genau dort ausloesen (wie gebaut)
                            // Hacken-Bauteile (raise, path, mud_road ...) stehen nicht in ZNetScene, sondern in den Bau-Tabellen von Hacke/Kultivator
                            GameObject pf = null; var names = new List<string>();
                            foreach (var tool in new[] { "Hoe", "Cultivator", "Hammer" })
                            {
                                var ti = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(tool) : null; var tbl = ti != null ? ti.GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces : null;
                                if (tbl == null) continue;
                                foreach (var go in tbl.m_pieces) { if (go == null) continue; var op = go.GetComponent<TerrainOp>() ?? go.GetComponentInChildren<TerrainOp>(true); if (op == null) continue; names.Add(go.name); if (string.Equals(go.name, t[1], StringComparison.OrdinalIgnoreCase)) pf = go; }
                            }
                            if (pf == null)
                            {
                                Log("Gelaende-Test: " + t[1] + " ist keine Gelaende-Operation, vorhanden: " + string.Join(", ", names.ToArray())); break;
                            }
                            var at = new Vector3(F(t[2]), 0f, F(t[3])); float gh; if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(at, out gh)) at.y = gh;
                            UnityEngine.Object.Instantiate(pf, at, Quaternion.identity);
                            Log("Gelaende-Test: " + t[1] + " bei " + at.x.ToString("0.0") + "," + at.z.ToString("0.0") + " (Boden " + at.y.ToString("0.00") + ")");
                        }
                        break;
                    case "terrprobe":
                        {
                            // Hoehe an x z aus jedem Gelaende-Stueck, das die Stelle enthaelt (an der Gebietsgrenze sind es zwei: Unterschied = Riss)
                            var at = new Vector3(F(t[1]), 0f, F(t[2])); var hms = new List<Heightmap>(); Heightmap.FindHeightmap(at, 0.5f, hms);
                            var hs = new List<string>(); float lo = 1e9f, hi = -1e9f;
                            foreach (var hm in hms) { if (hm.GetWorldHeight(at, out float h)) { hs.Add(hm.transform.position.x.ToString("0") + "/" + hm.transform.position.z.ToString("0") + "=" + h.ToString("0.000")); lo = Mathf.Min(lo, h); hi = Mathf.Max(hi, h); } }
                            Log("Gelaende-Test: Probe " + t[1] + "," + t[2] + ": " + hs.Count + " Stuecke [" + string.Join(" ", hs.ToArray()) + "], Unterschied " + (hs.Count > 1 ? (hi - lo).ToString("0.000") : "-") + " m");
                        }
                        break;
                    case "portaltag":
                        {
                            // naechstes Portal im Umkreis 12 m bekommt den Namen (Portale mit gleichem Namen verbinden sich)
                            var me = Player.m_localPlayer; TeleportWorld best = null; float bd = 12f * 12f;
                            foreach (var tw in UnityEngine.Object.FindObjectsOfType<TeleportWorld>()) { float d2 = (tw.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = tw; } }
                            if (best == null) { Log("Portal-Test: kein Portal in der Naehe"); break; }
                            best.SetText(t[1]); Log("Portal-Test: Portal bei " + best.transform.position.ToString("0") + " heisst jetzt " + t[1]);
                        }
                        break;
                    case "blockcreate":
                        {
                            // Test: Objekte (Name enthaelt <teil>) im Umkreis r um x z nie erzeugen -> Valheim wuerde ewig warten
                            if (t.Length < 2 || t[1] == "off") { BlockTest.On = false; Log("Teleport-Test: Erzeugen-Sperre aus (gesperrt " + BlockTest.Blocked + ")"); break; }
                            BlockTest.X = F(t[1]); BlockTest.Z = F(t[2]); BlockTest.R = F(t[3]); BlockTest.Part = t.Length > 4 ? t[4] : ""; BlockTest.Blocked = 0; BlockTest.On = true;
                            Log("Teleport-Test: Erzeugen-Sperre an bei " + t[1] + "," + t[2] + " r " + t[3] + " '" + BlockTest.Part + "'");
                        }
                        break;
                    case "hitplayer":
                        {
                            // Regel-Test: naechsten anderen Spieler im Umkreis treffen (PvP)
                            var me = Player.m_localPlayer; if (me == null) break;
                            float r = F(t[1]), dmg = F(t[2]); Player best = null; float bd = r * r;
                            foreach (var pl in Player.GetAllPlayers()) { if (pl == null || pl == me) continue; float d2 = (pl.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = pl; } }
                            if (best == null) { Log("Regel-Test: kein Spieler im Umkreis " + r.ToString("0")); break; }
                            var hit = new HitData(); hit.m_damage.m_slash = dmg; hit.m_point = best.transform.position; hit.SetAttacker(me);
                            best.Damage(hit);
                            Log("Regel-Test: Spieler " + best.GetPlayerName() + " getroffen (" + dmg.ToString("0") + ")");
                        }
                        break;
                    case "face":
                        {
                            // Test: Blick zu einem Punkt (x z), fuer Bildschirmfotos
                            // Kamera folgt m_lookYaw/m_lookPitch des Spielers (SetLookDir allein dreht sie nicht); 3. Wert = Neigung nach unten in Grad
                            var me = Player.m_localPlayer; if (me == null) break;
                            float yaw = Mathf.Atan2(F(t[1]) - me.transform.position.x, F(t[2]) - me.transform.position.z) * Mathf.Rad2Deg;
                            float pitch = t.Length > 3 ? F(t[3]) : 20f;
                            AccessTools.Field(typeof(Player), "m_lookYaw").SetValue(me, Quaternion.Euler(0f, yaw, 0f));
                            AccessTools.Field(typeof(Player), "m_lookPitch").SetValue(me, pitch);
                            me.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                            Log("Blick nach " + t[1] + "," + t[2] + " (" + yaw.ToString("0") + " Grad, Neigung " + pitch.ToString("0") + ")");
                        }
                        break;
                    case "snap":
                        {
                            // Test: Bildschirmfoto (Datei im Ordner von BepInEx, ohne Endung angeben)
                            string file = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, (t.Length > 1 ? t[1] : "snap") + ".png");
                            ScreenCapture.CaptureScreenshot(file); Log("Foto: " + file);
                        }
                        break;
                    case "map":
                        {
                            // Test: grosse Karte auf/zu (Foto der Ring-Kreise)
                            if (Minimap.instance != null) Minimap.instance.SetMapMode(F(t[1]) != 0f ? Minimap.MapMode.Large : Minimap.MapMode.Small);
                            Log("Karte " + (F(t[1]) != 0f ? "gross" : "klein"));
                        }
                        break;
                    case "recaudio": RecordAudio = F(t[1]) != 0f; ShotAudio.Silent = t.Length < 3 || F(t[2]) != 0f; Log("Ton mitschneiden " + (RecordAudio ? "an" : "aus") + (ShotAudio.Silent ? " (Lautsprecher stumm)" : "")); break;
                    case "ironcart": job = IronCart(); break;
                    case "walk":
                        if (t.Length > 1 && t[1] == "stop") CrowdWalk.Stop("Befehl");
                        else CrowdWalk.Begin(F(t[1]), F(t[2]), t.Length > 3 && F(t[3]) != 0f, false, t.Length > 4 ? F(t[4]) : 240f);
                        break;
                    case "sailto": CrowdWalk.Begin(F(t[1]), F(t[2]), false, true, t.Length > 3 ? F(t[3]) : 240f); break;
                    case "board": job = CrowdWalk.Board(); break;
                    case "gear":      // 18.12. Test: was die Figur in den Haenden hat / anhat
                        {
                            var me = Player.m_localPlayer; if (me == null) break;
                            var eq = new List<string>();
                            foreach (var it in me.GetInventory().GetAllItems()) if (it.m_equipped) eq.Add(it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name);
                            Log("Ausruestung an: " + string.Join(", ", eq.ToArray()) + " | im Inventar " + me.GetInventory().GetAllItems().Count + " Teile");
                        }
                        break;
                    case "bossshoot": StartCoroutine(BossShoot((int)F(t[1]), t.Length > 2 ? F(t[2]) : 1f)); break;
                    case "panel": CrowdPlay.Open = F(t[1]) != 0f; Log("Test-Panel " + (F(t[1]) != 0f ? "an" : "aus")); break;
                    case "wardhover":
                        {
                            // Test: Hover-Text des naechsten Wards (Plot-Status)
                            var me = Player.m_localPlayer; if (me == null) break;
                            PrivateArea best = null; float bd = 1e9f;
                            foreach (var pa in UnityEngine.Object.FindObjectsOfType<PrivateArea>()) { float d = (pa.transform.position - me.transform.position).sqrMagnitude; if (d < bd) { bd = d; best = pa; } }
                            Log("Ward-Text: " + (best != null ? best.GetHoverText().Replace("\n", " / ") : "kein Ward"));
                        }
                        break;
                    case "charinfo": TeamDots.ResendCharInfo(); Log("Charakter-Info wird neu gemeldet"); break;
                    case "pos": { var me = Player.m_localPlayer; if (me != null) Log("Position: " + me.transform.position.x.ToString("0") + "," + me.transform.position.z.ToString("0")); } break;
                    case "hittree":
                        {
                            // Test Nachwachsen: die n naechsten Baeume im Umkreis r faellen (wie mit einer Axt)
                            var me = Player.m_localPlayer; if (me == null) break;
                            float r = F(t[1]); int n = t.Length > 2 ? (int)F(t[2]) : 1, hit = 0;
                            var trees = new List<TreeBase>();
                            foreach (var tb in UnityEngine.Object.FindObjectsOfType<TreeBase>()) if (tb != null && (tb.transform.position - me.transform.position).sqrMagnitude < r * r) trees.Add(tb);
                            trees.Sort((x, y) => (x.transform.position - me.transform.position).sqrMagnitude.CompareTo((y.transform.position - me.transform.position).sqrMagnitude));
                            foreach (var tb in trees)
                            {
                                if (hit >= n) break;
                                var h = new HitData(); h.m_damage.m_chop = 100000f; h.m_toolTier = 10; h.m_point = tb.transform.position; h.SetAttacker(me);
                                tb.Damage(h); hit++;
                            }
                            Log("Nachwachsen-Test: " + hit + " Baeume gefaellt (im Umkreis " + trees.Count + ")");
                        }
                        break;
                    case "ring": Log("Ring-Test: Ringe innen " + RingView.InnerR.ToString("0") + " / Mitte " + RingView.MiddleR.ToString("0") + ", hier " + (RingView.On && Player.m_localPlayer != null ? RingView.Names[RingView.RingAt(Player.m_localPlayer.transform.position)] : "-") + ", Leuchtpunkte " + RingView.PostsShown); break;
                    case "dots": TeamDots.On = F(t[1]) != 0f; Log("Team-Punkte " + (TeamDots.On ? "an" : "aus") + ", Teams bekannt: " + TeamDots.Count); break;
                    case "giveitem":
                        {
                            var me = Player.m_localPlayer;
                            if (me != null) { var it = me.GetInventory().AddItem(t[1], (int)F(t[2]), 1, 0, 0L, "", false); Log("Raid-Test: bekommen " + t[1] + " x" + (int)F(t[2]) + (it == null ? " (FEHLER)" : "") + ", " + InvInfo()); }
                        }
                        break;
                    case "placepiece":
                        {
                            var me = Player.m_localPlayer; var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(t[1]) : null;
                            if (me == null || pf == null) { Log("Raid-Test: Bauteil " + t[1] + " nicht gefunden"); break; }
                            Vector3 at = me.transform.position + new Vector3(F(t[2]), 0f, F(t[3]));
                            float gh; if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(at, out gh)) at.y = gh;
                            var go = UnityEngine.Object.Instantiate(pf, at, Quaternion.identity);
                            var nv = go.GetComponent<ZNetView>();
                            try { var pc = go.GetComponent<Piece>(); if (pc != null && Game.instance != null) pc.SetCreator(Game.instance.GetPlayerProfile().GetPlayerID(), Splatform.PlatformManager.DistributionPlatform.LocalUser.PlatformUserID); } catch { }     // wie echtes Bauen (Ersteller)
                            Log("Raid-Test: gebaut " + t[1] + " bei " + at.x.ToString("0.0") + "," + at.z.ToString("0.0") + (nv != null && nv.GetZDO() != null ? " id " + nv.GetZDO().m_uid : ""));
                        }
                        break;
                    case "equip":
                        {
                            // 15.12. Replay-Test: Waffe/Schild ins Inventar und ausruesten
                            var me = Player.m_localPlayer; if (me == null) break;
                            var it = me.GetInventory().AddItem(t[1], 1, t.Length > 2 ? (int)F(t[2]) : 1, 0, 0L, "", false);
                            bool ok = it != null && me.EquipItem(it);
                            Log("Replay-Test: ausgeruestet " + t[1] + (ok ? "" : " (FEHLER)"));
                        }
                        break;
                    case "spawnmob":
                        {
                            // 15.12. Replay-Test: spawnmob <prefab> <anzahl> <abstand> - Kreaturen im Kreis um die eigene Figur
                            var me = Player.m_localPlayer; var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(t[1]) : null;
                            if (me == null || pf == null) { Log("Replay-Test: Kreatur " + t[1] + " nicht gefunden"); break; }
                            int n = (int)F(t[2]); float dist = t.Length > 3 ? F(t[3]) : 5f;
                            for (int i = 0; i < n; i++)
                            {
                                float a = i * 2f * Mathf.PI / Mathf.Max(1, n) + 0.4f;
                                Vector3 at = me.transform.position + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * dist;
                                if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(at, out float gh)) at.y = gh + 0.3f;
                                UnityEngine.Object.Instantiate(pf, at, Quaternion.LookRotation(me.transform.position - at));
                            }
                            Log("Replay-Test: " + n + "x " + t[1] + " gespawnt");
                        }
                        break;
                    case "fight": job = Fight(F(t[1]), t.Length > 2 ? F(t[2]) : 15f); break;
                    case "placefx":
                        {
                            // 15.12. Replay-Test: wie placepiece, aber mit dem echten Bau-Effekt (Staub, Geraeusch) wie beim Bauen mit dem Hammer
                            var me = Player.m_localPlayer; var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(t[1]) : null;
                            if (me == null || pf == null) { Log("Replay-Test: Bauteil " + t[1] + " nicht gefunden"); break; }
                            Vector3 at = me.transform.position + new Vector3(F(t[2]), 0f, F(t[3]));
                            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(at, out float gh2)) at.y = gh2;
                            var rot = Quaternion.Euler(0f, t.Length > 4 ? F(t[4]) : 0f, 0f);
                            var go = UnityEngine.Object.Instantiate(pf, at, rot);
                            var pc = go.GetComponent<Piece>();
                            try { if (pc != null && Game.instance != null) pc.SetCreator(Game.instance.GetPlayerProfile().GetPlayerID(), Splatform.PlatformManager.DistributionPlatform.LocalUser.PlatformUserID); } catch { }
                            if (pc != null) pc.m_placeEffect.Create(at, rot, go.transform, 1f, -1, me.GetZDOID());
                            Log("Replay-Test: gebaut " + t[1] + " mit Effekt");
                        }
                        break;
                    case "countnear":
                        {
                            var me = Player.m_localPlayer; if (me == null) break;
                            float r = F(t[2]); int n = 0;
                            foreach (var nv in UnityEngine.Object.FindObjectsOfType<ZNetView>())
                                if (nv != null && nv.IsValid() && nv.gameObject.name.StartsWith(t[1]) && (nv.transform.position - me.transform.position).sqrMagnitude < r * r) n++;
                            Log("Raid-Test: Anzahl " + t[1] + " im Umkreis " + r.ToString("0") + " m: " + n);
                        }
                        break;
                    default: Log("unbekannt: " + t[0]); break;
                }
            }
            catch (Exception e) { Log("Fehler bei '" + line + "': " + e.Message); job = null; }
            if (job != null) yield return StartCoroutine(job);
            m_busy = false;
        }

        // Regel-Test: naechsten Grabstein im Umkreis "alles nehmen" (wie E am Grabstein), nach 4 s Ergebnis
        private System.Collections.IEnumerator LootTomb(float r)
        {
            var me = Player.m_localPlayer; if (me == null) yield break;
            TombStone best = null; float bd = r * r;
            foreach (var ts in UnityEngine.Object.FindObjectsOfType<TombStone>()) { if (ts == null) continue; float d2 = (ts.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = ts; } }
            if (best == null) { Log("Regel-Test: kein Grabstein im Umkreis " + r.ToString("0") + ", " + InvInfo()); yield break; }
            var cont = best.GetComponent<Container>();
            int before = cont != null ? cont.GetInventory().NrOfItems() : -1;
            bool asked = cont != null && cont.TakeAll(me);
            yield return new WaitForSeconds(4f);
            int after = (best != null && cont != null) ? cont.GetInventory().NrOfItems() : 0;
            Log("Regel-Test: Grabstein von " + (best != null ? best.GetOwnerName() : "?") + " - Stapel vorher " + before + ", nachher " + after + (asked ? "" : " (Anfrage nicht gestellt)") + ", " + InvInfo());
        }

        // 12.12.: Grab-Sperre testen. ui = wie ein Spieler im Inventar-Fenster (Ausruestung anklicken + "Alles nehmen"),
        // raw = veraenderter Client (Ausruestung direkt aus dem Grab-Inventar nehmen, am Fenster vorbei) -> Server muss zuruecksetzen
        private static void GraveCount(Inventory inv, out int gear, out int mats)
        {
            gear = 0; mats = 0; if (inv == null) return;
            foreach (var it in inv.GetAllItems()) { if (GraveLock.Gear(it)) gear += it.m_stack; else mats += it.m_stack; }
        }
        private System.Collections.IEnumerator GraveTest(float r, string mode)
        {
            var me = Player.m_localPlayer; if (me == null) yield break;
            TombStone best = null; float bd = r * r;
            foreach (var ts in UnityEngine.Object.FindObjectsOfType<TombStone>()) { if (ts == null) continue; float d2 = (ts.transform.position - me.transform.position).sqrMagnitude; if (d2 < bd) { bd = d2; best = ts; } }
            if (best == null) { Log("Grab-Test: kein Grabstein im Umkreis " + r.ToString("0")); yield break; }
            var cont = best.GetComponent<Container>();
            GraveCount(cont.GetInventory(), out int g0, out int m0);
            int b0 = GraveLock.Blocked;
            GraveCount(me.GetInventory(), out int pg0, out int pm0);
            best.Interact(me, false, false);
            float t0 = Time.time;
            while (Time.time - t0 < 6f && (InventoryGui.instance == null || !InventoryGui.instance.IsContainerOpen())) yield return null;
            bool open = InventoryGui.instance != null && InventoryGui.instance.IsContainerOpen();
            if (cont == null || best == null) { Log("Grab-Test: Grab weg (vom Besitzer komplett geleert?)"); yield break; }
            if (mode == "raw")
            {
                foreach (var it in new List<ItemDrop.ItemData>(cont.GetInventory().GetAllItems())) if (GraveLock.Gear(it)) me.GetInventory().MoveItemToThis(cont.GetInventory(), it);
            }
            else if (open)
            {
                var gui = InventoryGui.instance;
                var grid = AccessTools.Field(typeof(InventoryGui), "m_containerGrid").GetValue(gui) as InventoryGrid;
                var sel = AccessTools.Method(typeof(InventoryGui), "OnSelectedItem");
                foreach (var it in new List<ItemDrop.ItemData>(cont.GetInventory().GetAllItems()))
                    if (GraveLock.Gear(it)) { sel.Invoke(gui, new object[] { grid, it, it.m_gridPos, InventoryGrid.Modifier.Move }); break; }
                AccessTools.Method(typeof(InventoryGui), "OnTakeAll").Invoke(gui, null);
            }
            GraveCount(cont.GetInventory(), out int g1, out int m1);
            yield return new WaitForSeconds(6f);
            if (InventoryGui.instance != null && InventoryGui.instance.IsContainerOpen()) InventoryGui.instance.Hide();
            yield return new WaitForSeconds(3f);
            int g2 = -1, m2 = -1; string dbg = "";
            if (best != null && cont != null)
            {
                var nv = cont.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid())
                {
                    byte[] raw = nv.GetZDO().GetByteArray(ZDOVars.s_items); dbg = ", Daten " + (raw?.Length ?? 0) + " Bytes, Besitzer " + (nv.IsOwner() ? "ich" : "anderer") + ", im Fenster Ausruestung/Mat ";
                    int gw, mw; GraveCount(cont.GetInventory(), out gw, out mw); dbg += gw + "/" + mw;
                    var tmp = new Inventory("t", null, 16, 16);
                    try { if (raw != null && raw.Length > 0) tmp.Load(new ZPackage(raw)); } catch (Exception e) { dbg += ", Lesefehler " + e.Message; }
                    GraveCount(tmp, out g2, out m2);
                }
            }
            GraveCount(me.GetInventory(), out int pg1, out int pm1);
            Log("Grab-Test " + mode + ": Grab von " + (best != null ? best.GetOwnerName() : "?") + (open ? "" : " (Fenster nicht offen)") + " - Ausruestung " + g0 + " -> " + g1 + " -> " + g2 + ", Materialien " + m0 + " -> " + m1 + " -> " + m2
                + ", gesperrt " + (GraveLock.Blocked - b0) + ", eigenes Inventar Ausruestung " + pg0 + " -> " + pg1 + ", Materialien " + pm0 + " -> " + pm1 + dbg);
        }

        private System.Collections.IEnumerator MenuInfo(float wait)
        {
            yield return new WaitForSeconds(wait);
            Log("Menue-Test: " + ClanUi.TestInfo());
        }

        private System.Collections.IEnumerator CineWhere(string what, float wait)
        {
            yield return new WaitForSeconds(wait);
            Vector3 j = Cinema.JumpTo; Vector3 cam = Cinema.CamPos;
            float d = new Vector2(cam.x - j.x, cam.z - j.z).magnitude;
            Log("Kino-Test " + what + ": aktiv " + Cinema.Active + ", " + Cinema.TestWhere() + ", Abstand zum gewaehlten Spieler " + d.ToString("0") + " m, Spruenge " + Cinema.Jumps);
        }

        private System.Collections.IEnumerator TeleWait(string what)
        {
            float t0 = Time.realtimeSinceStartup; int f0 = LoadWatch.Forced, a0 = LoadWatch.Aborted;
            yield return null;
            var me = Player.m_localPlayer;
            while (me != null && me.IsTeleporting() && Time.realtimeSinceStartup - t0 < 120f) { yield return new WaitForSeconds(0.25f); me = Player.m_localPlayer; }
            Vector3 p = me != null ? me.transform.position : Vector3.zero;
            Log("Teleport-Test: " + what + " - " + (me != null && me.IsTeleporting() ? "HAENGT noch nach 120 s" : "fertig nach " + (Time.realtimeSinceStartup - t0).ToString("0.0") + " s")
                + ", Position " + p.x.ToString("0") + "," + p.y.ToString("0") + "," + p.z.ToString("0") + ", Notbremse " + (LoadWatch.Forced - f0) + ", zurueck " + (LoadWatch.Aborted - a0) + ", gesperrt " + BlockTest.Blocked);
        }

        private static string InvInfo()
        {
            var me = Player.m_localPlayer; if (me == null) return "keine Figur";
            int stacks = 0, items = 0;
            foreach (var it in me.GetInventory().GetAllItems()) { stacks++; items += it.m_stack; }
            int tombs = 0;
            foreach (var ts in UnityEngine.Object.FindObjectsOfType<TombStone>()) if (ts != null && (ts.transform.position - me.transform.position).sqrMagnitude < 150f * 150f) tombs++;
            return "Inventar " + stacks + " Stapel / " + items + " Teile, Grabsteine im Umkreis 150 m: " + tombs;
        }

        // ------------------------------------------------------------------ Test: Aufheben/Pfluecken
        private static int SpawnNear(string prefab, int n, float r)
        {
            var p = Player.m_localPlayer; var scene = ZNetScene.instance;
            if (p == null || scene == null) return 0;
            var pf = scene.GetPrefab(prefab);
            if (pf == null) { Log("Pflueck-Test: Vorlage " + prefab + " gibt es nicht"); return 0; }
            Vector3 c = p.transform.position + p.transform.forward * (r + 1.5f);
            int made = 0;
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / Mathf.Max(1, n);
                Vector3 pos = c + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r;
                pos.y = H(pos.x, pos.z) + 0.3f;
                var go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.Euler(0f, a * Mathf.Rad2Deg, 0f));
                var idrop = go.GetComponent<ItemDrop>();
                if (idrop != null) { var rb = go.GetComponent<Rigidbody>(); if (rb != null) rb.linearVelocity = Vector3.zero; }
                made++;
            }
            return made;
        }

        // Alles Aufhebbare/Pflueckbare im Umkreis, das jemand ANDERES besitzt: der Reihe nach wie mit "E" benutzen und messen, wie
        // lange es dauert, bis es weg (aufgehoben) bzw. gepflueckt ist. Ergebnis ins Log: "Pflueck-Test Ergebnis: ..."
        private IEnumerator PickTest(float radius, float secs)
        {
            var p = Player.m_localPlayer;
            if (p == null) yield break;
            var drops = new List<ItemDrop>(); var picks = new List<Pickable>();
            foreach (var d in UnityEngine.Object.FindObjectsByType<ItemDrop>(FindObjectsSortMode.None))
                if (d != null && Vector3.Distance(d.transform.position, p.transform.position) <= radius) { var nv = d.GetComponent<ZNetView>(); if (nv != null && nv.IsValid() && !nv.IsOwner()) drops.Add(d); }
            foreach (var k in UnityEngine.Object.FindObjectsByType<Pickable>(FindObjectsSortMode.None))
                if (k != null && Vector3.Distance(k.transform.position, p.transform.position) <= radius) { var nv = k.GetComponent<ZNetView>(); if (nv != null && nv.IsValid() && !nv.IsOwner() && !nv.GetZDO().GetBool(ZDOVars.s_picked)) picks.Add(k); }
            Log("Pflueck-Test: " + drops.Count + " Gegenstaende, " + picks.Count + " Pflanzen/Steine im Umkreis " + radius.ToString("0") + " m (fremder Besitz)");
            var dropMs = new List<float>(); var pickMs = new List<float>(); int dropFail = 0, pickFail = 0;
            foreach (var d in drops)
            {
                if (d == null) continue;
                var nv = d.GetComponent<ZNetView>();
                float t0 = Time.realtimeSinceStartup;
                try { d.Interact(p, false, false); } catch (Exception e) { Log("Pflueck-Test Aufheben: " + e.Message); }
                while (d != null && nv != null && nv.IsValid() && Time.realtimeSinceStartup - t0 < secs) yield return null;
                if (d == null || nv == null || !nv.IsValid()) dropMs.Add((Time.realtimeSinceStartup - t0) * 1000f); else dropFail++;
                yield return new WaitForSecondsRealtime(0.3f);
            }
            foreach (var k in picks)
            {
                if (k == null) continue;
                var nv = k.GetComponent<ZNetView>();
                float t0 = Time.realtimeSinceStartup;
                try { k.Interact(p, false, false); } catch (Exception e) { Log("Pflueck-Test Pfluecken: " + e.Message); }
                while (k != null && nv != null && nv.IsValid() && !nv.GetZDO().GetBool(ZDOVars.s_picked) && Time.realtimeSinceStartup - t0 < secs) yield return null;
                bool done = k == null || nv == null || !nv.IsValid() || nv.GetZDO().GetBool(ZDOVars.s_picked);   // Steine/Aeste verschwinden beim Pfluecken
                if (done) pickMs.Add((Time.realtimeSinceStartup - t0) * 1000f); else pickFail++;
                yield return new WaitForSecondsRealtime(0.3f);
            }
            string Sum(List<float> l) { if (l.Count == 0) return "-"; l.Sort(); float sum = 0f; foreach (var x in l) sum += x; return "Mitte " + l[l.Count / 2].ToString("0") + " ms, Schnitt " + (sum / l.Count).ToString("0") + " ms, max " + l[l.Count - 1].ToString("0") + " ms"; }
            Log("Pflueck-Test Ergebnis: Aufheben " + dropMs.Count + " ok / " + dropFail + " nicht geschafft (" + Sum(dropMs) + ") | Pfluecken " + pickMs.Count + " ok / " + pickFail + " nicht geschafft (" + Sum(pickMs) + ")");
        }

        private static readonly System.Reflection.FieldInfo s_lastHit = HarmonyLib.AccessTools.Field(typeof(Character), "m_lastHit");
        private static string AnimDiag(Player p)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                var vis = p.GetVisual();
                sb.Append("Visual ").Append(vis == null ? "fehlt" : (vis.activeInHierarchy ? "aktiv" : "INAKTIV"));
                var ans = p.GetComponentsInChildren<Animator>(true);
                sb.Append(", Animatoren ").Append(ans.Length);
                foreach (var a in ans) sb.Append(" [").Append(a.name).Append(a.gameObject.activeInHierarchy ? " aktiv" : " inaktiv").Append(a.enabled ? " an " : " AUS ").Append(a.cullingMode).Append(" speed ").Append(a.speed.ToString("0.0")).Append(a.runtimeAnimatorController == null ? " ohne Controller" : "").Append("]");
                var rs = p.GetComponentsInChildren<SkinnedMeshRenderer>(true); int vis2 = 0; foreach (var r in rs) if (r.isVisible) vis2++;
                sb.Append(", sichtbar ").Append(vis2).Append("/").Append(rs.Length);
                sb.Append(", tot ").Append(p.IsDead()).Append(", lokal ").Append(Player.m_localPlayer == p).Append(", Kamera ").Append(Camera.main != null ? (Camera.main.enabled ? "an" : "aus") : "keine");
                return sb.ToString();
            }
            catch (Exception e) { return "Diagnose-Fehler " + e.Message; }
        }

        // 15.12. Replay-Test: echte Nahkampf-Angriffe (Animation, Waffen-Effekte, Treffer) auf die naechste Kreatur
        private IEnumerator Fight(float secs, float r)
        {
            var me = Player.m_localPlayer;
            if (me == null) yield break;
            me.SetGodMode(true);
            float t0 = Time.realtimeSinceStartup; int attacks = 0, refused = 0;
            while (Time.realtimeSinceStartup - t0 < secs && me != null && !me.IsDead())
            {
                Character best = null; float bd = r * r;
                foreach (var c in Character.GetAllCharacters())
                {
                    if (c == null || c == me || c.IsPlayer() || c.IsDead() || c.IsTamed()) continue;
                    float d2 = (c.transform.position - me.transform.position).sqrMagnitude;
                    if (d2 < bd) { bd = d2; best = c; }
                }
                if (best != null)
                {
                    Vector3 d = best.transform.position - me.transform.position; d.y = 0f;
                    float dist = d.magnitude;
                    if (dist > 0.1f) { me.SetLookDir(d / dist); me.transform.rotation = Quaternion.LookRotation(d / dist); }
                    // hinlaufen (Test: einfach schieben), dann zuschlagen
                    if (dist > 2.4f && !me.InAttack())
                    {
                        Vector3 np = me.transform.position + d / dist * Mathf.Min(dist - 2.2f, 5f * Time.deltaTime);
                        if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(np, out float gy)) np.y = gy;
                        me.transform.position = np;
                    }
                    else if (dist <= 3.4f && !me.InAttack()) { if (me.StartAttack(best, false)) attacks++; else refused++; }
                }
                yield return null;
            }
            int left = 0; foreach (var c in Character.GetAllCharacters()) if (c != null && !c.IsPlayer() && !c.IsDead() && me != null && (c.transform.position - me.transform.position).sqrMagnitude < r * r) left++;
            Log("Replay-Test: Kampf vorbei, " + attacks + " Angriffe (" + refused + " abgelehnt), noch " + left + " Gegner");
        }

        private IEnumerator WaitRespawn(Player dead, bool god = false, bool ghost = false)
        {
            float t0 = Time.realtimeSinceStartup, nextDiag = t0 + 20f;
            // Valheim ruft OnDeath erst ueber das Animations-Ereignis "Die" der Todes-Animation. Laeuft die Figur-Animation im
            // Hintergrund-Testfenster nicht (Figur nicht sichtbar), kommt das nie -> kein Respawn. Dann nach 4 s von Hand.
            yield return new WaitForSecondsRealtime(4f);
            if (dead != null && dead.IsDead() && Game.instance != null && !Game.instance.WaitingForRespawn() && !Game.instance.IsInvoking("_RequestRespawn") && Player.m_localPlayer == dead)
            {
                Log("Raid-Test: Todes-Animation hat OnDeath nicht ausgeloest (" + AnimDiag(dead) + ") -> OnDeath von Hand");
                try { dead.OnDeath(); } catch (Exception e) { Log("Raid-Test: OnDeath: " + e.Message); }
            }
            while (Time.realtimeSinceStartup - t0 < 180f)
            {
                var me = Player.m_localPlayer;
                if (me != null && me != dead && !me.IsDead())
                {
                    if (god) me.SetGodMode(true); if (ghost) me.SetGhostMode(true);
                    if (m_hideAfterDeath) { m_hideHud = true; m_hideAfterDeath = false; }
                    Log("Raid-Test: wieder da nach " + (Time.realtimeSinceStartup - t0).ToString("0") + " s bei " + me.transform.position.x.ToString("0") + "," + me.transform.position.z.ToString("0") + ", " + InvInfo()); yield break;
                }
                if (Time.realtimeSinceStartup > nextDiag) { nextDiag += 20f; Log("Raid-Test: noch tot nach " + (Time.realtimeSinceStartup - t0).ToString("0") + " s - " + AreaDiag()); }
                yield return new WaitForSecondsRealtime(0.5f);
            }
            Log("Raid-Test: nach 180 s nicht wieder da");
        }

        // Warum wartet der Respawn/Ladebildschirm? Startpunkt bekannt, Gebiet geladen, welche Objekte fehlen noch als Spielobjekt
        internal static string AreaDiag() => AreaDiag(null);
        internal static string AreaDiag(Vector3? at)
        {
            try
            {
                var zs = ZoneSystem.instance; var scene = ZNetScene.instance; var man = ZDOMan.instance;
                if (zs == null || scene == null || man == null || Game.instance == null) return "nicht bereit";
                Vector3 pt;
                var prof = Game.instance.GetPlayerProfile();
                string src;
                if (at.HasValue) { pt = at.Value; src = "Bezugspunkt"; }
                else if (prof != null && prof.HaveCustomSpawnPoint()) { pt = prof.GetCustomSpawnPoint(); src = "Bett"; }
                else if (zs.GetLocationIcon(Game.instance.m_StartLocation, out var sp)) { pt = sp; src = "Start"; }
                else return "Startpunkt UNBEKANNT (keine Ortsmarke " + Game.instance.m_StartLocation + ") - Bezugspunkt " + ZNet.instance.GetReferencePosition().ToString("0");
                if (!zs.GetLocationIcon(Game.instance.m_StartLocation, out var _)) src += ", Startort-Marke FEHLT";
                var zone = ZoneSystem.GetZone(pt);
                var sb = new System.Text.StringBuilder(src + " " + pt.x.ToString("0") + "," + pt.z.ToString("0") + ", Gebiet geladen " + zs.IsZoneLoaded(zone) + ", bereit " + scene.IsAreaReady(pt));
                var list = new List<ZDO>(); man.FindSectorObjects(zone, new SimulationDistance(1, 0), list);
                var miss = new Dictionary<string, int>(); int nMiss = 0;
                foreach (var z in list)
                {
                    if (!scene.IsPrefabZDOValid(z) || scene.FindInstance(z) != null) continue;
                    nMiss++;
                    var go = scene.GetPrefab(z.GetPrefab()); string nm = go != null ? go.name : z.GetPrefab().ToString();
                    if (z.GetPrefab() == "Player".GetStableHashCode()) nm += z.IsOwner() ? "(meiner)" : "(fremd)";
                    miss.TryGetValue(nm, out int c); miss[nm] = c + 1;
                }
                sb.Append(", Objekte ").Append(list.Count).Append(", ohne Spielobjekt ").Append(nMiss);
                int k = 0; foreach (var kv in miss) { if (k++ >= 6) break; sb.Append(k == 1 ? ": " : ", ").Append(kv.Key).Append(" x").Append(kv.Value); }
                return sb.ToString();
            }
            catch (Exception e) { return "Fehler " + e.Message; }
        }

        // Bauteile im Umkreis: Abstand zum echten Boden und Stuetzwert (gegen "Dorf stuerzt ein")
        private static readonly System.Reflection.MethodInfo s_getSupport = HarmonyLib.AccessTools.Method(typeof(WearNTear), "GetSupport");
        private IEnumerator SupportCheck(float radius)
        {
            var p = Player.m_localPlayer;
            if (p == null) { Log("Stuetz-Test: kein Spieler"); yield break; }
            yield return new WaitForSecondsRealtime(2f);
            int n = 0, owned = 0, weak = 0; float gmin = 99f, gmax = -99f, smin = 9999f;
            foreach (var w in UnityEngine.Object.FindObjectsByType<WearNTear>(FindObjectsSortMode.None))
            {
                if (w == null || Vector3.Distance(w.transform.position, p.transform.position) > radius) continue;
                var nv = w.GetComponent<ZNetView>(); if (nv == null || !nv.IsValid()) continue;
                n++; if (nv.IsOwner()) owned++;
                float g = 0f;
                try { g = w.transform.position.y - ZoneSystem.instance.GetGroundHeight(w.transform.position); } catch { }
                gmin = Mathf.Min(gmin, g); gmax = Mathf.Max(gmax, g);
                float sup = 0f; try { sup = (float)s_getSupport.Invoke(w, null); } catch { }
                smin = Mathf.Min(smin, sup);
                if (sup < 1f) weak++;
            }
            Log("Stuetz-Test: " + n + " Bauteile (" + owned + " meine), Hoehe ueber Boden " + gmin.ToString("0.00") + " bis " + gmax.ToString("0.00") + " m, Stuetze min " + smin.ToString("0") + ", schwach " + weak);
        }

        private IEnumerator HitPieces(float radius, float dmg, int count, bool wardOnly)
        {
            var p = Player.m_localPlayer;
            if (p == null) { Log("Raid-Test Ergebnis: 0 Bauteile getroffen (kein Spieler)"); yield break; }
            var list = new List<WearNTear>();
            foreach (var w in UnityEngine.Object.FindObjectsByType<WearNTear>(FindObjectsSortMode.None))
            {
                if (w == null || Vector3.Distance(w.transform.position, p.transform.position) > radius) continue;
                if (wardOnly && w.GetComponent<PrivateArea>() == null) continue;
                if (!wardOnly && (w.GetComponent<PrivateArea>() != null || w.GetComponent<Container>() != null)) continue;
                list.Add(w);
            }
            list.Sort((a, b) => Vector3.Distance(a.transform.position, p.transform.position).CompareTo(Vector3.Distance(b.transform.position, p.transform.position)));
            if (list.Count > count) list.RemoveRange(count, list.Count - count);
            var before = new List<float>();
            foreach (var w in list)
            {
                var nv = w.GetComponent<ZNetView>();
                before.Add(nv != null && nv.IsValid() ? nv.GetZDO().GetFloat(ZDOVars.s_health, w.m_health) : -1f);
                var hit = new HitData();
                hit.m_damage.m_blunt = dmg; hit.m_damage.m_chop = dmg; hit.m_damage.m_pickaxe = dmg; hit.m_damage.m_slash = dmg;
                hit.m_point = w.transform.position + Vector3.up; hit.m_dir = (w.transform.position - p.transform.position).normalized;
                hit.m_toolTier = 10; hit.SetAttacker(p);
                try { w.Damage(hit); } catch (Exception e) { Log("Raid-Test Treffer: " + e.Message); }
            }
            yield return new WaitForSecondsRealtime(3f);
            var sb = new System.Text.StringBuilder();
            int destroyed = 0, damaged = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var w = list[i]; var nv = w != null ? w.GetComponent<ZNetView>() : null;
                if (w == null || nv == null || !nv.IsValid()) { destroyed++; sb.Append(" ").Append(before[i].ToString("0")).Append("->weg"); continue; }
                float after = nv.GetZDO().GetFloat(ZDOVars.s_health, w.m_health);
                if (after < before[i] - 0.5f) damaged++;
                sb.Append(" ").Append(before[i].ToString("0")).Append("->").Append(after.ToString("0"));
            }
            Log("Raid-Test Ergebnis: " + list.Count + " " + (wardOnly ? "Ward" : "Bauteile") + " getroffen, beschaedigt " + damaged + ", zerstoert " + destroyed + " |" + sb);
        }

        // Reste frueherer Bot-Laeufe (Mauern, Portale, Grabsteine) wegraeumen - nur Objekte mit Bot-Kennung
        private static readonly HashSet<int> s_junk = new HashSet<int> { "stone_wall_4x2".GetStableHashCode(), "portal_wood".GetStableHashCode(), "Player_tombstone".GetStableHashCode(), "woodwall".GetStableHashCode(), "VikingShip".GetStableHashCode() };
        private static int Junk(Vector3 center, float radius)
        {
            var man = ZDOMan.instance; var scene = ZNetScene.instance;
            if (man == null || scene == null) return 0;
            var z0 = ZoneSystem.GetZone(center - new Vector3(radius, 0f, radius));
            var z1 = ZoneSystem.GetZone(center + new Vector3(radius, 0f, radius));
            long me = ZDOMan.GetSessionID();
            var tmp = new List<ZDO>();
            int n = 0; float r2 = radius * radius;
            for (int zx = z0.x; zx <= z1.x; zx++)
                for (int zy = z0.y; zy <= z1.y; zy++)
                {
                    tmp.Clear();
                    man.FindSectorObjects(new Vector2s(zx, zy), new SimulationDistance(0, 0), tmp);
                    foreach (var z in tmp)
                    {
                        if (z == null || !z.IsValid() || !CrowdScenes.IsBotUid(z.m_uid.UserID) || !s_junk.Contains(z.GetPrefab())) continue;
                        Vector3 v = z.GetPosition() - center;
                        if (v.x * v.x + v.z * v.z > r2) continue;
                        try
                        {
                            var nv = scene.FindInstance(z);
                            if (nv != null) { nv.ClaimOwnership(); scene.Destroy(nv.gameObject); }
                            else { z.SetOwner(me); man.DestroyZDO(z); }
                            n++;
                        }
                        catch { }
                    }
                }
            return n;
        }

        private void Control(string cmd)
        {
            if (string.IsNullOrEmpty(m_control)) return;
            try
            {
                string existing = File.Exists(m_control) ? File.ReadAllText(m_control) : "";
                File.WriteAllText(m_control, (existing.Length > 0 ? existing.TrimEnd() + "\n" : "") + cmd + "\n");
            }
            catch (Exception e) { Log("Steuerdatei: " + e.Message); }
        }

        private IEnumerator Wait(float s) { float end = Time.realtimeSinceStartup + s; while (Time.realtimeSinceStartup < end) yield return null; }

        private IEnumerator Goto(float x, float z, float settle)
        {
            var p = Player.m_localPlayer;
            if (p == null) yield break;
            Vector3 to = new Vector3(x, H(x, z) + 0.5f, z);
            bool far = (p.transform.position - to).magnitude > 120f;
            // Valheim lehnt einen Teleport in den ersten 2 s nach dem letzten (oder nach dem Spawnen) ab -> bis zu 15 s neu versuchen
            float tr0 = Time.realtimeSinceStartup;
            while (p != null && !p.TeleportTo(to, p.transform.rotation, far) && Time.realtimeSinceStartup - tr0 < 15f) { yield return new WaitForSecondsRealtime(0.5f); p = Player.m_localPlayer; }
            if (p == null) yield break;
            float t0 = Time.realtimeSinceStartup;
            yield return null;
            while (p != null && p.IsTeleporting() && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            // Bodenhoehe ist erst nach dem Laden genau
            if (p != null && ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(new Vector3(x, 500f, z), out float gh) && Mathf.Abs(p.transform.position.y - gh) > 3f)
                p.transform.position = new Vector3(x, Mathf.Max(gh, 30f) + 0.3f, z);
            yield return Wait(settle);
            Log("angekommen bei " + (p != null ? p.transform.position.x.ToString("0") + "," + p.transform.position.z.ToString("0") : "?") + " (Ziel " + x.ToString("0") + "," + z.ToString("0") + ") nach " + (Time.realtimeSinceStartup - t0).ToString("0.0", CultureInfo.InvariantCulture) + " s");
        }

        public static bool RecordAudio;
        // 17.12.: Test Eisenlauf: naechsten vollen Karren holen, neben mich stellen und anspannen (wie "E" am Karren)
        private IEnumerator IronCart()
        {
            var me = Player.m_localPlayer; Vagon best = null; float bd = 1e9f;
            foreach (var v in UnityEngine.Object.FindObjectsOfType<Vagon>())
            {
                if (v == null || v.m_container == null) continue; var inv = v.m_container.GetInventory(); if (inv == null || inv.CountItems("$item_iron") <= 0) continue;
                float d = me != null ? Vector3.Distance(v.transform.position, me.transform.position) : 0f; if (d < bd) { bd = d; best = v; }
            }
            if (me == null || best == null) { Log("Karren: keiner mit Eisen in der Naehe"); yield break; }
            var nv = best.GetComponent<ZNetView>(); nv.ClaimOwnership();
            yield return Wait(0.3f);
            var rb = best.GetComponent<Rigidbody>();
            best.transform.rotation = me.transform.rotation;
            var off = best.m_attachPoint != null ? best.m_attachPoint.position - best.transform.position : -me.transform.forward * 2.5f;
            var at = me.transform.position + best.m_attachOffset - off + Vector3.up * 0.2f;
            best.transform.position = at; if (rb != null) { rb.position = at; rb.rotation = me.transform.rotation; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            yield return Wait(0.6f);
            bool ok = false; try { best.Interact(me, false, false); ok = true; } catch (Exception e) { Log("Karren: " + e.Message); }
            yield return Wait(2f);
            Log("Karren: " + bd.ToString("0") + " m entfernt geholt, angespannt " + best.IsAttached(me) + " (Interact " + ok + "), Eisen drin " + best.m_container.GetInventory().CountItems("$item_iron") + ", abgegeben bisher " + IronRunUi.Sent + " + Karren " + IronRunUi.SentCart);
        }
        // 17.12.: Test: echte Feuerpfeile von der Kamera aus auf den Boss schiessen (laeuft durch denselben Weg wie ein Bogenschuss)
        private IEnumerator BossShoot(int n, float every)
        {
            int shot = 0;
            for (int i = 0; i < n; i++)
            {
                var me = Player.m_localPlayer; var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("bow_projectile_fire") : null;
                if (me != null && pf != null && SpectacleFx.BossCenter(out var c))
                {
                    var from = (CamActive ? CamPos : me.transform.position + Vector3.up * 1.6f) + Vector3.down * 0.6f + (CamRot * Vector3.right) * 0.5f;
                    var go = UnityEngine.Object.Instantiate(pf, from, Quaternion.LookRotation(c - from));
                    var pr = go.GetComponent<Projectile>();
                    if (pr != null) { pr.Setup(me, (c - from).normalized * 70f, -1f, null, null, null); shot++; }
                    try { AudioMan.instance?.GetActiveAudioListener(); } catch { }
                }
                yield return Wait(every * UnityEngine.Random.Range(0.7f, 1.3f));
            }
            Log("Boss-Pfeile: " + shot + " geschossen, " + SpectacleFx.ArrowsHomed + " zielsuchend, " + SpectacleFx.HitsSent + " Treffer gemeldet");
        }

        // ------------------------------------------------------------------ Kamerafahrten
        private static float Smooth(float u) { u = Mathf.Clamp01(u); return u * u * (3f - 2f * u); }
        private static Quaternion Look(Vector3 from, Vector3 to) { var d = to - from; return d.sqrMagnitude < 0.001f ? Quaternion.identity : Quaternion.LookRotation(d); }
        private static Vector3 Dir(float yawDeg) => new Vector3(Mathf.Sin(yawDeg * Mathf.Deg2Rad), 0f, Mathf.Cos(yawDeg * Mathf.Deg2Rad));

        private Func<float, float, bool> MakePath(string[] t, int o)
        {
            string kind = t[o];
            float A(int k) => F(t[o + k]);
            switch (kind)
            {
                case "self":
                {
                    // 16.12. spaet: Kamera haengt hinter/ueber der eigenen Figur (Walkueren-Flug): self <abstand> <hoehe> <seitengrad> [blickhoehe]
                    float dist = A(1), h = A(2), side = A(3), lh = t.Length > o + 4 ? A(4) : 1.2f;
                    Vector3 sm = Vector3.zero; bool first = true;
                    return (u, dt) =>
                    {
                        var me = Player.m_localPlayer; if (me == null) return true;
                        Vector3 p = me.transform.position, f = me.transform.forward; f.y = 0f; if (f.sqrMagnitude < 0.01f) f = Vector3.forward; f.Normalize();
                        Vector3 back = Quaternion.Euler(0f, side, 0f) * -f;
                        Vector3 want = p + back * dist + Vector3.up * h;
                        sm = first ? want : Vector3.Lerp(sm, want, Mathf.Clamp01(dt * 4f)); first = false;
                        CamPos = sm; CamRot = Look(sm, p + Vector3.up * lh);
                        return true;
                    };
                }
                case "aim":
                {
                    // fester Kamerapunkt, schaut auf einen Punkt (auch hoch in der Luft): aim <x> <y> <z> <lx> <ly> <lz>  (absolute Hoehen)
                    Vector3 cp = new Vector3(A(1), A(2), A(3)), lp = new Vector3(A(4), A(5), A(6));
                    return (u, dt) => { CamPos = cp; CamRot = Look(cp, lp); return true; };
                }
                case "orbit":
                {
                    float cx = A(1), cz = A(2), r = A(3), h = A(4), a0 = A(5), a1 = A(6), lh = t.Length > o + 7 ? A(7) : 2f;
                    float cy = H(cx, cz);
                    return (u, dt) =>
                    {
                        float a = Mathf.Lerp(a0, a1, Smooth(u));
                        Vector3 pos = new Vector3(cx, 0f, cz) + Dir(a) * r;
                        pos.y = Mathf.Max(cy + h, H(pos.x, pos.z) + 2.5f);
                        CamPos = pos; CamRot = Look(pos, new Vector3(cx, cy + lh, cz));
                        return true;
                    };
                }
                case "line":
                {
                    float x0 = A(1), z0 = A(2), h0 = A(3), x1 = A(4), z1 = A(5), h1 = A(6);
                    float lx0 = A(7), lz0 = A(8), lh0 = A(9), lx1 = A(10), lz1 = A(11), lh1 = A(12);
                    float y0 = H(x0, z0) + h0, y1 = H(x1, z1) + h1, ly0 = H(lx0, lz0) + lh0, ly1 = H(lx1, lz1) + lh1;
                    return (u, dt) =>
                    {
                        float s = Smooth(u);
                        Vector3 pos = new Vector3(Mathf.Lerp(x0, x1, s), Mathf.Lerp(y0, y1, s), Mathf.Lerp(z0, z1, s));
                        pos.y = Mathf.Max(pos.y, H(pos.x, pos.z) + 2f);
                        Vector3 look = new Vector3(Mathf.Lerp(lx0, lx1, s), Mathf.Lerp(ly0, ly1, s), Mathf.Lerp(lz0, lz1, s));
                        CamPos = pos; CamRot = Look(pos, look);
                        return true;
                    };
                }
                case "track":
                {
                    // 17.12.: Zuschauerblick: Kamera faehrt von A nach B (Hoehe ueber Boden) und dreht den Kopf zu den Riesen (Mitte aus mehreren, geglaettet)
                    //   track <x0> <z0> <h0> <x1> <z1> <h1> <id[,id...]> [extra hoehe] [drehtempo]
                    float x0 = A(1), z0 = A(2), h0 = A(3), x1 = A(4), z1 = A(5), h1 = A(6);
                    var ids = t[o + 7].Split(','); float lift = t.Length > o + 8 ? A(8) : 0f, rate = t.Length > o + 9 ? A(9) : 2.2f;
                    float y0 = H(x0, z0) + h0, y1 = H(x1, z1) + h1;
                    Quaternion sm = Quaternion.identity; bool first = true;
                    return (u, dt) =>
                    {
                        float s = Smooth(u);
                        Vector3 pos = new Vector3(Mathf.Lerp(x0, x1, s), Mathf.Lerp(y0, y1, s), Mathf.Lerp(z0, z1, s));
                        Vector3 sum = Vector3.zero; int n = 0;
                        foreach (var id in ids) if (SpectacleFx.GiantCenter(id, out var c)) { sum += c; n++; }
                        Quaternion want = n > 0 ? Look(pos, sum / n + Vector3.up * lift) : (first ? CamRot : sm);
                        sm = first ? want : Quaternion.Slerp(sm, want, Mathf.Clamp01(dt * rate)); first = false;
                        CamPos = pos; CamRot = sm;
                        return true;
                    };
                }
                case "crane":
                {
                    float x = A(1), z = A(2), h0 = A(3), h1 = A(4), yaw = A(5), p0 = A(6), p1 = A(7);
                    float gy = H(x, z);
                    return (u, dt) =>
                    {
                        float s = Smooth(u);
                        CamPos = new Vector3(x, gy + Mathf.Lerp(h0, h1, s), z);
                        CamRot = Quaternion.Euler(Mathf.Lerp(p0, p1, s), yaw, 0f);
                        return true;
                    };
                }
                case "pan":
                {
                    float x = A(1), z = A(2), h = A(3), y0 = A(4), y1 = A(5), pitch = A(6);
                    float gy = H(x, z);
                    return (u, dt) =>
                    {
                        CamPos = new Vector3(x, gy + h, z);
                        CamRot = Quaternion.Euler(pitch, Mathf.Lerp(y0, y1, Smooth(u)), 0f);
                        return true;
                    };
                }
                case "follow":
                {
                    float gx = A(1), gz = A(2), rad = A(3), yaw = A(4), dist = A(5), h = A(6), side = A(7);
                    float ahead = t.Length > o + 8 ? A(8) : 10f, lh = t.Length > o + 9 ? A(9) : 1.5f;
                    Vector3 c = new Vector3(gx, H(gx, gz), gz);
                    Vector3 smooth = c; bool first = true;
                    return (u, dt) =>
                    {
                        Vector3 sum = Vector3.zero; int n = 0;
                        foreach (var pl in Player.GetAllPlayers())
                        {
                            if (pl == Player.m_localPlayer) continue;
                            Vector3 pp = pl.transform.position;
                            if ((new Vector2(pp.x - c.x, pp.z - c.z)).sqrMagnitude > rad * rad) continue;
                            sum += pp; n++;
                        }
                        if (n > 0) c = Vector3.Lerp(c, sum / n, Mathf.Clamp01(dt * 2f));
                        smooth = first ? c : Vector3.Lerp(smooth, c, Mathf.Clamp01(dt * 1.5f));
                        first = false;
                        Vector3 f = Dir(yaw), r = new Vector3(f.z, 0f, -f.x);
                        Vector3 pos = smooth - f * dist + r * side;
                        pos.y = Mathf.Max(smooth.y + h, H(pos.x, pos.z) + 2f);
                        CamPos = pos; CamRot = Look(pos, smooth + f * ahead + Vector3.up * lh);
                        return true;
                    };
                }
            }
            return null;
        }

        private IEnumerator Shot(string[] t)
        {
            string name = t[1];
            bool rec = !name.StartsWith("-");
            if (!rec) name = name.Substring(1);
            float secs = F(t[2]);
            // 16.12.: "screen" = einfach aufnehmen, was gerade zu sehen ist (z. B. das Regiepult), Kamera nicht anfassen
            bool screen = t.Length > 3 && t[3] == "screen";
            var path = screen ? (Func<float, float, bool>)((u, d) => true) : MakePath(t, 3);
            if (path == null) { Log("unbekannte Fahrt " + t[3]); yield break; }
            // unsichtbare Figur unter die Mitte der Fahrt stellen: Gebiet, Schiffe und Kreaturen werden um die Figur geladen
            path(0.5f, 0f);
            var me = Player.m_localPlayer;
            Vector3 mid = CamPos;
            if (!screen && !CrowdWalk.Active && me != null && new Vector2(me.transform.position.x - mid.x, me.transform.position.z - mid.z).magnitude > 60f)      // 18.12.: nicht, wenn die Figur gerade laeuft/segelt (sie ist das Motiv)
            {
                Vector3 to = new Vector3(mid.x, H(mid.x, mid.z) + 0.5f, mid.z);
                me.TeleportTo(to, me.transform.rotation, false);
                float tw = Time.realtimeSinceStartup;
                yield return null;
                while (me != null && me.IsTeleporting() && Time.realtimeSinceStartup - tw < 20f) yield return null;
                yield return Wait(4f);
                Log("Figur unter die Kamera gestellt (" + mid.x.ToString("0") + "," + mid.z.ToString("0") + ")");
            }
            path(0f, 0f);
            CamActive = !screen;
            // kurz einschwingen lassen (Sichtweite, LOD)
            for (int k = 0; k < 20; k++) { path(0f, Time.unscaledDeltaTime); yield return null; }
            string dir = Path.Combine(m_outDir, name);
            if (rec)
            {
                if (Directory.Exists(dir)) foreach (var f in Directory.GetFiles(dir, "*.jpg")) File.Delete(f);
                Directory.CreateDirectory(dir);
            }
            ShotAudio tap = null;
            if (rec && RecordAudio)
            {
                try
                {
                    var li = AudioMan.instance != null ? AudioMan.instance.GetActiveAudioListener() : null;
                    if (li != null) { tap = li.gameObject.GetComponent<ShotAudio>() ?? li.gameObject.AddComponent<ShotAudio>(); AudioMan.SetSFXVolume(1f); MusicMan.m_masterMusicVolume = 1f; tap.Begin(); }
                }
                catch (Exception e) { Log("Ton: " + e.Message); }
            }
            float start = Time.realtimeSinceStartup;
            int w = Screen.width, h = Screen.height, idx = 0, captured = 0, fps = 30, frames = 0;
            var rt = rec ? new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) : null;
            float worst = 0f, last = start;
            while (true)
            {
                float el = Time.realtimeSinceStartup - start;
                if (el >= secs) break;
                path(el / secs, Time.unscaledDeltaTime);
                yield return new WaitForEndOfFrame();
                float nowR = Time.realtimeSinceStartup;
                worst = Mathf.Max(worst, nowR - last); last = nowR; frames++;
                if (!rec) continue;
                int want = (int)((nowR - start) * fps);
                if (want < idx) continue;
                int first = idx, count = want - idx + 1;
                idx = want + 1;
                if (m_capPending > 30) continue;
                ScreenCapture.CaptureScreenshotIntoRenderTexture(rt);
                System.Threading.Interlocked.Increment(ref m_capPending);
                captured++;
                UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, req =>
                {
                    if (req.hasError) { System.Threading.Interlocked.Decrement(ref m_capPending); return; }
                    byte[] data = req.GetData<byte>().ToArray();
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            byte[] jpg = ImageConversion.EncodeArrayToJPG(data, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h, 0, 93);
                            for (int k = 0; k < count; k++) File.WriteAllBytes(Path.Combine(dir, "f" + (first + k).ToString("00000") + ".jpg"), jpg);
                        }
                        catch (Exception e) { CrowdPlugin.Log.LogWarning("Aufnahme: " + e.Message); }
                        System.Threading.Interlocked.Decrement(ref m_capPending);
                    });
                });
            }
            if (tap != null) { try { Log("Ton: " + tap.End(Path.Combine(dir, "audio.wav"))); } catch (Exception e) { Log("Ton: " + e.Message); } }
            while (m_capPending > 0) yield return null;
            if (rt != null) rt.Release();
            float total = Time.realtimeSinceStartup - start;
            string info = string.Format(CultureInfo.InvariantCulture, "{0} Bilder ({1} echte), {2}x{3}, Spiel-FPS {4:0.0}, laengstes Bild {5:0} ms, Spieler in der Naehe {6}",
                idx, captured, w, h, frames / Mathf.Max(0.01f, total), worst * 1000f, Player.GetAllPlayers().Count);
            Log("Aufnahme " + name + ": " + info);
            if (rec) File.WriteAllText(Path.Combine(m_outDir, name + ".done"), info + "\n" + DateTime.Now.ToString("HH:mm:ss"));
        }
    }

    // 17.12.: Spielton der Aufnahme (Mix am AudioListener) als WAV; Silent = nichts aus den Lautsprechern
    public class ShotAudio : MonoBehaviour
    {
        public static bool Silent = true;
        private readonly List<float> m_buf = new List<float>(48000 * 2 * 200);
        private volatile bool m_on; private int m_ch = 2, m_rate = 48000; private readonly object m_lock = new object();
        public void Begin() { lock (m_lock) m_buf.Clear(); m_rate = AudioSettings.outputSampleRate; m_on = true; }
        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (m_on) { m_ch = channels; lock (m_lock) m_buf.AddRange(data); }
            if (Silent) Array.Clear(data, 0, data.Length);
        }
        public string End(string path)
        {
            m_on = false; float[] d; lock (m_lock) d = m_buf.ToArray();
            using (var fs = new FileStream(path, FileMode.Create))
            using (var bw = new BinaryWriter(fs))
            {
                int bytes = d.Length * 2;
                bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + bytes); bw.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)m_ch);
                bw.Write(m_rate); bw.Write(m_rate * m_ch * 2); bw.Write((short)(m_ch * 2)); bw.Write((short)16); bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(bytes);
                foreach (var f in d) bw.Write((short)Mathf.Clamp(f * 32767f, -32768f, 32767f));
            }
            float secs = d.Length / (float)Mathf.Max(1, m_ch * m_rate);
            return secs.ToString("0.0", CultureInfo.InvariantCulture) + " s Ton, " + m_ch + " Kanaele, " + m_rate + " Hz";
        }
    }

    [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
    public static class DirectorCamPatch
    {
        private static readonly AccessTools.FieldRef<GameCamera, Camera> s_cam = AccessTools.FieldRefAccess<GameCamera, Camera>("m_camera");
        private static readonly AccessTools.FieldRef<GameCamera, Camera> s_sky = AccessTools.FieldRefAccess<GameCamera, Camera>("m_skyCamera");
        private static bool Prefix(GameCamera __instance)
        {
            if (!CrowdDirector.CamActive) return true;
            __instance.transform.position = CrowdDirector.CamPos;
            __instance.transform.rotation = CrowdDirector.CamRot;
            try { s_cam(__instance).fieldOfView = CrowdDirector.CamFov; s_sky(__instance).fieldOfView = CrowdDirector.CamFov; } catch { }
            return false;
        }
    }
}
