using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using Unity.Profiling;
using UnityEngine;

namespace RustyCrowd
{
    // Merkt sich Frame-Grenzen: Ende des letzten Frames bis Beginn der Skripte = Warten auf Grafikkarte/Present + Physik
    [DefaultExecutionOrder(-32000)]
    public class FrameStartProbe : MonoBehaviour
    {
        public static float LastEof, UpdateStart, Gap, Cpu;

        private void Update()
        {
            UpdateStart = Time.realtimeSinceStartup;
            if (LastEof > 0f) Gap = UpdateStart - LastEof;
        }

        private IEnumerator Start()
        {
            var w = new WaitForEndOfFrame();
            while (true)
            {
                yield return w;
                LastEof = Time.realtimeSinceStartup;
                Cpu = LastEof - UpdateStart;
            }
        }
    }

    // Automatischer Messlauf: Bots vor die Kamera holen, jede Einstellung ein paar Sekunden messen
    public class CrowdBench : MonoBehaviour
    {
        private enum St { WaitGame, WaitBots, BotSettle, CfgSettle, CfgMeasure, Done }

        private St m_st = St.WaitGame;
        private int[] m_counts;
        private string[] m_cfgs;
        private float m_cfgSettle, m_cfgMeasure, m_botSettle, m_botTimeout;
        private string m_control, m_outDir, m_runId;
        private bool m_quit;
        private int m_countIdx, m_cfgIdx;
        private float m_until, m_gameSince = -1f, m_botsAsked;
        private float m_yaw;
        private float m_stableSince = -1f;
        private bool m_prepped, m_focusDone;
        private int m_frames;
        private StreamWriter m_out;
        private readonly StringBuilder m_summary = new StringBuilder();

        private readonly List<float> m_frameMs = new List<float>();
        private readonly List<float> m_gapMs = new List<float>();
        private readonly List<float> m_cpuMs = new List<float>();
        private double m_upd, m_fix, m_late, m_scene, m_net, m_crowd;
        private int m_fixedSteps, m_animUpdates, m_visSum, m_remoteSum, m_samples;
        private long m_netInStart;
        private float m_measureStart;
        private readonly int[] m_tierSum = new int[4];
        private readonly Dictionary<string, ProfilerRecorder> m_rec = new Dictionary<string, ProfilerRecorder>();
        private readonly Dictionary<string, double> m_recSum = new Dictionary<string, double>();

        private static readonly AccessTools.FieldRef<Character, Quaternion> s_lookYaw = AccessTools.FieldRefAccess<Character, Quaternion>("m_lookYaw");
        private static readonly AccessTools.FieldRef<Player, float> s_lookPitch = AccessTools.FieldRefAccess<Player, float>("m_lookPitch");
        private static readonly AccessTools.FieldRef<Player, bool> s_debugFly = AccessTools.FieldRefAccess<Player, bool>("m_debugFly");
        private static readonly AccessTools.FieldRef<GameCamera, float> s_camDist = AccessTools.FieldRefAccess<GameCamera, float>("m_distance");
        private float m_pitch = 6f;
        private Vector3 m_hover;
        private bool m_hasHover;

