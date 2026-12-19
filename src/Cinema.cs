using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Kinomodus / Regiepult fuer Admins (F6 oder /cinema): beim Event zuschauen und filmen wie bei einer Uebertragung.
    // 16.12. neu als Regiepult (Test 9.12.: Gruppen schwer zu finden, Spieler-Durchschalten dauerte ewig):
    //  TAB Karte (alle Spieler, Gruppen, Modus-Zonen - klicken = hin)   1-9 Gruppe (stabile Nummern, nochmal druecken = andere Einstellung)
    //  <- -> Spieler in der Gruppe   F folgen   O Kreisfahrt   V Reveal (ganz nah -> weit hoch)   B Drohne   C freie Kamera
    //  G Auto-Regie   N Namen suchen   R Raids   H sauberes Bild (alles aus)   P Liste   Mausrad Abstand   F6 aus
    // Eigene Figur schwebt unsichtbar hoch ueber der Kamera (laedt die Gegend). Der Server schickt jede Sekunde alle Spieler,
    // benannte Gruppen (Modus-Zone > Raid > Clan > Biom), Zonen der Modi und Raids.
    public class Cinema : MonoBehaviour
    {
        public static bool Active;
        public enum Shot { Free, Follow, Orbit, Reveal, Drone }
        public static Shot Kind = Shot.Free;
        public static bool Auto;
        public static int Mode => Kind == Shot.Free ? 1 : Auto ? 3 : 2;            // fuer alte Tests
        public static Vector3 CamPos;
        public static Quaternion CamRot = Quaternion.identity;
        public static bool OwnCam => Active && Kind != Shot.Free && !RegieUi.MapOpen;

        public struct PInfo { public long Uid; public string Name; public Vector3 Pos; public string Tag; }
        public struct Spot { public Vector3 Pos; public int Players; public float Hits; }
        public class Group { public Vector3 Pos; public int Count; public float Hits; public string Label = ""; public readonly List<long> Uids = new List<long>(); }
        public struct ZoneInfo { public Vector3 Pos; public float R; public string Label; public byte Kind; }
        public struct RaidSpot { public Vector3 Pos; public string Label; public bool Running; }
        public static readonly List<PInfo> Players = new List<PInfo>();
        public static readonly List<Spot> Spots = new List<Spot>();
        public static readonly List<Group> Groups = new List<Group>();
        public static readonly List<ZoneInfo> Zones = new List<ZoneInfo>();
        public static readonly List<RaidSpot> Raids = new List<RaidSpot>();
        public static float FeedAt = -100f;
        public static int Feeds;
        public static bool FeedV2;

        // stabile Nummern 1-9: eine Gruppe behaelt ihren Platz, solange es sie gibt
        public class Slot { public Group G; public float LastSeen; public Vector3 Pos; public string Label = ""; public bool Used; }
        public static readonly Slot[] Slots = new Slot[9];
        public static int Cur = -1;                  // aktuelle Gruppe (Slot) oder -1

        public static long Target; public static string TargetName = "";
        private static int s_raidIdx;
        private static float s_dist = 9f, s_yaw, s_pitch = 18f;
        private static Vector3 s_vel;
        public static bool Panel = true, CleanFeed;
        private static Vector3 s_bodyHome; private static bool s_hadGod, s_hadGhost, s_hadFly, s_hadHud, s_hadClean;
        public static float Fade; private static float s_fadeTarget, s_loadUntil, s_cardMin;
        private static Vector3 s_pendingJump; private static bool s_jumpPending;
        public static string CardTitle = "", CardSub = "";
        private static Vector3 s_focus;              // Mittelpunkt (Boden) fuer Kreisfahrt / Drohne
        private static float s_orbitA, s_nextAuto, s_revealT0, s_revealDur = 9f;
        private static Vector3 s_revealFrom; private static float s_droneA;
        private static readonly System.Random s_rnd = new System.Random();
        private static readonly Dictionary<int, float> s_shownAt = new Dictionary<int, float>();
        public static Vector3 JumpTo; public static int Jumps;
        public static float CutAt = -100f; public static string CutTitle = "", CutSub = "";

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
            Auto = false; SetShot(Shot.Free);
            EventNet.Send("RustyCinema", true);
            RegieUi.Ensure();
            CrowdPlugin.Log.LogInfo("Regiepult an");
        }

        public static void ForceOff() { if (Active) Off(); }

        private static void Off()
        {
            Active = false; Auto = false;
            RegieUi.CloseAll();
            if (GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
            var p = Player.m_localPlayer;
            if (p != null)
            {
                bool far = (((Component)p).transform.position - s_bodyHome).sqrMagnitude > 300f * 300f;
                if (far) p.TeleportTo(s_bodyHome, ((Component)p).transform.rotation, true);
                else MoveBody(p, s_bodyHome);
                p.SetGodMode(s_hadGod); p.SetGhostMode(s_hadGhost);
                if (p.IsDebugFlying() != s_hadFly) p.ToggleDebugFly();
            }
            try { if (Hud.instance != null) Hud.instance.m_userHidden = s_hadHud; } catch { }
            CrowdDirector.Clean = s_hadClean;
            Fade = 0f; s_fadeTarget = 0f; s_jumpPending = false;
            EventNet.Send("RustyCinema", false);
            CrowdPlugin.Log.LogInfo("Regiepult aus");
        }

        // alte Tests (Reflection auf "SetMode"): 1 frei, 2 folgen, 3 Auto-Regie
        private static void SetMode(int m)
        {
            if (m == 1) { Auto = false; SetShot(Shot.Free); }
            else if (m == 2) { Auto = false; if (Target == 0) NextPlayer(1); else SetShot(Shot.Follow); }
            else { Auto = true; s_nextAuto = 0f; if (Kind == Shot.Free) SetShot(Shot.Orbit); }
        }

        public static void SetShot(Shot k)
        {
            Kind = k;
            bool ff = GameCamera.InFreeFly();
            if (k == Shot.Free && !ff) { GameCamera.instance.ToggleFreeFly(); GameCamera.instance.SetFreeFlySmoothness(0.45f); }
            if (k != Shot.Free && ff) GameCamera.instance.ToggleFreeFly();
            var t = GameCamera.instance.transform; CamPos = t.position; CamRot = t.rotation;
            if (k == Shot.Reveal) StartReveal();
        }

        public static void FollowName(string name)
        {
            foreach (var p in Players) if (p.Name != null && p.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) { if (!Active) Toggle(); FollowPlayer(p, true); return; }
            EventNet.Say("no player '" + name + "' (the list updates every second)");
        }

        // ---------------------------------------------------------------------------------------- Daten vom Server
        public static void OnFeed(ZPackage pkg)
        {
            try
            {
                int n = pkg.ReadInt();
                var pl = pkg.ReadPackage();
                Players.Clear();
                for (int i = 0; i < n; i++) Players.Add(new PInfo { Uid = pl.ReadLong(), Name = pl.ReadString(), Pos = pl.ReadVector3(), Tag = "" });
                int hn = pkg.ReadInt();
                var hs = pkg.ReadPackage();
                Spots.Clear();
                for (int i = 0; i < hn; i++) Spots.Add(new Spot { Pos = hs.ReadVector3(), Players = hs.ReadInt(), Hits = hs.ReadSingle() });
                Raids.Clear();
                if (pkg.GetPos() < pkg.Size())
                {
                    int rn = pkg.ReadInt(); var rp = pkg.ReadPackage();
                    for (int i = 0; i < rn; i++) { var pos = rp.ReadVector3(); var lab = rp.ReadString() ?? ""; int bar = lab.LastIndexOf('|'); Raids.Add(new RaidSpot { Pos = pos, Label = bar >= 0 ? lab.Substring(0, bar) : lab, Running = bar >= 0 && lab.Substring(bar + 1) == "1" }); }
                }
                var groups = new List<Group>();
                Zones.Clear();
                if (pkg.GetPos() < pkg.Size() && pkg.ReadInt() >= 2)
                {
                    FeedV2 = true;
                    var tg = pkg.ReadPackage();
                    for (int i = 0; i < Players.Count; i++) { var pi = Players[i]; pi.Tag = tg.ReadString() ?? ""; Players[i] = pi; }
                    int zn = pkg.ReadInt(); var zp = pkg.ReadPackage();
                    for (int i = 0; i < zn; i++) Zones.Add(new ZoneInfo { Pos = zp.ReadVector3(), R = zp.ReadSingle(), Label = zp.ReadString() ?? "", Kind = zp.ReadByte() });
                    int gn = pkg.ReadInt(); var gp = pkg.ReadPackage();
                    for (int i = 0; i < gn; i++)
                    {
                        var g = new Group { Pos = gp.ReadVector3(), Count = gp.ReadInt(), Hits = gp.ReadSingle(), Label = gp.ReadString() ?? "" };
                        int mc = gp.ReadInt();
                        for (int k = 0; k < mc; k++) { int idx = gp.ReadInt(); if (idx >= 0 && idx < Players.Count) g.Uids.Add(Players[idx].Uid); }
                        groups.Add(g);
                    }
                }
                else
                {
                    // alter Server: Hotspots als Gruppen
                    foreach (var s in Spots) { var g = new Group { Pos = s.Pos, Count = s.Players, Hits = s.Hits, Label = "HOTSPOT" }; foreach (var p in Players) if ((p.Pos - s.Pos).sqrMagnitude < 60f * 60f) g.Uids.Add(p.Uid); groups.Add(g); }
                }
                AssignSlots(groups);
                FeedAt = Time.unscaledTime; Feeds++;
                if (Feeds == 1 || Feeds % 60 == 0) CrowdPlugin.Log.LogInfo("Regiepult: " + n + " Spieler, " + groups.Count + " Gruppen, " + Zones.Count + " Zonen, " + Raids.Count + " Raids");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Regiepult-Daten: " + e.Message); }
        }

        private static void AssignSlots(List<Group> groups)
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < 9; i++) if (Slots[i] == null) Slots[i] = new Slot();
            var taken = new bool[groups.Count];
            // 1) bestehende Plaetze: gleiche Gruppe = naechste Mitte (< 90 m), bei gleichem Namen auch weiter
            for (int i = 0; i < 9; i++)
            {
                var s = Slots[i]; if (!s.Used) continue;
                int best = -1; float bd = 90f * 90f;
                for (int g = 0; g < groups.Count; g++)
                {
                    if (taken[g]) continue;
                    float d = Flat2(groups[g].Pos, s.Pos);
                    if (groups[g].Label == s.Label && groups[g].Label != "GROUP") d *= 0.25f;
                    if (d < bd) { bd = d; best = g; }
                }
                if (best >= 0) { taken[best] = true; s.G = groups[best]; s.Pos = groups[best].Pos; s.Label = groups[best].Label; s.LastSeen = now; }
                else if (now - s.LastSeen > 6f) { s.Used = false; s.G = null; }
                else s.G = null;      // kurz weg (z. B. Sprung) - Platz noch halten
            }
            // 2) neue Gruppen nach Groesse/Kampf auf freie Plaetze; voll -> kleinste ersetzen
            var rest = new List<int>();
            for (int g = 0; g < groups.Count; g++) if (!taken[g]) rest.Add(g);
            rest.Sort((a, b) => Score(groups[b]).CompareTo(Score(groups[a])));
            foreach (int g in rest)
            {
                int free = -1;
                for (int i = 0; i < 9; i++) if (!Slots[i].Used) { free = i; break; }
                if (free < 0)
                {
                    float worst = Score(groups[g]); int wi = -1;
                    for (int i = 0; i < 9; i++) { if (i == Cur) continue; float sc = Slots[i].G != null ? Score(Slots[i].G) : -1f; if (sc < worst) { worst = sc; wi = i; } }
                    if (wi < 0) continue;
                    free = wi;
                }
                var s = Slots[free]; s.Used = true; s.G = groups[g]; s.Pos = groups[g].Pos; s.Label = groups[g].Label; s.LastSeen = now;
            }
        }
        public static float Score(Group g) => g.Count + g.Hits * 0.6f;
        private static float Flat2(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return dx * dx + dz * dz; }

        public static bool TryPlayer(long uid, out PInfo info)
        {
            foreach (var p in Players) if (p.Uid == uid) { info = p; return true; }
            info = default; return false;
        }
        public static string Display(PInfo p) => (p.Tag != null && p.Tag.Length > 0 ? "[" + p.Tag + "] " : "") + p.Name;

        // ---------------------------------------------------------------------------------------- Auswahl
        public static void SelectSlot(int i, bool fromMap = false)
        {
            if (i < 0 || i >= 9 || Slots[i] == null || !Slots[i].Used) { EventNet.Say("no group " + (i + 1)); return; }
            var s = Slots[i];
            Vector3 pos = s.G != null ? s.G.Pos : s.Pos;
            bool same = Cur == i && !fromMap;
            Cur = i; Auto = false;
            if (same)
            {
                // nochmal druecken: naechste Einstellung
                var next = Kind == Shot.Orbit ? Shot.Follow : Kind == Shot.Follow ? Shot.Reveal : Kind == Shot.Reveal ? Shot.Drone : Shot.Orbit;
                GoShot(next, pos, s);
                return;
            }
            GoShot(Kind == Shot.Follow || Kind == Shot.Reveal || Kind == Shot.Drone ? Kind : Shot.Orbit, pos, s);
        }

        private static void GoShot(Shot k, Vector3 pos, Slot s)
        {
            int cnt = s != null && s.G != null ? s.G.Count : 1;
            string label = s != null ? s.Label : "";
            if (k == Shot.Follow || k == Shot.Reveal)
            {
                // Spieler: wer am naechsten an der Mitte ist (oder zufaellig, damit es abwechselt)
                long pick = 0; string pname = ""; float bd = float.MaxValue;
                if (s != null && s.G != null && s.G.Uids.Count > 0)
                {
                    var list = s.G.Uids;
                    long u = list[s_rnd.Next(list.Count)];
                    if (TryPlayer(u, out var pi)) { pick = u; pname = Display(pi); }
                }
                if (pick == 0) foreach (var p in Players) { float d = Flat2(p.Pos, pos); if (d < bd) { bd = d; pick = p.Uid; pname = Display(p); } }
                Target = pick; TargetName = pname;
            }
            else { Target = 0; TargetName = ""; }
            s_focus = new Vector3(pos.x, Ground(pos), pos.z);
            s_dist = k == Shot.Follow ? 7.5f : Mathf.Clamp(18f + Mathf.Sqrt(cnt) * 5f, 18f, 70f);
            s_orbitA = AngleFromCam(pos);
            string title = label.Length > 0 ? label : (TargetName.Length > 0 ? TargetName : "GROUP");
            string sub = cnt + (cnt == 1 ? " PLAYER" : " PLAYERS") + (s != null && s.G != null && s.G.Hits >= 3f ? "  -  FIGHT" : "");
            if (k == Shot.Follow && TargetName.Length > 0) { title = TargetName; sub = label.Length > 0 ? label : sub; }
            Cut(pos, title, sub);
            Kind = k;
            if (GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
            if (k == Shot.Reveal) StartReveal();
        }

        private static float AngleFromCam(Vector3 pos) { Vector3 d = CamPos - pos; return Mathf.Atan2(d.x, -d.z) * Mathf.Rad2Deg; }

        // weit weg: Titelkarte + Sprung (Gegend laden), nah: die Kamera fliegt hin
        private static void Cut(Vector3 pos, string title, string sub)
        {
            JumpTo = pos; Jumps++;
            CutAt = Time.unscaledTime; CutTitle = title; CutSub = sub;
            if (Flat2(pos, CamPos) > 130f * 130f) Jump(pos, title, sub);
        }

        private static void FollowPlayer(PInfo p, bool cut)
        {
            Target = p.Uid; TargetName = Display(p); Auto = false;
            // Gruppe des Spielers als aktuelle Gruppe
            for (int i = 0; i < 9; i++) if (Slots[i] != null && Slots[i].Used && Slots[i].G != null && Slots[i].G.Uids.Contains(p.Uid)) { Cur = i; break; }
            Kind = Shot.Follow; s_dist = 7.5f;
            if (GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
            if (cut) Cut(p.Pos, TargetName, Cur >= 0 && Slots[Cur] != null ? Slots[Cur].Label : "");
        }

        // Pfeile: Spieler in der aktuellen Gruppe (feste Reihenfolge nach Name), ohne Gruppe: nach Abstand
        private static void NextPlayer(int dir)
        {
            if (Players.Count == 0) { EventNet.Say("no player list yet"); return; }
            long myUid = ZDOMan.GetSessionID();
            var list = new List<PInfo>();
            if (Cur >= 0 && Slots[Cur] != null && Slots[Cur].G != null)
                foreach (long u in Slots[Cur].G.Uids) if (u != myUid && TryPlayer(u, out var pi)) list.Add(pi);
            if (list.Count == 0) { foreach (var p in Players) if (p.Uid != myUid) list.Add(p); list.Sort((a, b) => Flat2(a.Pos, CamPos).CompareTo(Flat2(b.Pos, CamPos))); if (list.Count > 12) list.RemoveRange(12, list.Count - 12); }
            if (list.Count == 0) return;
            list.Sort((a, b) => string.Compare(a.Name ?? "", b.Name ?? "", StringComparison.OrdinalIgnoreCase));
            int idx = list.FindIndex(x => x.Uid == Target);
            idx = idx < 0 ? 0 : (idx + dir + list.Count) % list.Count;
            FollowPlayer(list[idx], true);
        }
        public static void TestNext(int dir) => NextPlayer(dir);
        public static void TestRaid() => NextRaid();
        public static void TestMode(int m) => SetMode(m);
        public static void TestSlot(int i) => SelectSlot(i);
        public static void TestShot(string k) { var s = Cur >= 0 ? Slots[Cur] : null; Vector3 pos = s != null && s.G != null ? s.G.Pos : s_focus; if (k == "orbit") GoShot(Shot.Orbit, pos, s); else if (k == "follow") GoShot(Shot.Follow, pos, s); else if (k == "reveal") GoShot(Shot.Reveal, pos, s); else if (k == "drone") GoShot(Shot.Drone, pos, s); else if (k == "free") SetShot(Shot.Free); else if (k == "auto") { Auto = true; s_nextAuto = 0f; } }
        public static string TestWhere() => "Einstellung " + Kind + (Auto ? " (Auto)" : "") + ", Kamera " + CamPos.x.ToString("0") + "," + CamPos.y.ToString("0") + "," + CamPos.z.ToString("0") + ", Gruppe " + (Cur >= 0 && Slots[Cur] != null ? (Cur + 1) + " " + Slots[Cur].Label : "-") + ", Ziel " + (TargetName ?? "") + ", Spieler " + Players.Count + ", Gruppen " + UsedSlots() + ", Zonen " + Zones.Count + ", Raids " + Raids.Count + ", Blende " + Fade.ToString("0.00");
        public static int UsedSlots() { int n = 0; foreach (var s in Slots) if (s != null && s.Used) n++; return n; }

        private static void NextRaid()
        {
            if (Raids.Count == 0) { EventNet.Say("no raid right now"); return; }
            s_raidIdx = (s_raidIdx + 1) % Raids.Count;
            var r = Raids[s_raidIdx];
            Auto = false; Cur = -1;
            for (int i = 0; i < 9; i++) if (Slots[i] != null && Slots[i].Used && Flat2(Slots[i].Pos, r.Pos) < 80f * 80f) { Cur = i; break; }
            Target = 0; TargetName = "";
            s_focus = new Vector3(r.Pos.x, Ground(r.Pos), r.Pos.z); s_dist = 34f; s_orbitA = AngleFromCam(r.Pos);
            Kind = Shot.Orbit; if (GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
            Cut(r.Pos, "RAID " + r.Label, r.Running ? "RUNNING" : "REBUILDING");
        }

        // Karte: Klick auf einen Spieler oder eine Stelle
        public static void MapPickPlayer(PInfo p) { FollowPlayer(p, true); }
        public static void MapPickPoint(Vector3 pos)
        {
            Auto = false; Target = 0; TargetName = "";
            int best = -1; float bd = 70f * 70f;
            for (int i = 0; i < 9; i++) if (Slots[i] != null && Slots[i].Used) { float d = Flat2(Slots[i].Pos, pos); if (d < bd) { bd = d; best = i; } }
            if (best >= 0) { SelectSlot(best, true); return; }
            Cur = -1; s_focus = new Vector3(pos.x, Ground(pos), pos.z); s_dist = 30f; s_orbitA = AngleFromCam(pos);
            Kind = Shot.Orbit; if (GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
            Cut(pos, "MAP POINT", Mathf.RoundToInt(pos.x) + " / " + Mathf.RoundToInt(pos.z));
        }

        private static void Jump(Vector3 to, string title, string sub)
        {
            s_pendingJump = to; s_jumpPending = true; s_fadeTarget = 1f;
            CardTitle = title ?? ""; CardSub = sub ?? "";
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

        // ---------------------------------------------------------------------------------------- Tasten
        private void Update()
        {
            if (Input.GetKeyDown(CrowdPlugin.CfgCinemaKey.Value) && !TypingNow() && !RegieUi.Typing) Toggle();
            if (!Active) return;
            var p = Player.m_localPlayer;
            if (p == null || GameCamera.instance == null) { Active = false; RegieUi.CloseAll(); return; }
            if (!TypingNow() && !RegieUi.Typing)
            {
                if (Input.GetKeyDown(KeyCode.Tab)) RegieUi.ToggleMap();
                if (!RegieUi.MapOpen)
                {
                    for (int i = 0; i < 9; i++) if (Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i)) SelectSlot(i);
                    if (Input.GetKeyDown(KeyCode.RightArrow)) NextPlayer(1);
                    if (Input.GetKeyDown(KeyCode.LeftArrow)) NextPlayer(-1);
                    if (Input.GetKeyDown(KeyCode.F)) { if (Target != 0 && TryPlayer(Target, out var tp)) FollowPlayer(tp, false); else NextPlayer(1); }
                    if (Input.GetKeyDown(KeyCode.O)) TestShot("orbit");
                    if (Input.GetKeyDown(KeyCode.V)) TestShot("reveal");
                    if (Input.GetKeyDown(KeyCode.B)) TestShot("drone");
                    if (Input.GetKeyDown(KeyCode.C)) { Auto = false; SetShot(Shot.Free); }
                    if (Input.GetKeyDown(KeyCode.G)) { Auto = !Auto; s_nextAuto = 0f; EventNet.Say(Auto ? "auto director on" : "auto director off"); }
                    if (Input.GetKeyDown(KeyCode.R)) NextRaid();
                    if (Input.GetKeyDown(KeyCode.N)) RegieUi.OpenSearch();
                    if (Input.GetKeyDown(KeyCode.H)) CleanFeed = !CleanFeed;
                    if (Input.GetKeyDown(KeyCode.P)) Panel = !Panel;
                    float wheel = ZInput.GetMouseScrollWheel();
                    if (Kind != Shot.Free && Mathf.Abs(wheel) > 0.01f) s_dist = Mathf.Clamp(s_dist * (wheel > 0 ? 0.88f : 1.14f), 3f, 160f);
                }
            }
            float dt = Time.unscaledDeltaTime;
            // Blende: schnell rein (0,2 s), Titelkarte steht, bis die Gegend geladen ist (mind. 0,7 s, hoechstens 4 s), raus 0,35 s
            Fade = Mathf.MoveTowards(Fade, s_fadeTarget, dt * (s_fadeTarget > Fade ? 5f : 2.9f));
            if (s_jumpPending && Fade >= 0.99f)
            {
                s_jumpPending = false;
                Vector3 to = s_pendingJump;
                float g = Ground(to);
                CamPos = new Vector3(to.x - 24f, g + 16f, to.z - 24f);
                CamRot = Quaternion.LookRotation(new Vector3(to.x, g + 2f, to.z) - CamPos);
                if (GameCamera.InFreeFly()) { GameCamera.instance.transform.position = CamPos; GameCamera.instance.transform.rotation = CamRot; }
                s_focus = new Vector3(to.x, g, to.z);
                s_vel = Vector3.zero;
                s_loadUntil = Time.unscaledTime + 4f; s_cardMin = Time.unscaledTime + 0.7f;
                if (Kind == Shot.Reveal) StartReveal();
            }
            if (!s_jumpPending && s_fadeTarget > 0f && Fade >= 0.99f && Time.unscaledTime >= s_cardMin)
            {
                bool ready = false;
                try { ready = ZNetScene.instance != null && ZNetScene.instance.IsAreaReady(CamPos); } catch { ready = true; }
                if (ready || Time.unscaledTime > s_loadUntil) s_fadeTarget = 0f;
            }
            if (Auto) AutoDirector();
        }

        public static bool TypingNow()
        {
            try { return (Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible(); } catch { return false; }
        }

        // ---------------------------------------------------------------------------------------- Auto-Regie
        // Kaempfe zuerst, grosse Gruppen danach, kuerzlich gezeigte seltener. Einstellungen wechseln sich ab.
        private static Shot s_lastAutoShot = Shot.Orbit;
        private static void AutoDirector()
        {
            float now = Time.unscaledTime;
            if (now < s_nextAuto || s_jumpPending || Fade > 0.01f) return;
            int best = -1; float bestScore = -1f;
            for (int i = 0; i < 9; i++)
            {
                var s = Slots[i]; if (s == null || !s.Used || s.G == null) continue;
                float sc = s.G.Count + s.G.Hits * 1.5f + 1f;
                if (s_shownAt.TryGetValue(i, out float at)) sc *= Mathf.Clamp01((now - at) / 90f) * 0.85f + 0.15f;
                if (i == Cur) sc *= 0.2f;
                sc *= 0.75f + (float)s_rnd.NextDouble() * 0.5f;
                if (sc > bestScore) { bestScore = sc; best = i; }
            }
            if (best < 0) { s_nextAuto = now + 3f; return; }
            var slot = Slots[best]; int cnt = slot.G.Count;
            Shot k;
            if (cnt <= 2) k = s_rnd.Next(3) == 0 ? Shot.Orbit : Shot.Follow;
            else
            {
                int r = s_rnd.Next(100);
                k = r < 38 ? Shot.Orbit : r < 64 ? Shot.Follow : r < 84 ? Shot.Reveal : Shot.Drone;
                if (k == s_lastAutoShot) k = k == Shot.Orbit ? Shot.Follow : Shot.Orbit;
            }
            s_lastAutoShot = k; s_shownAt[best] = now; Cur = best;
            GoShot(k, slot.G.Pos, slot);
            s_nextAuto = now + (k == Shot.Reveal ? 15f : slot.G.Hits >= 3f ? 20f : 15f) + (float)s_rnd.NextDouble() * 4f;
        }

        // ---------------------------------------------------------------------------------------- Kamera
        private static bool TargetPos(out Vector3 pos)
        {
            pos = Vector3.zero;
            if (Target == 0) return false;
            foreach (var p in Player.GetAllPlayers())
            {
                if (p == null || (object)p == Player.m_localPlayer) continue;
                var nv = p.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid() && nv.GetZDO().GetOwner() == Target) { pos = ((Component)p).transform.position; return true; }
            }
            foreach (var p in Players) if (p.Uid == Target) { pos = p.Pos; return true; }
            return false;
        }

        private static Vector3 GroupCenter()
        {
            if (Cur >= 0 && Slots[Cur] != null && Slots[Cur].G != null) { var c = Slots[Cur].G.Pos; return new Vector3(c.x, Ground(c), c.z); }
            return s_focus;
        }

        private static void StartReveal()
        {
            s_revealT0 = Time.unscaledTime;
            Vector3 head = TargetPos(out var tp) ? tp : GroupCenter();
            s_revealFrom = head;
        }

        private static float Ease(float u) { u = Mathf.Clamp01(u); return u * u * (3f - 2f * u); }

        public static void UpdateOwnCamera(GameCamera gc, float dt)
        {
            // Mittelpunkt wandert weich mit der Gruppe
            s_focus = Vector3.Lerp(s_focus, GroupCenter(), 1f - Mathf.Exp(-dt * 0.8f));
            bool haveTarget = TargetPos(out var tp);
            Vector3 want, look;
            float posSmooth = 0.45f, rotK = 5f;
            switch (Kind)
            {
                case Shot.Follow when haveTarget:
                    {
                        if (!Auto && !RegieUi.MapOpen) { Vector2 md = ZInput.GetMouseDelta(); s_yaw += md.x * 0.12f; s_pitch = Mathf.Clamp(s_pitch - md.y * 0.12f, -10f, 75f); }
                        else s_yaw += dt * 7f;
                        look = tp + Vector3.up * 1.6f;
                        want = look - Quaternion.Euler(s_pitch, s_yaw, 0f) * Vector3.forward * s_dist;
                        posSmooth = 0.3f; rotK = 7f;
                        break;
                    }
                case Shot.Reveal:
                    {
                        float u = (Time.unscaledTime - s_revealT0) / s_revealDur;
                        Vector3 head = haveTarget ? tp : s_revealFrom;
                        Vector3 c = s_focus;
                        int cnt = Cur >= 0 && Slots[Cur] != null && Slots[Cur].G != null ? Slots[Cur].G.Count : 1;
                        float R = Mathf.Clamp(26f + Mathf.Sqrt(cnt) * 7f, 30f, 110f);
                        Vector3 back = Quaternion.Euler(0f, s_orbitA, 0f) * Vector3.back;
                        Vector3 p0 = head + back * 2.6f + Vector3.up * 1.9f;
                        Vector3 p1 = c + back * R * 1.05f + Vector3.up * (R * 0.85f + 18f);
                        float e = Ease(u);
                        float e2 = Ease(Mathf.Clamp01(u * 1.4f - 0.1f));
                        want = Vector3.Lerp(p0, p1, e);
                        look = Vector3.Lerp(head + Vector3.up * 1.5f, c + Vector3.up * 2f, e2);
                        posSmooth = 0.12f; rotK = 9f;
                        if (u >= 1f) { Kind = Shot.Orbit; s_dist = R * 1.05f; }
                        break;
                    }
                case Shot.Drone:
                    {
                        int cnt = Cur >= 0 && Slots[Cur] != null && Slots[Cur].G != null ? Slots[Cur].G.Count : 1;
                        float h = Mathf.Clamp(50f + cnt * 0.7f, 55f, 120f);
                        s_droneA += dt * 3f;
                        want = s_focus + Quaternion.Euler(0f, s_droneA, 0f) * new Vector3(0f, 0f, -h * 0.3f) + Vector3.up * h;
                        look = s_focus;
                        posSmooth = 0.9f; rotK = 3f;
                        break;
                    }
                default:
                    {
                        // Kreisfahrt (auch "folgen" ohne geladenes Ziel)
                        s_orbitA += dt * (Auto ? 5f : 6f);
                        float r = s_dist, h = 8f + s_dist * 0.42f;
                        want = s_focus + Quaternion.Euler(0f, s_orbitA, 0f) * new Vector3(0f, 0f, -r) + Vector3.up * h;
                        look = s_focus + Vector3.up * 2f;
                        posSmooth = 0.8f; rotK = 3f;
                        break;
                    }
            }
            float g = Ground(want); if (want.y < g + 1.2f) want.y = g + 1.2f;
            try { CamClear.Fix(Kind == Shot.Follow && haveTarget, ref want, look, gc); } catch (Exception e) { if (CamClear.Errors++ < 3) CrowdPlugin.Log.LogWarning("Regiepult-Sicht: " + e.Message); }
            g = Ground(want); if (want.y < g + 1.2f) want.y = g + 1.2f;
            CamPos = Vector3.SmoothDamp(CamPos, want, ref s_vel, posSmooth, 999f, dt);
            Vector3 dir = look - CamPos; if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward;
            CamRot = Quaternion.Slerp(CamRot, Quaternion.LookRotation(dir), 1f - Mathf.Exp(-dt * rotK));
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
            if (Kind == Shot.Free) CamPos = c;
            float g = Ground(c);
            var body = new Vector3(c.x, Mathf.Max(g + 150f, c.y + 40f), c.z);
            MoveBody(p, body);
        }
    }

    // 16.12.: freie Sicht - Kamera nicht in Baumkronen, Felsen oder Waenden (Test: Verfolgen im Wald hing in einer Eiche)
    public static class CamClear
    {
        public static int Errors, Lifts, Pulls;
        private static readonly List<Bounds> s_canopy = new List<Bounds>();
        private static readonly Collider[] s_buf = new Collider[2048];
        private static readonly Dictionary<int, Bounds?> s_cache = new Dictionary<int, Bounds?>();
        private static readonly HashSet<int> s_seen = new HashSet<int>();
        private static Vector3 s_at = new Vector3(1e9f, 0f, 0f); private static float s_time;
        private static int s_mask = -1;
        private static int Mask(GameCamera gc)
        {
            if (s_mask != -1) return s_mask;
            int m = gc != null ? gc.m_blockCameraMask.value : LayerMask.GetMask("Default", "static_solid", "terrain", "piece");
            m &= ~LayerMask.GetMask("character", "character_net", "character_ghost", "character_noenv", "character_trigger", "item", "water");
            return s_mask = m;
        }
        private static float s_r;
        private static void Refresh(Vector3 c, GameCamera gc, float r)
        {
            float now = Time.unscaledTime;
            r = Mathf.Clamp(r, 30f, 90f);
            if (now - s_time < 0.5f && (c - s_at).sqrMagnitude < 14f * 14f && Mathf.Abs(r - s_r) < 15f) return;
            s_time = now; s_at = c; s_r = r; s_canopy.Clear(); s_seen.Clear();
            int n = Physics.OverlapSphereNonAlloc(c, r, s_buf, Mask(gc), QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var col = s_buf[i]; if (col == null) continue;
                var tb = col.GetComponentInParent<TreeBase>(); if (tb == null) continue;
                int id = tb.GetInstanceID(); if (!s_seen.Add(id)) continue;
                if (!s_cache.TryGetValue(id, out var b)) { b = Canopy(tb); s_cache[id] = b; }
                if (b.HasValue) s_canopy.Add(b.Value);
            }
            if (s_cache.Count > 6000) s_cache.Clear();
        }
        private static Bounds? Canopy(TreeBase tb)
        {
            bool any = false; Bounds b = default;
            foreach (var r in tb.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            if (!any || b.size.y < 4f) return null;
            Vector3 mn = b.min, mx = b.max;
            mn.y += b.size.y * 0.3f;                 // Stamm unten frei (darunter darf die Kamera)
            mn.x -= 0.8f; mn.z -= 0.8f; mx.x += 0.8f; mx.z += 0.8f; mx.y += 0.8f;
            var c = new Bounds(); c.SetMinMax(mn, mx); return c;
        }
        private static bool Inside(Vector3 p, out Bounds hit)
        {
            foreach (var b in s_canopy) if (b.Contains(p)) { hit = b; return true; }
            hit = default; return false;
        }
        // Blick von "eye" auf "look" durch eine Krone? (Kronen, in denen das Ziel selbst steht, zaehlen nicht)
        private static bool Blocked(Vector3 eye, Vector3 look, out Bounds hit)
        {
            Vector3 d = look - eye; float len = d.magnitude; hit = default;
            if (len < 0.5f) return false;
            var ray = new Ray(eye, d / len);
            foreach (var b in s_canopy)
            {
                if (b.Contains(look)) continue;
                if (b.IntersectRay(ray, out float t) && t < len - 0.5f) { hit = b; return true; }
            }
            return false;
        }
        // Ziel unter Baumkronen (Wald)? Dann sieht man es von oben nicht
        public static bool Covered(Vector3 look)
        {
            foreach (var b in s_canopy)
                if (look.x > b.min.x && look.x < b.max.x && look.z > b.min.z && look.z < b.max.z && b.min.y > look.y - 1.5f) return true;
            return false;
        }
        public static bool LastCovered;
        public static int Frees, FreeFails;
        private static Vector3 s_freeOff; private static float s_freeAt = -9f; private static bool s_freeOn;
        private static int s_solid = -1;
        private static bool Clear(Vector3 cam, Vector3 look, int mask)
        {
            if (s_solid == -1) s_solid = mask & ~LayerMask.GetMask("terrain");
            if (Inside(cam, out _) || Blocked(cam, look, out _)) return false;
            if (Physics.CheckSphere(cam, 0.9f, s_solid, QueryTriggerInteraction.Ignore)) return false;
            return !Physics.Linecast(cam, look, mask, QueryTriggerInteraction.Ignore);
        }
        // freie Stelle um das Ziel suchen: erst die gewuenschte Richtung, dann immer weiter herum, naeher/weiter, hoeher
        private static bool FindFree(Vector3 look, Vector3 want, int mask, out Vector3 best)
        {
            Vector3 flat = want - look; float h = flat.y; flat.y = 0f; float d = flat.magnitude;
            if (d < 0.5f) { flat = Vector3.back; d = 7f; } else flat /= d;
            float[] angs = { 0f, 30f, -30f, 60f, -60f, 95f, -95f, 130f, -130f, 180f };
            float[] dms = { 1f, 0.65f, 1.45f };
            float[] hs = { h, h + 3.5f };
            foreach (float hy in hs)
                foreach (float dm in dms)
                    foreach (float a in angs)
                    {
                        Vector3 c = look + Quaternion.Euler(0f, a, 0f) * flat * Mathf.Max(2.4f, d * dm) + Vector3.up * hy;
                        float g = 0f; try { if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(c, out float gh)) g = gh; } catch { }
                        if (c.y < g + 1.2f) c.y = g + 1.2f;
                        if (Clear(c, look, mask)) { best = c; return true; }
                    }
            best = want; return false;
        }
        public static void Fix(bool follow, ref Vector3 want, Vector3 look, GameCamera gc)
        {
            Vector3 mid = (want + look) * 0.5f;
            Refresh(mid, gc, Vector3.Distance(want, look) * 0.5f + 25f);
            int mask = Mask(gc);
            LastCovered = Covered(look);
            if (!follow && LastCovered)
            {
                // Wald: tiefe Fahrt unter den Kronen statt Blick aufs Blaetterdach
                Vector3 flat = want - look; flat.y = 0f;
                if (flat.sqrMagnitude < 0.01f) flat = Vector3.back;
                want = look + flat.normalized * Mathf.Min(flat.magnitude, 11f) + Vector3.up * 1.5f;
                follow = true;
            }
            if (follow)
            {
                float now = Time.unscaledTime;
                if (Clear(want, look, mask)) { s_freeOn = false; return; }
                if (!s_freeOn || now - s_freeAt > 0.3f)
                {
                    s_freeAt = now;
                    s_freeOn = FindFree(look, want, mask, out var b);
                    if (s_freeOn) { s_freeOff = b - look; Frees++; } else FreeFails++;
                }
                if (s_freeOn) { want = look + s_freeOff; return; }
                // nichts frei (z. B. Ziel in einer Huette): wenigstens vor die Wand
                Vector3 dir = want - look; float dist = dir.magnitude;
                if (dist > 0.3f && Physics.SphereCast(look, 0.35f, dir / dist, out var h, dist, mask, QueryTriggerInteraction.Ignore))
                    want = look + dir / dist * Mathf.Max(2.5f, h.distance - 0.3f);
                return;
            }
            // Kreisfahrt / Drohne / Aufzug im Freien: ueber die Kronen und mit freier Sicht aufs Ziel
            for (int it = 0; it < 6; it++)
            {
                bool bad = false;
                if (Inside(want, out var b)) { want.y = b.max.y + 2.5f; bad = true; }
                else if (Blocked(want, look, out b)) { want.y = Mathf.Max(want.y + 5f, b.max.y + 3f); bad = true; }
                else if (Physics.Linecast(look + Vector3.up * 1.2f, want, mask, QueryTriggerInteraction.Ignore)) { want.y += 6f; bad = true; }
                if (!bad) break;
                Lifts++;
                if (it == 0) Refresh((want + look) * 0.5f, gc, Vector3.Distance(want, look) * 0.5f + 25f);
            }
        }
    }

    public static class CinemaPatches
    {
        [HarmonyPatch(typeof(GameCamera), "UpdateCamera"), HarmonyPrefix]
        private static bool Cam(GameCamera __instance, float dt)
        {
            if (Cinema.Active && RegieUi.MapOpen) return false;          // Karte offen: Kamera steht
            if (!Cinema.OwnCam) return true;
            try { Cinema.UpdateOwnCamera(__instance, dt); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Regiepult-Kamera: " + e.Message); }
            return false;
        }

        private static readonly AccessTools.FieldRef<GameCamera, AudioListener> s_listener = AccessTools.FieldRefAccess<GameCamera, AudioListener>("m_listner");
        [HarmonyPatch(typeof(GameCamera), "UpdateListner"), HarmonyPrefix]
        private static bool Listener(GameCamera __instance)
        {
            if (!Cinema.Active) return true;
            try { ((Component)s_listener(__instance)).transform.localPosition = Vector3.zero; } catch { }
            return false;
        }

        [HarmonyPatch(typeof(PlayerController), "TakeInput"), HarmonyPostfix]
        private static void Input1(ref bool __result) { if (Cinema.Active) __result = false; }

        [HarmonyPatch(typeof(Player), "TakeInput"), HarmonyPostfix]
        private static void Input2(ref bool __result) { if (Cinema.Active) __result = false; }

        // TAB oeffnet im Regiepult die Karte, nicht das Inventar; M nicht die grosse Spielkarte
        [HarmonyPatch(typeof(InventoryGui), "Show"), HarmonyPrefix]
        private static bool NoInv() => !Cinema.Active;
        [HarmonyPatch(typeof(Minimap), "SetMapMode"), HarmonyPrefix]
        private static bool NoMap(Minimap.MapMode mode) => !(Cinema.Active && mode == Minimap.MapMode.Large);
        // Suche tippen: Enter oeffnet nicht den Chat
        [HarmonyPatch(typeof(Chat), "Update"), HarmonyPrefix]
        private static bool NoChat() => !RegieUi.Typing;
    }
}
