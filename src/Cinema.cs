using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Kinomodus fuer Admins (F6 oder /cinema): beim Event zuschauen wie bei einer Uebertragung.
    //  1 = freie Kamera (Valheims eigene Flug-Kamera, weich), 2 = Spieler verfolgen, 3 = Auto-Regie (springt zu den Hotspots)
    //  Pfeil links/rechts: anderer Spieler / Hotspot, Pfeil hoch/runter: zum naechsten Hotspot springen, P: Liste an/aus,
    //  Mausrad: Abstand. Eigene Figur schwebt unsichtbar hoch ueber der Kamera (Flugmodus, unverwundbar, Monster ignorieren
    //  sie), damit die Gegend um die Kamera geladen wird und einen niemand sieht. HUD ist aus.
    //  Der Server schickt alle 2 s die Positionen aller Spieler + Hotspots (viele Spieler / viele Treffer).
    public class Cinema : MonoBehaviour
    {
        public static bool Active;
        public static int Mode = 1;                  // 1 frei, 2 verfolgen, 3 Auto-Regie
        public static Vector3 CamPos;
        public static Quaternion CamRot = Quaternion.identity;
        public static bool OwnCam => Active && Mode != 1;

        public struct PInfo { public long Uid; public string Name; public Vector3 Pos; }
        public struct Spot { public Vector3 Pos; public int Players; public float Hits; }
        public static readonly List<PInfo> Players = new List<PInfo>();
        public static readonly List<Spot> Spots = new List<Spot>();
        public static float FeedAt = -100f;
        public static int Feeds;

        private static long s_target; private static string s_targetName = "";
        private static int s_spot;
        private static float s_dist = 9f, s_yaw, s_pitch = 18f;
        private static Vector3 s_vel;
        private static bool s_panel = true;
        private static Vector3 s_bodyHome; private static bool s_hadGod, s_hadGhost, s_hadFly, s_hadHud, s_hadClean;
        private static float s_fade, s_fadeTarget, s_loadUntil;
        private static Vector3 s_pendingJump; private static bool s_jumpPending;
        private static float s_nextShot, s_orbitA;
        private static Vector3 s_orbitC;
        private static readonly System.Random s_rnd = new System.Random();

        public static void Toggle()
        {
            if (Active) { Off(); return; }
            if (!EventCfg.Admin) { EventNet.Say("cinema mode is only for admins (adminlist.txt on the server)"); return; }
            var p = Player.m_localPlayer;
            if (p == null || GameCamera.instance == null) return;
            Active = true;
            s_bodyHome = ((Component)p).transform.position;
            s_hadGod = p.InGodMode(); s_hadGhost = p.InGhostMode(); s_hadFly = p.IsDebugFlying();
            p.SetGodMode(true); p.SetGhostMode(true);
            if (!p.IsDebugFlying()) p.ToggleDebugFly();
            try { s_hadHud = Hud.instance != null && Hud.instance.m_userHidden; if (Hud.instance != null) Hud.instance.m_userHidden = true; } catch { }
            s_hadClean = CrowdDirector.Clean; CrowdDirector.Clean = true;
            var cam = GameCamera.instance.transform;
            CamPos = cam.position; CamRot = cam.rotation;
            SetMode(1);
            EventNet.Send("RustyCinema", true);
            CrowdPlugin.Log.LogInfo("Kinomodus an");
            EventNet.Say("cinema: 1 free  2 follow  3 auto director  arrows switch  P list  " + CrowdPlugin.CfgCinemaKey.Value + " exit");
        }

        public static void ForceOff() { if (Active) Off(); }

        private static void Off()
        {
            Active = false;
            if (GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
            var p = Player.m_localPlayer;
            if (p != null)
            {
                // zurueck zum Ausgangspunkt: weit weg mit Ladebildschirm (wie ein Portal), sonst direkt
                bool far = (((Component)p).transform.position - s_bodyHome).sqrMagnitude > 300f * 300f;
                if (far) p.TeleportTo(s_bodyHome, ((Component)p).transform.rotation, true);
                else MoveBody(p, s_bodyHome);
                p.SetGodMode(s_hadGod); p.SetGhostMode(s_hadGhost);
                if (p.IsDebugFlying() != s_hadFly) p.ToggleDebugFly();
            }
            try { if (Hud.instance != null) Hud.instance.m_userHidden = s_hadHud; } catch { }
            CrowdDirector.Clean = s_hadClean;
            s_fade = 0f; s_fadeTarget = 0f;
            EventNet.Send("RustyCinema", false);
            CrowdPlugin.Log.LogInfo("Kinomodus aus");
        }

        private static void SetMode(int m)
        {
            Mode = m;
            bool ff = GameCamera.InFreeFly();
            if (m == 1 && !ff) { GameCamera.instance.ToggleFreeFly(); GameCamera.instance.SetFreeFlySmoothness(0.45f); }
            if (m != 1 && ff) GameCamera.instance.ToggleFreeFly();
            if (m == 2 && s_target == 0) NextTarget(1);
            if (m == 3) s_nextShot = 0f;
            var t = GameCamera.instance.transform; CamPos = t.position; CamRot = t.rotation;
        }

        public static void FollowName(string name)
        {
            foreach (var p in Players) if (p.Name != null && p.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) { s_target = p.Uid; s_targetName = p.Name; if (!Active) Toggle(); SetMode(2); Jump(p.Pos); return; }
            EventNet.Say("no player '" + name + "' (cinema list updates every 2 s)");
        }

        public static void OnFeed(ZPackage pkg)
        {
            try
            {
                int n = pkg.ReadInt();
                var pl = pkg.ReadPackage();
                Players.Clear();
                for (int i = 0; i < n; i++) Players.Add(new PInfo { Uid = pl.ReadLong(), Name = pl.ReadString(), Pos = pl.ReadVector3() });
                int hn = pkg.ReadInt();
                var hs = pkg.ReadPackage();
                Spots.Clear();
                for (int i = 0; i < hn; i++) Spots.Add(new Spot { Pos = hs.ReadVector3(), Players = hs.ReadInt(), Hits = hs.ReadSingle() });
                FeedAt = Time.unscaledTime; Feeds++;
                if (Feeds == 1 || Feeds % 30 == 0) CrowdPlugin.Log.LogInfo("Kinomodus: " + n + " Spieler, " + hn + " Hotspots" + (hn > 0 ? " (bester: " + Spots[0].Players + " Spieler, Treffer " + Spots[0].Hits.ToString("0") + ")" : ""));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Kino-Daten: " + e.Message); }
        }

        private static bool TargetPos(out Vector3 pos)
        {
            pos = Vector3.zero;
            if (s_target == 0) return false;
            // geladene Figur (genau) oder Server-Position (alle 2 s)
            foreach (var p in Player.GetAllPlayers())
            {
                if (p == null || (object)p == Player.m_localPlayer) continue;
                var nv = p.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid() && nv.GetZDO().GetOwner() == s_target) { pos = ((Component)p).transform.position; return true; }
            }
            foreach (var p in Players) if (p.Uid == s_target) { pos = p.Pos; return true; }
            return false;
        }

        private static void NextTarget(int dir)
        {
            if (Players.Count == 0) { EventNet.Say("no player list yet"); return; }
            // sortiert nach Abstand zur Kamera, dann weiterschalten
            var list = new List<PInfo>(Players);
            var me = Player.m_localPlayer;
            long myUid = ZDOMan.GetSessionID();
            list.RemoveAll(x => x.Uid == myUid);
            if (list.Count == 0) return;
            list.Sort((a, b) => (a.Pos - CamPos).sqrMagnitude.CompareTo((b.Pos - CamPos).sqrMagnitude));
            int idx = list.FindIndex(x => x.Uid == s_target);
            idx = idx < 0 ? 0 : (idx + dir + list.Count) % list.Count;
            s_target = list[idx].Uid; s_targetName = list[idx].Name;
            if ((list[idx].Pos - CamPos).sqrMagnitude > 150f * 150f) Jump(list[idx].Pos);
        }

        private static void NextSpot(int dir, bool jump)
        {
            if (Spots.Count == 0) { EventNet.Say("no hotspots yet"); return; }
            s_spot = (s_spot + dir + Spots.Count) % Spots.Count;
            if (jump) Jump(Spots[s_spot].Pos);
        }

        // weit weg: kurz schwarz, Kamera + Figur hin, warten bis die Gegend geladen ist
        private static void Jump(Vector3 to)
        {
            s_pendingJump = to; s_jumpPending = true; s_fadeTarget = 1f;
        }

        private static float Ground(Vector3 p)
        {
            try { return ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(p) : p.y; } catch { return p.y; }
        }

        private static void MoveBody(Player p, Vector3 to)
        {
            ((Component)p).transform.position = to;
            var rb = p.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = to; rb.linearVelocity = Vector3.zero; }
        }

        private void Update()
        {
            if (Input.GetKeyDown(CrowdPlugin.CfgCinemaKey.Value) && !TypingNow()) Toggle();
            if (!Active) return;
            var p = Player.m_localPlayer;
            if (p == null || GameCamera.instance == null) { Active = false; return; }
            if (!TypingNow())
            {
                if (Input.GetKeyDown(KeyCode.Alpha1)) SetMode(1);
                if (Input.GetKeyDown(KeyCode.Alpha2)) SetMode(2);
                if (Input.GetKeyDown(KeyCode.Alpha3)) SetMode(3);
                if (Input.GetKeyDown(KeyCode.RightArrow)) { if (Mode == 3) { NextSpot(1, true); s_nextShot = Time.unscaledTime + 25f; } else NextTarget(1); }
                if (Input.GetKeyDown(KeyCode.LeftArrow)) { if (Mode == 3) { NextSpot(-1, true); s_nextShot = Time.unscaledTime + 25f; } else NextTarget(-1); }
                if (Input.GetKeyDown(KeyCode.UpArrow)) NextSpot(1, true);
                if (Input.GetKeyDown(KeyCode.DownArrow)) NextSpot(-1, true);
                if (Input.GetKeyDown(KeyCode.P)) s_panel = !s_panel;
                float wheel = ZInput.GetMouseScrollWheel();
                if (Mode != 1 && Mathf.Abs(wheel) > 0.01f) s_dist = Mathf.Clamp(s_dist * (wheel > 0 ? 0.88f : 1.14f), 3f, 120f);
            }
            float dt = Time.unscaledDeltaTime;
            s_fade = Mathf.MoveTowards(s_fade, s_fadeTarget, dt * 3f);
            if (s_jumpPending && s_fade >= 0.99f)
            {
                s_jumpPending = false;
                Vector3 to = s_pendingJump;
                float g = Ground(to);
                CamPos = new Vector3(to.x - 25f, g + 18f, to.z - 25f);
                CamRot = Quaternion.LookRotation(new Vector3(to.x, g + 2f, to.z) - CamPos);
                if (GameCamera.InFreeFly()) { GameCamera.instance.transform.position = CamPos; GameCamera.instance.transform.rotation = CamRot; }
                s_orbitC = new Vector3(to.x, g, to.z);
                s_loadUntil = Time.unscaledTime + 4f;
            }
            if (!s_jumpPending && s_fadeTarget > 0f && s_fade >= 0.99f)
            {
                bool ready = false;
                try { ready = ZNetScene.instance != null && ZNetScene.instance.IsAreaReady(CamPos); } catch { ready = true; }
                if (ready || Time.unscaledTime > s_loadUntil) s_fadeTarget = 0f;
            }
            if (Mode == 3) AutoDirector();
        }

        private static bool TypingNow()
        {
            try { return (Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible(); } catch { return false; }
        }

        // Auto-Regie: alle ~22 s ein neuer Hotspot (abwechselnd die groessten, Kaempfe bevorzugt), Kreisfahrt oder Spieler verfolgen
        private static int s_autoRound;
        private static void AutoDirector()
        {
            float now = Time.unscaledTime;
            if (now < s_nextShot || s_jumpPending || s_fade > 0.01f) return;
            s_nextShot = now + 22f;
            if (Spots.Count == 0) { if (Players.Count > 0) { var pi = Players[s_rnd.Next(Players.Count)]; s_target = pi.Uid; s_targetName = pi.Name; Jump(pi.Pos); } return; }
            // Kaempfe zuerst, sonst reihum durch die Top 4
            int best = -1; float bestHits = 4f;
            for (int i = 0; i < Spots.Count; i++) if (Spots[i].Hits > bestHits) { bestHits = Spots[i].Hits; best = i; }
            s_spot = best >= 0 && s_autoRound % 2 == 0 ? best : (s_autoRound / 2) % Mathf.Min(4, Spots.Count);
            s_autoRound++;
            var sp = Spots[s_spot];
            // halb Kreisfahrt um den Hotspot, halb einen Spieler dort verfolgen
            s_target = 0;
            if (s_rnd.Next(2) == 0)
            {
                PInfo pick = default; float bd = 40f * 40f; bool found = false;
                foreach (var pi in Players) { float d = (pi.Pos - sp.Pos).sqrMagnitude; if (d < bd && s_rnd.Next(3) == 0) { pick = pi; found = true; bd = d; } }
                if (found) { s_target = pick.Uid; s_targetName = pick.Name; }
            }
            s_orbitA = (float)(s_rnd.NextDouble() * 360.0);
            s_dist = s_target != 0 ? 7f + (float)s_rnd.NextDouble() * 6f : 28f + (float)s_rnd.NextDouble() * 20f;
            if ((sp.Pos - CamPos).sqrMagnitude > 120f * 120f) Jump(sp.Pos);
            else s_orbitC = new Vector3(sp.Pos.x, Ground(sp.Pos), sp.Pos.z);
        }

        // Kamera fuer Modus 2 und 3 (von GameCamera.UpdateCamera aus)
        public static void UpdateOwnCamera(GameCamera gc, float dt)
        {
            Vector3 focus = s_orbitC;
            bool haveTarget = false;
            if (s_target != 0 && TargetPos(out var tp)) { focus = tp; haveTarget = true; }
            if (Mode == 2 || (Mode == 3 && haveTarget))
            {
                if (Mode == 2)
                {
                    Vector2 md = ZInput.GetMouseDelta();
                    s_yaw += md.x * 0.12f; s_pitch = Mathf.Clamp(s_pitch - md.y * 0.12f, -10f, 75f);
                }
                else s_yaw += dt * 6f;
                Vector3 f = focus + Vector3.up * 1.6f;
                var rot = Quaternion.Euler(s_pitch, s_yaw, 0f);
                Vector3 want = f - rot * Vector3.forward * s_dist;
                float g = Ground(want); if (want.y < g + 1.2f) want.y = g + 1.2f;
                CamPos = Vector3.SmoothDamp(CamPos, want, ref s_vel, 0.35f, 999f, dt);
                CamRot = Quaternion.Slerp(CamRot, Quaternion.LookRotation(f - CamPos), 1f - Mathf.Exp(-dt * 6f));
            }
            else
            {
                // Kreisfahrt um den Hotspot
                s_orbitA += dt * 5f;
                float r = s_dist, h = 12f + s_dist * 0.35f;
                Vector3 want = s_orbitC + Quaternion.Euler(0f, s_orbitA, 0f) * new Vector3(0f, 0f, -r);
                float g = Ground(want); want.y = Mathf.Max(g, s_orbitC.y) + h;
                CamPos = Vector3.SmoothDamp(CamPos, want, ref s_vel, 0.8f, 999f, dt);
                CamRot = Quaternion.Slerp(CamRot, Quaternion.LookRotation(s_orbitC + Vector3.up * 2f - CamPos), 1f - Mathf.Exp(-dt * 3f));
            }
            gc.transform.position = CamPos;
            gc.transform.rotation = CamRot;
        }

        // Figur schwebt ueber der Kamera (laedt die Gegend, sieht keiner)
        private void LateUpdate()
        {
            if (!Active) return;
            var p = Player.m_localPlayer;
            if (p == null || GameCamera.instance == null) return;
            Vector3 c = GameCamera.instance.transform.position;
            if (Mode == 1) CamPos = c;
            float g = Ground(c);
            var body = new Vector3(c.x, Mathf.Max(g + 150f, c.y + 40f), c.z);
            MoveBody(p, body);
        }

        private GUIStyle m_style; private Texture2D m_black;
        private void OnGUI()
        {
            if (!Active) return;
            if (s_fade > 0.001f)
            {
                if (m_black == null) { m_black = new Texture2D(1, 1); m_black.SetPixel(0, 0, Color.black); m_black.Apply(); }
                var old = GUI.color; GUI.color = new Color(1f, 1f, 1f, s_fade);
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), m_black);
                GUI.color = old;
            }
            if (!s_panel) return;
            if (m_style == null) { m_style = new GUIStyle(GUI.skin.label) { fontSize = 14 }; m_style.normal.textColor = new Color(1f, 1f, 1f, 0.85f); }
            string mode = Mode == 1 ? "free camera" : Mode == 2 ? "follow " + s_targetName : "auto director" + (s_target != 0 ? " - " + s_targetName : "");
            var lines = new List<string> { "CINEMA  " + mode + "   (1 free, 2 follow, 3 auto, arrows switch, wheel distance, P hide, " + CrowdPlugin.CfgCinemaKey.Value + " exit)" };
            lines.Add("players " + Players.Count + (Time.unscaledTime - FeedAt > 6f ? "  (no data from server)" : ""));
            for (int i = 0; i < Spots.Count && i < 6; i++)
                lines.Add((i == s_spot ? "> " : "  ") + "hotspot " + (i + 1) + ": " + Spots[i].Players + " players" + (Spots[i].Hits >= 3f ? ", fight (" + Spots[i].Hits.ToString("0") + " hits)" : "") + ", " + (Spots[i].Pos - CamPos).magnitude.ToString("0") + " m");
            for (int i = 0; i < lines.Count; i++) GUI.Label(new Rect(14, 10 + i * 18, 900, 20), lines[i], m_style);
        }
    }

    public static class CinemaPatches
    {
        [HarmonyPatch(typeof(GameCamera), "UpdateCamera"), HarmonyPrefix]
        private static bool Cam(GameCamera __instance, float dt)
        {
            if (!Cinema.OwnCam) return true;
            try { Cinema.UpdateOwnCamera(__instance, dt); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Kinomodus-Kamera: " + e.Message); }
            return false;
        }

        // Zuhoeren an der Kamera (sonst hoert man von der schwebenden Figur aus nichts)
        private static readonly AccessTools.FieldRef<GameCamera, AudioListener> s_listener = AccessTools.FieldRefAccess<GameCamera, AudioListener>("m_listner");
        [HarmonyPatch(typeof(GameCamera), "UpdateListner"), HarmonyPrefix]
        private static bool Listener(GameCamera __instance)
        {
            if (!Cinema.Active) return true;
            try { ((Component)s_listener(__instance)).transform.localPosition = Vector3.zero; } catch { }
            return false;
        }

        // Figur nimmt im Kinomodus keine Eingaben (Tasten 1-3, Pfeile, WASD gehen an die Kamera)
        [HarmonyPatch(typeof(PlayerController), "TakeInput"), HarmonyPostfix]
        private static void Input1(ref bool __result) { if (Cinema.Active) __result = false; }

        [HarmonyPatch(typeof(Player), "TakeInput"), HarmonyPostfix]
        private static void Input2(ref bool __result) { if (Cinema.Active) __result = false; }
    }
}
