using System;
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
        public static bool Clean;           // keine eigenen Einblendungen (Testpanel, LOD-Zeile)
        public static Vector3 CamPos;
        public static Quaternion CamRot = Quaternion.identity;
        public static float CamFov = 60f;

        private string m_cmdFile, m_outDir, m_control;
        private readonly Queue<string> m_q = new Queue<string>();
        private bool m_busy, m_hideHud;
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
        }

        private void Hide()
        {
            var p = Player.m_localPlayer;
            if (p != null)
            {
                var vis = p.GetVisual();
                if (vis != null && vis.activeSelf) vis.SetActive(false);
                p.SetGhostMode(true);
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
                        m_hideHud = t.Length > 1 && t[1] == "0";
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
                    default: Log("unbekannt: " + t[0]); break;
                }
            }
            catch (Exception e) { Log("Fehler bei '" + line + "': " + e.Message); job = null; }
            if (job != null) yield return StartCoroutine(job);
            m_busy = false;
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
            var path = MakePath(t, 3);
            if (path == null) { Log("unbekannte Fahrt " + t[3]); yield break; }
            // unsichtbare Figur unter die Mitte der Fahrt stellen: Gebiet, Schiffe und Kreaturen werden um die Figur geladen
            path(0.5f, 0f);
            var me = Player.m_localPlayer;
            Vector3 mid = CamPos;
            if (me != null && new Vector2(me.transform.position.x - mid.x, me.transform.position.z - mid.z).magnitude > 60f)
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
            CamActive = true;
            // kurz einschwingen lassen (Sichtweite, LOD)
            for (int k = 0; k < 20; k++) { path(0f, Time.unscaledDeltaTime); yield return null; }
            string dir = Path.Combine(m_outDir, name);
            if (rec)
            {
                if (Directory.Exists(dir)) foreach (var f in Directory.GetFiles(dir, "*.jpg")) File.Delete(f);
                Directory.CreateDirectory(dir);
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
            while (m_capPending > 0) yield return null;
            if (rt != null) rt.Release();
            float total = Time.realtimeSinceStartup - start;
            string info = string.Format(CultureInfo.InvariantCulture, "{0} Bilder ({1} echte), {2}x{3}, Spiel-FPS {4:0.0}, laengstes Bild {5:0} ms, Spieler in der Naehe {6}",
                idx, captured, w, h, frames / Mathf.Max(0.01f, total), worst * 1000f, Player.GetAllPlayers().Count);
            Log("Aufnahme " + name + ": " + info);
            if (rec) File.WriteAllText(Path.Combine(m_outDir, name + ".done"), info + "\n" + DateTime.Now.ToString("HH:mm:ss"));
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