        public static string Arg(string name, string def)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++)
                if (a[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return a[i + 1];
            return def;
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        private void Awake()
        {
            m_counts = Arg("-crowd_counts", "100,300,500").Split(',').Select(s => int.Parse(s.Trim())).ToArray();
            m_cfgs = Arg("-crowd_configs", "vanilla,lodb,lodb_nopart,lodb_notrail,lodb_all,lodb_freeze,lodb_hidefar,vanilla2").Split(',').Select(s => s.Trim().ToLowerInvariant()).ToArray();
            m_cfgSettle = F(Arg("-crowd_settle", "3"));
            m_cfgMeasure = F(Arg("-crowd_measure", "8"));
            m_botSettle = F(Arg("-crowd_botsettle", "12"));
            m_botTimeout = F(Arg("-crowd_bottimeout", "90"));
            m_control = Arg("-crowd_control", "");
            m_outDir = Arg("-crowd_out", Path.Combine(Paths(), "results"));
            m_quit = Arg("-crowd_quit", "1") != "0";
            m_runId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            Directory.CreateDirectory(m_outDir);
            m_out = new StreamWriter(Path.Combine(m_outDir, "crowd_" + m_runId + ".jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
            m_summary.AppendLine("# Crowd-Messung " + m_runId);
            m_summary.AppendLine();
            m_summary.AppendLine("Client mit Rusty Crowd, Bots als Keil vor der Kamera.");
            m_summary.AppendLine();
            m_summary.AppendLine("| Bots | Einstellung | Spieler geladen | im Bild | FPS | Frame p50 / p95 ms | Skripte ms (Update / Fixed / Late) | Fixed-Schritte pro Frame | Warten+Physik ms | Draw Calls | Batches | Schatten-Caster | Netz rein KB/s |");
            m_summary.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            Log("Bench bereit: Bots " + string.Join(",", m_counts) + ", Einstellungen " + string.Join(",", m_cfgs) + ", Steuerdatei " + m_control);
            StartRecorders();
            try { PhaseTimer.Install(); Log("Phasen-Messung aktiv"); }
            catch (Exception e) { Log("Phasen-Messung: " + e.Message); }
        }

        private static string Paths() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos", "ValheimScale");

        private void Log(string s) => CrowdPlugin.Log.LogInfo("Bench: " + s);

        private void StartRecorders()
        {
            var names = new (ProfilerCategory, string)[]
            {
                (ProfilerCategory.Render, "Draw Calls Count"),
                (ProfilerCategory.Render, "Batches Count"),
                (ProfilerCategory.Render, "SetPass Calls Count"),
                (ProfilerCategory.Render, "Triangles Count"),
                (ProfilerCategory.Render, "Shadow Casters Count"),
                (ProfilerCategory.Render, "Visible Skinned Meshes Count"),
                (ProfilerCategory.Internal, "CPU Main Thread Frame Time"),
                (ProfilerCategory.Internal, "CPU Render Thread Frame Time"),
                (ProfilerCategory.Internal, "GPU Frame Time"),
                (ProfilerCategory.Memory, "GC Allocated In Frame"),
            };
            foreach (var (cat, n) in names)
            {
                try
                {
                    var r = ProfilerRecorder.StartNew(cat, n, 1);
                    m_rec[n] = r;
                }
                catch (Exception e) { Log("Recorder " + n + ": " + e.Message); }
            }
        }

        private void OnDestroy()
        {
            foreach (var r in m_rec.Values) r.Dispose();
            m_out?.Dispose();
        }

        private void Control(string cmd)
        {
            if (string.IsNullOrEmpty(m_control)) return;
            try
            {
                // Server liest die Datei jede Sekunde und loescht sie dann
                string existing = File.Exists(m_control) ? File.ReadAllText(m_control) : "";
                File.WriteAllText(m_control, (existing.Length > 0 ? existing.TrimEnd() + "\n" : "") + cmd + "\n");
                Log("Steuerbefehl: " + cmd);
            }
            catch (Exception e) { Log("Steuerdatei: " + e.Message); }
        }

        private void LateUpdate()
        {
            // Fuer die Messung: kein FPS-Limit, kein VSync, kein Ton
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            AudioListener.volume = 0f;
        }

        private bool m_mountInfo;
        private void MountInfo()
        {
            if (m_mountInfo || ZNetScene.instance == null) return;
            m_mountInfo = true;
            foreach (var n in new[] { "Lox", "Asksvin" })
            {
                try
                {
                    var pf = ZNetScene.instance.GetPrefab(n);
                    if (pf == null) { Log("Reittier " + n + ": nicht gefunden"); continue; }
                    var sd = pf.GetComponentInChildren<Sadle>(true);
                    var ch = pf.GetComponent<Character>();
                    string ap = sd != null && sd.m_attachPoint != null ? (pf.transform.InverseTransformPoint(sd.m_attachPoint.position)).ToString("F2") : "-";
                    Log("Reittier " + n + ": Sattel-Animation " + (sd != null ? sd.m_attachAnimation : "-") + ", Sitzpunkt " + ap
                        + ", Tempo laufen/rennen " + (ch != null ? ch.m_walkSpeed + "/" + ch.m_runSpeed : "-") + ", Hash " + n.GetStableHashCode());
                }
                catch (Exception e) { Log("Reittier " + n + ": " + e.Message); }
            }
        }

        // Kampf-Test: Mobs vor der Kamera halten (dieser Client besitzt sie und rechnet ihre KI, wie ein echter Spieler)
        private readonly List<Character> m_mobs = new List<Character>();
        private float m_nextMobTick, m_nextMobLog;
        private int m_mobsSpawned, m_mobsDied;
        private void TickMobs(float now)
        {
            int want = (int)F(Arg("-crowd_mobs", "0"));
            if (want <= 0 || !m_prepped || Player.m_localPlayer == null || ZNetScene.instance == null || ZoneSystem.instance == null) return;
            if (now < m_nextMobTick) return;
            m_nextMobTick = now + 0.1f;
            for (int i = m_mobs.Count - 1; i >= 0; i--)
                if (m_mobs[i] == null || m_mobs[i].IsDead()) { m_mobs.RemoveAt(i); m_mobsDied++; }
            string[] types = Arg("-crowd_mobtypes", "Troll,Greydwarf_Elite,Draugr").Split(',');
            Vector3 basePos = m_hasHover ? m_hover : Player.m_localPlayer.transform.position;
            for (int k = 0; k < 4 && m_mobs.Count < want; k++)
            {
                var pf = ZNetScene.instance.GetPrefab(types[m_mobsSpawned % types.Length].Trim());
                if (pf == null) { if (m_mobsSpawned == 0) Log("Mob-Prefab fehlt: " + types[0]); m_mobsSpawned++; return; }
                float ang = m_yaw + UnityEngine.Random.Range(-45f, 45f);
                float dist = UnityEngine.Random.Range(24f, 60f);
                Vector3 pos = basePos + Quaternion.Euler(0f, ang, 0f) * Vector3.forward * dist;
                if (ZoneSystem.instance.GetGroundHeight(pos, out float h)) pos.y = h + 0.2f;
                var go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.Euler(0f, m_yaw + 180f, 0f));
                var c = go.GetComponent<Character>();
                if (c != null) m_mobs.Add(c);
                m_mobsSpawned++;
            }
            if (now >= m_nextMobLog)
            {
                m_nextMobLog = now + 10f;
                Log("Mobs: lebend " + m_mobs.Count + ", gespawnt " + m_mobsSpawned + ", gestorben " + m_mobsDied + ", FPS " + (1f / Mathf.Max(0.0001f, Time.smoothDeltaTime)).ToString("0") + ", Gegnersuche " + CrowdFindEnemyPatch.Calls + "x / " + CrowdFindEnemyPatch.Checks + " Pruefungen, Spieler-Objekte " + Player.GetAllPlayers().Count + ", Charaktere " + Character.GetAllCharacters().Count);
            }
        }

        private void Update()
        {
            m_frames++;
            try { TickMobs(Time.realtimeSinceStartup); } catch (Exception e) { Log("Mobs: " + e.Message); }
            if (!m_mountInfo && m_frames > 200) MountInfo();
            if (!m_focusDone && m_frames > 30) GiveFocusBack();
            float now = Time.realtimeSinceStartup;
            var p = Player.m_localPlayer;

            if (p != null && m_prepped)
            {
                // Blick fest nach vorne auf den Keil, leicht nach unten
                s_lookYaw(p) = Quaternion.Euler(0f, m_yaw, 0f);
                s_lookPitch(p) = m_pitch;
                p.SetMoveDir(Vector3.zero);
                if (m_hasHover && Vector3.Distance(p.transform.position, m_hover) > 0.5f)
                {
                    var rb = p.GetComponent<Rigidbody>();
                    if (rb != null) { rb.position = m_hover; rb.velocity = Vector3.zero; }
                    p.transform.position = m_hover;
                }
                if (GameCamera.instance != null) s_camDist(GameCamera.instance) = F(Arg("-crowd_camdist", "6"));
                // Fuers Video: eigene Figur und HUD ausblenden
                if (Arg("-crowd_hideself", "0") == "1")
                {
                    var vis = p.GetVisual();
                    if (vis != null && vis.activeSelf) vis.SetActive(false);
                    if (Hud.instance != null) Hud.instance.m_userHidden = true;
                }
            }

            if ((m_st == St.BotSettle || m_st == St.CfgSettle) && now >= m_nextDbg) { m_nextDbg = now + 3f; DbgDormant(); }
            switch (m_st)
            {
                case St.WaitGame:
                    if (p != null && ZNet.instance != null && !ZNet.instance.IsServer() && ZNet.GetConnectionStatus() == ZNet.ConnectionStatus.Connected)
                    {
                        if (m_gameSince < 0f) m_gameSince = now;
                        if (now - m_gameSince > 6f)
                        {
                            p.SetGodMode(true);
                            p.SetGhostMode(true);
                            m_yaw = Mathf.Round(p.transform.rotation.eulerAngles.y / 15f) * 15f;
                            string fy = Arg("-crowd_yaw", "");
                            bool autoYaw = fy == "auto";
                            Vector3 basePos = p.transform.position;
                            if (fy == "best")
                            {
                                // guten Drehort suchen: offene Wiese, Boden bis ~200 m sichtbar, dahinter eine Kuppe
                                BestSpot(basePos, out basePos, out m_yaw);
                            }
                            else if (fy != "" && !autoYaw) m_yaw = F(fy);
                            // Wie auf einem Huegel: etwas ueber dem Boden schweben und schraeg nach unten schauen
                            float hgt = F(Arg("-crowd_height", "14"));
                            if (hgt > 0f)
                            {
                                s_debugFly(p) = true;
                                float fwdOff = F(Arg("-crowd_fwd", "0"));
                                m_hover = basePos + Quaternion.Euler(0f, m_yaw, 0f) * Vector3.forward * fwdOff + Vector3.up * hgt;
                                m_hasHover = true;
                                string pa = Arg("-crowd_pitch", "22");
                                m_pitch = pa == "auto" ? AutoPitch(m_hover) : F(pa);
                                Log("Kamera: Richtung " + m_yaw + ", Neigung " + m_pitch.ToString("0.0", CultureInfo.InvariantCulture));
                                try { if (EnvMan.instance != null && EnvMan.instance.m_dirLight != null) Log("Sonne: Lichtrichtung " + EnvMan.instance.m_dirLight.transform.forward + ", Tageszeit " + EnvMan.instance.GetDayFraction().ToString("0.00", CultureInfo.InvariantCulture)); } catch { }
                            }
                            m_prepped = true;
                            m_focusDone = false; m_frames = 0;
                            Log("Im Spiel als " + p.GetPlayerName() + " bei " + p.transform.position + ", Blickrichtung " + m_yaw);
                            // wie ein echter Spieler mit Mod: Massen-Optimierung von Anfang an (nicht erst beim Messen)
                            string early = Arg("-crowd_lod_early", "");
                            if (early != "" && CrowdLod.I != null) { CrowdLod.I.Apply(LodSettings.Single(early)); Log("Optimierung sofort an: " + early); }
                            if (Arg("-crowd_day", "1") == "1") Control("day");
                            string env = Arg("-crowd_env", "Clear");
                            if (env != "" && EnvMan.instance != null) EnvMan.instance.SetForceEnvironment(env);
                            string form = Arg("-crowd_formation", "front");
                            Control(autoYaw ? "formation " + form : "formation " + form + " " + m_yaw.ToString(CultureInfo.InvariantCulture));
                            AskBots(now);
                        }
                    }
                    break;
                case St.WaitBots:
                {
                    int target = m_counts[m_countIdx];
                    int have = CountNearPlayers();
                    bool ok = Mathf.Abs(have - target) <= Mathf.Max(3, target * 0.03f);
                    if (!ok) m_stableSince = -1f;
                    else if (m_stableSince < 0f) m_stableSince = now;
                    if ((ok && now - m_stableSince > 4f) || now - m_botsAsked > m_botTimeout)
                    {
                        Log("Bots da: " + have + " von " + target + " nach " + (now - m_botsAsked).ToString("0") + " s");
                        m_st = St.BotSettle;
                        m_until = now + m_botSettle;
                    }
                    break;
                }
                case St.BotSettle:
                    if (now >= m_until) { PlaceCamInCrowd(); BeginCfg(now); }
                    break;
                case St.CfgSettle:
                    if (now >= m_until) BeginMeasure(now);
                    break;
                case St.CfgMeasure:
                    if (m_noVsync) { QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1; }
                    Sample();
                    if (now >= m_until) EndMeasure(now);
                    break;
            }
        }

        // -crowd_cam mitte:<zurueck>:<hoehe>  -> Kamera mitten in die Menge (Schwerpunkt aller Spieler), knapp ueber dem Boden
        private float m_nextDbg;
        private void DbgDormant()
        {
            try
            {
                int k = 0;
                float now = Time.time;
                foreach (var st in CrowdLod.I.States)
                {
                    if (!st.Dormant || st.Crowd == null || st.Zdo == null) continue;
                    if ((k++ % 250) != 0) continue;
                    var c = st.Crowd;
                    Log("  dbg schlaf: draw " + st.DrawPos + " vorh " + c.Predict(now) + " rec " + c.Pos + " v " + c.Vel + " alt " + (now - c.Time).ToString("0.00")
                        + " zdo " + st.Zdo.GetPosition() + " tr " + st.P.transform.position);
                }
            }
            catch (Exception e) { Log("dbg: " + e.Message); }
        }

        private void DumpNearest()
        {
            try
            {
                var me = Player.m_localPlayer;
                var cam = Utils.GetMainCamera();
                if (me == null || cam == null) return;
                Vector3 cp = cam.transform.position;
                var l = new List<CrowdLod.PState>(CrowdLod.I.States);
                l.Sort((a, b) => (a.P.transform.position - cp).sqrMagnitude.CompareTo((b.P.transform.position - cp).sqrMagnitude));
                Log("  Kamera " + cp + ", Spieler " + me.transform.position);
                for (int i = 0; i < l.Count && i < 6; i++)
                {
                    var st = l[i];
                    var z = st.Zdo;
                    Log("    nah " + i + ": " + Vector3.Distance(st.P.transform.position, cp).ToString("0.0") + " m, pos " + st.P.transform.position
                        + (z != null ? " zdo " + z.GetPosition() : "") + (st.Crowd != null ? " crowd " + st.Crowd.Predict(Time.time) : "")
                        + " imp=" + st.ImpOn + " schlaf=" + st.Dormant + " tier=" + st.Tier + " sicht=" + (st.Body != null && st.Body.isVisible)
                        + " visAktiv=" + (st.Anim != null && st.Anim.gameObject.activeInHierarchy) + " draw=" + st.DrawPos);
                }
            }
            catch (Exception e) { Log("DumpNearest: " + e.Message); }
        }

        private readonly bool m_noVsync = Arg("-crowd_novsync", "1") == "1";

        private void PlaceCamInCrowd()
        {
            string c = Arg("-crowd_cam", "");
            if (!c.StartsWith("mitte")) return;
            var me = Player.m_localPlayer;
            if (me == null) return;
            var parts = c.Split(':');
            float back = parts.Length > 1 ? F(parts[1]) : 0f, hgt = parts.Length > 2 ? F(parts[2]) : 1.8f;
            Vector3 sum = Vector3.zero; int n = 0;
            var all = new List<Vector3>(CrowdLod.I.AllPositions());
            foreach (var ppos in all) { sum += ppos; n++; }
            if (n == 0) return;
            Vector3 fwd = Quaternion.Euler(0f, m_yaw, 0f) * Vector3.forward;
            // nicht der leere Schwerpunkt, sondern der Spieler, der ihm am naechsten steht (= mitten in der Kampflinie)
            Vector3 cen = sum / n, best = cen; float bd = float.MaxValue;
            foreach (var ppos in all)
            {
                float d = (ppos - cen).sqrMagnitude;
                if (d < bd) { bd = d; best = ppos; }
            }
            Vector3 t = best - fwd * back;
            float gy = ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(t) : t.y;
            t.y = gy + hgt;
            s_debugFly(me) = true;
            m_hover = t; m_hasHover = true;
            Log("Kamera mitten in die Menge: " + t + " (Schwerpunkt aus " + n + " Spielern)");
        }

        private int CountNearPlayers()
        {
            var me = Player.m_localPlayer;
            if (me == null) return 0;
            if (CrowdLod.I != null && CrowdLod.I.S.Any) return CrowdLod.I.CountNear(me.transform.position, 150f);
            int n = 0;
            foreach (var pl in Player.GetAllPlayers())
                if (pl != null && pl != me && Vector3.Distance(pl.transform.position, me.transform.position) < 150f) n++;
            return n;
        }

        private void AskBots(float now)
        {
            int target = m_counts[m_countIdx];
            Control("bots " + target);
            m_botsAsked = now;
            m_stableSince = -1f;
            m_st = St.WaitBots;
        }

        private bool March => Arg("-crowd_march", "0") == "1";
        private void StartMarch() => Control("formation " + Arg("-crowd_marchform", "march") + " " + m_yaw.ToString(CultureInfo.InvariantCulture));

        // Drehort fuer "Armee kommt ueber den Huegel": Wiese ohne Wasser, Boden von der Kamera aus bis ~200 m
        // sichtbar (kein Huegel direkt vor der Nase), dahinter eine Kuppe, hinter der die Armee startet (230-330 m)
        private float H(float x, float z) => WorldGenerator.instance.GetHeight(x, z);
        private const float CamHgt = 4f;

        private float SpotScore(Vector3 at, float yaw)
        {
            Vector3 d = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            Vector3 r = new Vector3(d.z, 0f, -d.x);
            float camH = H(at.x, at.z) + CamHgt + 1.6f;
            if (camH - CamHgt - 1.6f < 33f) return -999f;
            int vis = 0, n = 0, visFar = 0, nFar = 0;
            for (float dist = 40f; dist <= 300f; dist += 10f)
            {
                Vector3 q = at + d * dist;
                float th = H(q.x, q.z) + 1.0f;
                bool ok = true;
                for (float t = 10f; t < dist - 5f; t += 10f)
                {
                    Vector3 m = at + d * t;
                    float line = camH + (th - camH) * (t / dist);
                    if (H(m.x, m.z) > line - 0.3f) { ok = false; break; }
                }
                if (dist <= 200f) { n++; if (ok) vis++; } else { nFar++; if (ok) visFar++; }
            }
            float water = 0f;
            for (float dist = 0f; dist <= 330f; dist += 30f)
                for (float lat = -85f; lat <= 85f; lat += 34f)
                {
                    Vector3 q = at + d * dist + r * lat * Mathf.Clamp01((dist + 40f) / 200f);
                    if (H(q.x, q.z) < 31.5f) water += 1f;
                    var b = WorldGenerator.instance.GetBiome(q.x, q.z);
                    if (b != Heightmap.Biome.Meadows) water += 0.5f;
                }
            Vector3 c = at + d * 205f;
            float crest = H(c.x, c.z);
            return (float)vis / n * 30f + (1f - (float)visFar / Mathf.Max(1, nFar)) * 8f + Mathf.Clamp(crest - camH, -8f, 10f) * 0.6f - water * 3f;
        }

        private void BestSpot(Vector3 start, out Vector3 pos, out float yaw)
        {
            pos = start; yaw = m_yaw;
            if (WorldGenerator.instance == null) return;
            float best = float.MinValue;
            for (float dx = -500f; dx <= 500f; dx += 50f)
                for (float dz = -500f; dz <= 500f; dz += 50f)
                {
                    Vector3 at = start + new Vector3(dx, 0f, dz);
                    if (WorldGenerator.instance.GetBiome(at.x, at.z) != Heightmap.Biome.Meadows) continue;
                    for (int a = 0; a < 360; a += 20)
                    {
                        float sc = SpotScore(at, a) - new Vector2(dx, dz).magnitude * 0.004f;
                        if (sc > best) { best = sc; pos = at; yaw = a; }
                    }
                }
            pos.y = H(pos.x, pos.z);
            Log("Drehort: " + pos + ", Richtung " + yaw + ", Wertung " + best.ToString("0.0", CultureInfo.InvariantCulture));
            var p = Player.m_localPlayer;
            if (p != null) p.TeleportTo(pos + Vector3.up * 1f, Quaternion.Euler(0f, yaw, 0f), false);
        }

        // Neigung so, dass die Kuppe (~200 m) etwas ueber der Bildmitte liegt
        private float AutoPitch(Vector3 cam)
        {
            if (WorldGenerator.instance == null) return 6f;
            Vector3 q = cam + Quaternion.Euler(0f, m_yaw, 0f) * Vector3.forward * 200f;
            float target = H(q.x, q.z) + 2f;
            return Mathf.Clamp(Mathf.Atan2(cam.y + 1.6f - target, 200f) * Mathf.Rad2Deg + 4f, -10f, 20f);
        }

        // Fluessige Aufnahme: jedes Bild wird per AsyncGPUReadback geholt und im Hintergrund als JPG gespeichert,
        // im festen 30-fps-Raster (faellt ein Frame aus, wird das letzte Bild doppelt geschrieben, damit das Tempo stimmt)
        private int m_capPending;
        private IEnumerator SmoothCapture(string dir, float seconds, int fps)
        {
            int w = Screen.width, h = Screen.height;
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
            float start = Time.realtimeSinceStartup;
            int idx = 0, captured = 0;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return new WaitForEndOfFrame();
                int want = (int)((Time.realtimeSinceStartup - start) * fps);
                if (want < idx) continue;
                int first = idx, count = want - idx + 1;
                idx = want + 1;
                if (m_capPending > 24) continue;          // Platte/Encoder kommt nicht hinterher -> Bild auslassen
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
                            byte[] jpg = ImageConversion.EncodeArrayToJPG(data, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h, 0, 92);
                            for (int k = 0; k < count; k++) File.WriteAllBytes(Path.Combine(dir, "f" + (first + k).ToString("00000") + ".jpg"), jpg);
                        }
                        catch (Exception e) { CrowdPlugin.Log.LogWarning("Aufnahme: " + e.Message); }
                        System.Threading.Interlocked.Decrement(ref m_capPending);
                    });
                });
            }
            while (m_capPending > 0) yield return null;
            rt.Release();
            Log("Fluessige Aufnahme: " + idx + " Bilder (" + captured + " echte), " + w + "x" + h);
            {
                var tsb = new System.Text.StringBuilder("  nach Aufnahme: Schweif-Spruenge " + CrowdLod.TrailJumps + " (Anprobe " + CrowdLod.TrailJumpsProbe + ", eigene " + CrowdLod.TrailJumpsLocal + ", aktiv " + CrowdLod.TrailInstances + "), Lox-Sync aus " + CrowdMounts.SyncOff + ":");
                foreach (var kv in CrowdLod.TrailJumpRoots) tsb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
                Log(tsb.ToString());
            }
        }

        private void BeginCfg(float now)
        {
            string name = m_cfgs[m_cfgIdx];
            CrowdLod.I.Apply(LodSettings.Single(name));
            if (March) { StartMarch(); Log("Armee marschiert aus ~260 m heran"); }
            m_st = St.CfgSettle;
            m_until = now + m_cfgSettle;
        }

        private void BeginMeasure(float now)
        {
            try
            {
                if (EnvMan.instance != null && EnvMan.instance.m_dirLight != null && Camera.main != null)
                    Log("Sonne beim Messen: Licht " + EnvMan.instance.m_dirLight.transform.forward + ", Kamera schaut " + Camera.main.transform.forward + ", Tageszeit " + EnvMan.instance.GetDayFraction().ToString("0.00", CultureInfo.InvariantCulture));
            }
            catch { }
            m_frameMs.Clear(); m_gapMs.Clear(); m_cpuMs.Clear();
            m_allocSum = 0; m_lastMono = 0; m_gcStart = GC.CollectionCount(0);
            m_upd = m_fix = m_late = m_scene = m_net = m_crowd = 0;
            m_fixedSteps = m_animUpdates = m_visSum = m_remoteSum = m_samples = 0;
            Array.Clear(m_tierSum, 0, 4);
            m_recSum.Clear();
            ResetSw();
            PhaseTimer.Reset();
            m_netInStart = NetIn();
            m_rcStart = NetFixPatches.RemoteResetCloth;
            m_crStart = CrowdNetClient.Records; m_cbStart = CrowdNetClient.Bytes;
            m_measureStart = now;
            m_secStart = now; m_secFrames = 0; m_secMax = 0f; m_timeline.Clear();
            m_st = St.CfgMeasure;
            m_until = now + m_cfgMeasure;
        }

        private void ResetSw()
        {
            BenchPatches.SwUpdate.Reset(); BenchPatches.SwFixed.Reset(); BenchPatches.SwLate.Reset();
            BenchPatches.SwScene.Reset(); BenchPatches.SwNet.Reset(); CrowdLod.I.Sw.Reset();
            CrowdLod.I.SwImpPar.Reset(); ImpostorSystem.I.SwDraw.Reset(); ImpostorSystem.I.SwBake.Reset();
            Prof.Reset(); m_heavyStart = CrowdLod.I.HeavyRefreshes; m_swStart = CrowdLod.I.ImpSwitches; m_relStart = CrowdLod.I.Released;
            PhaseTimer.Slow.Clear(); PhaseTimer.CaptureSlow = true;
            BenchPatches.FixedSteps = 0;
        }

        private void Sample()
        {
            m_frameMs.Add(Time.unscaledDeltaTime * 1000f);
            // Zeitverlauf pro Sekunde (fuer den Marsch: wann kommen sie ins Bild, ruckelt es dabei?)
            m_secFrames++; m_secMax = Mathf.Max(m_secMax, Time.unscaledDeltaTime * 1000f);
            float tnow = Time.realtimeSinceStartup;
            if (tnow - m_secStart >= 1f)
            {
                float near = 9999f;
                foreach (var st in CrowdLod.I.States) { if (st.Dist < near) near = st.Dist; }
                var cl = CrowdLod.I;
                m_timeline.Add("t=" + (tnow - m_measureStart).ToString("0") + " fps=" + (m_secFrames / (tnow - m_secStart)).ToString("0") + " max=" + m_secMax.ToString("0")
                    + " spieler=" + cl.Remote + " objekte=" + cl.InstCount + " geister=" + cl.GhostCount + " imp=" + cl.ImpCount + " looks=" + cl.LooksBuilt + "/" + cl.LookAttempts + " to=" + cl.LookTimeouts + " zeichenbar=" + cl.GhostsDrawable + " hashes=" + cl.GhostHashes + " abgebaut=" + cl.Released + " naechster=" + near.ToString("0") + "m");
                m_secStart = tnow; m_secFrames = 0; m_secMax = 0f;
            }
            long used = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
            if (m_lastMono > 0 && used > m_lastMono) m_allocSum += used - m_lastMono;
            m_lastMono = used;
            m_gapMs.Add(FrameStartProbe.Gap * 1000f);
            m_cpuMs.Add(FrameStartProbe.Cpu * 1000f);
            var l = CrowdLod.I;
            m_visSum += l.Visible;
            m_remoteSum += l.Remote;
            for (int i = 0; i < 4; i++) m_tierSum[i] += l.TierCount[i];
            m_animUpdates += l.AnimUpdatesFrame;
            m_samples++;
            foreach (var kv in m_rec)
            {
                if (!kv.Value.Valid) continue;
                m_recSum.TryGetValue(kv.Key, out double v);
                m_recSum[kv.Key] = v + kv.Value.LastValue;
            }
        }

        private long m_netAcc;
        private long m_rcStart, m_crStart, m_cbStart, m_heavyStart, m_allocSum, m_lastMono;
        private float m_secStart, m_secMax; private int m_secFrames;
        private readonly List<string> m_timeline = new List<string>();
        private int m_gcStart;
        private long m_swStart, m_relStart;

        private long NetIn()
        {
            // ungefaehre empfangene Bytes ueber die Verbindungsqualitaet (KB/s * Zeit) aufsummieren
            return m_netAcc;
        }

        private float NetOutRate()
        {
            try
            {
                var peer = ZNet.instance != null ? ZNet.instance.GetServerPeer() : null;
                if (peer?.m_socket == null) return 0f;
                peer.m_socket.GetConnectionQuality(out _, out _, out _, out float outB, out _);
                return outB / 1024f;
            }
            catch { return 0f; }
        }

        private float NetInRate()
        {
            try
            {
                var peer = ZNet.instance != null ? ZNet.instance.GetServerPeer() : null;
                if (peer?.m_socket == null) return 0f;
                peer.m_socket.GetConnectionQuality(out _, out _, out _, out _, out float inB);
                return inB / 1024f;
            }
            catch { return 0f; }
        }

        private static float Pct(List<float> l, float q)
        {
            if (l.Count == 0) return 0f;
            var s = l.OrderBy(x => x).ToList();
            return s[Mathf.Clamp((int)(q * (s.Count - 1)), 0, s.Count - 1)];
        }

        private void EndMeasure(float now)
        {
            string name = m_cfgs[m_cfgIdx];
            int bots = m_counts[m_countIdx];
            float secs = now - m_measureStart;
            int n = Mathf.Max(1, m_frameMs.Count);
            float fps = m_frameMs.Count / Mathf.Max(0.001f, secs);
            double perF(System.Diagnostics.Stopwatch sw) => sw.Elapsed.TotalMilliseconds / n;
            double upd = perF(BenchPatches.SwUpdate), fix = perF(BenchPatches.SwFixed), late = perF(BenchPatches.SwLate);
            double scene = perF(BenchPatches.SwScene), net = perF(BenchPatches.SwNet), crowd = perF(CrowdLod.I.Sw);
            float fixedPerFrame = BenchPatches.FixedSteps / (float)n;
            int sm = Mathf.Max(1, m_samples);
            var rec = m_recSum.ToDictionary(kv => kv.Key, kv => kv.Value / sm);
            double R(string k) => rec.TryGetValue(k, out var v) ? v : -1;
            float netIn = NetInRate();

            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("{\"run\":\"").Append(m_runId).Append("\",\"bots\":").Append(bots).Append(",\"cfg\":\"").Append(name).Append('"');
            void Add(string k, double v) => sb.Append(",\"").Append(k).Append("\":").Append(v.ToString("0.###", inv));
            Add("secs", secs); Add("frames", m_frameMs.Count); Add("fps", fps);
            Add("frame_p50", Pct(m_frameMs, 0.5f)); Add("frame_p95", Pct(m_frameMs, 0.95f)); Add("frame_p99", Pct(m_frameMs, 0.99f));
            Add("gap_p50", Pct(m_gapMs, 0.5f)); Add("cpu_p50", Pct(m_cpuMs, 0.5f));
            Add("upd_ms", upd); Add("fixed_ms", fix); Add("late_ms", late); Add("scene_ms", scene); Add("net_ms", net); Add("crowd_ms", crowd);
            Add("fixed_steps", fixedPerFrame);
            Add("remote", m_remoteSum / (double)sm); Add("visible", m_visSum / (double)sm);
            for (int i = 0; i < 4; i++) Add("tier" + i, m_tierSum[i] / (double)sm);
            Add("anim_updates_frame", m_animUpdates / (double)sm);
            Add("net_in_kbs", netIn);
            Add("net_out_kbs", NetOutRate());
            Add("resetcloth_per_s", (NetFixPatches.RemoteResetCloth - m_rcStart) / Math.Max(0.001, secs));
            Add("crowd_active", CrowdNetClient.Active ? 1 : 0);
            Add("crowd_rec_s", (CrowdNetClient.Records - m_crStart) / Math.Max(0.001, secs));
            Add("crowd_kbs", (CrowdNetClient.Bytes - m_cbStart) / Math.Max(0.001, secs) / 1024.0);
            Add("imp_drawn", ImpostorSystem.I.DrawnPlayers);
            Add("imp_drawcalls", ImpostorSystem.I.DrawCalls);
            Add("imp_parts_ready", ImpostorSystem.I.PartsReady);
            Add("imp_ms_par", CrowdLod.I.SwImpPar.Elapsed.TotalMilliseconds / n);
            Add("imp_ms_submit", ImpostorSystem.I.SwDraw.Elapsed.TotalMilliseconds / n);
            Add("imp_ms_bake", ImpostorSystem.I.SwBake.Elapsed.TotalMilliseconds / n);
            for (int pi = 0; pi < Prof.Names.Length; pi++) { Add("prof_" + Prof.Names[pi] + "_avg", Prof.AvgMs(pi)); Add("prof_" + Prof.Names[pi] + "_max", Prof.MaxMs(pi)); }
            Add("heavy_refresh_s", (CrowdLod.I.HeavyRefreshes - m_heavyStart) / Math.Max(0.001, secs));
            Add("imp_switch_s", (CrowdLod.I.ImpSwitches - m_swStart) / Math.Max(0.001, secs));
            Add("released_s", (CrowdLod.I.Released - m_relStart) / Math.Max(0.001, secs));
            Add("frame_max", m_frameMs.Count > 0 ? m_frameMs.Max() : 0);
            Add("frames_over_25", m_frameMs.Count(x => x > 25f));
            Add("frames_over_33", m_frameMs.Count(x => x > 33.4f));
            Add("alloc_kb_frame", m_allocSum / 1024.0 / n);
            Add("ghosts", CrowdLod.I.GhostCount); Add("instances", CrowdLod.I.InstCount); Add("looks_built", CrowdLod.I.LooksBuilt); Add("released", CrowdLod.I.Released);
            Add("up_sent", CrowdNetClient.UpSent); Add("full_held", CrowdNetClient.FullHeld); Add("up_ok", CrowdNetClient.UpOk ? 1 : 0);
            Add("gc_count", GC.CollectionCount(0) - m_gcStart);
            foreach (var kv in rec) Add("rec_" + kv.Key.Replace(' ', '_'), kv.Value);
            var top = PhaseTimer.Top(n, 40);
            sb.Append(",\"phases\":{");
            for (int i = 0; i < top.Count; i++)
                sb.Append(i > 0 ? "," : "").Append('"').Append(top[i].Key).Append("\":").Append(top[i].Value.ToString("0.###", inv));
            sb.Append('}');
            sb.Append('}');
            Log("  Phasen: " + string.Join(", ", top.GetRange(0, Math.Min(30, top.Count)).Select(kv => kv.Key + " " + kv.Value.ToString("0.0", inv))));
            PhaseTimer.CaptureSlow = false;
            DumpNearest();
            if (m_timeline.Count > 0 && (March || Arg("-crowd_timeline", "0") == "1")) foreach (var tl in m_timeline) Log("  " + tl);
            Log("  Langsame Frames: " + PhaseTimer.Slow.Count + (PhaseTimer.Slow.Count >= 40 ? "+" : ""));
            foreach (var sl in PhaseTimer.Slow) Log("    " + sl);
            m_out.WriteLine(sb.ToString());

            string ms(double v) => v.ToString("0.0", inv);
            m_summary.AppendLine("| " + bots + " | " + name + " | " + (m_remoteSum / sm) + " | " + (m_visSum / sm) + " | " + fps.ToString("0.0", inv)
                + " | " + ms(Pct(m_frameMs, 0.5f)) + " / " + ms(Pct(m_frameMs, 0.95f))
                + " | " + ms(upd) + " / " + ms(fix) + " / " + ms(late)
                + " | " + fixedPerFrame.ToString("0.0", inv)
                + " | " + ms(Pct(m_gapMs, 0.5f))
                + " | " + (R("Draw Calls Count") < 0 ? "-" : R("Draw Calls Count").ToString("0", inv))
                + " | " + (R("Batches Count") < 0 ? "-" : R("Batches Count").ToString("0", inv))
                + " | " + (R("Shadow Casters Count") < 0 ? "-" : R("Shadow Casters Count").ToString("0", inv))
                + " | " + netIn.ToString("0", inv) + " |");
            File.WriteAllText(Path.Combine(m_outDir, "crowd_" + m_runId + "_summary.md"), m_summary.ToString());
            Log(bots + " Bots, " + name + ": " + fps.ToString("0.0", inv) + " FPS, sichtbar " + (m_visSum / sm) + ", Skripte " + ms(upd + fix + late));
            Log("  Starrteile mit flachen Normalen " + ImpostorSystem.RigidFlat + ", nicht lesbar " + ImpostorSystem.RigidNotReadable + ", Reittiere " + CrowdMounts.Count + " (Sync aus " + CrowdMounts.SyncOff + ", Schweife aus " + CrowdMounts.TrailsOff + "), Schweif-Spruenge geleert " + CrowdLod.TrailJumps + " (Anprobe " + CrowdLod.TrailJumpsProbe + ", eigene " + CrowdLod.TrailJumpsLocal + ", Schweife aktiv " + CrowdLod.TrailInstances + ")");
            {
                var tsb = new System.Text.StringBuilder("  Schweif-Spruenge nach Objekt:");
                foreach (var kv in CrowdLod.TrailJumpRoots) tsb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
                Log(tsb.ToString());
            }

            // Bild zum Nachpruefen (erst aufnehmen, dann im naechsten Frame weiterschalten)
            if (name == "vanilla" || name.StartsWith("lod") || name == "hidden")
            {
                string png = Path.Combine(m_outDir, "crowd_" + m_runId + "_" + bots + "_" + name + ".png");
                ScreenCapture.CaptureScreenshot(png);
            }
            m_st = St.Done;
            string vid = Arg("-crowd_video", "");
            if (vid == name) StartCoroutine(Video(bots, name));
            else StartCoroutine(NextAfterFrame());
        }

        // Kurze Bildfolge zum Anschauen der Bewegung (wird danach zu einem kleinen Video zusammengesetzt)
        private IEnumerator Video(int bots, string name)
        {
            int n = int.Parse(Arg("-crowd_video_frames", "60"));
            string dir = Path.Combine(m_outDir, "video_" + m_runId + "_" + bots + "_" + name);
            Directory.CreateDirectory(dir);
            if (March && Arg("-crowd_video_smooth", "0") == "1")
            {
                StartMarch();
                yield return new WaitForSecondsRealtime(F(Arg("-crowd_video_delay", "3")));
                yield return SmoothCapture(dir, F(Arg("-crowd_video_secs", "40")), 30);
            }
            else if (March)
            {
                // Marsch noch einmal von vorn, diesmal fuers Video (JPG, 10 Bilder/s, damit es nicht zu gross wird)
                StartMarch();
                yield return new WaitForSecondsRealtime(float.Parse(Arg("-crowd_video_delay", "12"), CultureInfo.InvariantCulture));
                for (int i = 0; i < n; i++)
                {
                    yield return new WaitForEndOfFrame();
                    var tex = ScreenCapture.CaptureScreenshotAsTexture();
                    byte[] jpg = tex.EncodeToJPG(85);
                    Destroy(tex);
                    string fn = Path.Combine(dir, "f" + i.ToString("0000") + ".jpg");
                    System.Threading.ThreadPool.QueueUserWorkItem(_ => File.WriteAllBytes(fn, jpg));
                    yield return new WaitForSecondsRealtime(0.1f);
                }
            }
            else
            for (int i = 0; i < n; i++)
            {
                ScreenCapture.CaptureScreenshot(Path.Combine(dir, "f" + i.ToString("000") + ".png"));
                yield return new WaitForSecondsRealtime(1f / 15f);
            }
            Log("Video-Bilder: " + dir);
            yield return NextAfterFrame();
        }

        private IEnumerator NextAfterFrame()
        {
            yield return null;
            yield return null;
            float now = Time.realtimeSinceStartup;
            m_cfgIdx++;
            if (m_cfgIdx < m_cfgs.Length)
            {
                BeginCfg(now);
                yield break;
            }
            m_cfgIdx = 0;
            m_countIdx++;
            CrowdLod.I.Apply(LodSettings.Off());
            if (m_countIdx < m_counts.Length)
            {
                AskBots(now);
                yield break;
            }
            Log("Messlauf fertig");
            m_st = St.Done;
            Control("formation ring");
            Control("bots " + Arg("-crowd_endbots", "300"));
            File.WriteAllText(Path.Combine(m_outDir, "crowd_" + m_runId + "_done.txt"), "fertig");
            if (m_quit) StartCoroutine(QuitSoon());
        }

        private IEnumerator QuitSoon()
        {
            yield return new WaitForSecondsRealtime(3f);
            Application.Quit();
        }

        // Fenster nicht im Vordergrund lassen: Fokus zurueck an das vorherige Fenster
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();

        private void GiveFocusBack()
        {
            m_focusDone = true;
            try
            {
                string h = Arg("-crowd_focus", "");
                IntPtr me = GetActiveWindow();
                if (me != IntPtr.Zero) SetWindowPos(me, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM, NOSIZE|NOMOVE|NOACTIVATE
                if (long.TryParse(h, out long v) && v != 0) SetForegroundWindow(new IntPtr(v));
                Log("Fenster nach hinten, Fokus zurueck an " + h);
            }
            catch (Exception e) { Log("Fokus: " + e.Message); }
        }
    }
}
