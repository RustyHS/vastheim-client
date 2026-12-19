using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RustyCrowd
{
    // 16.12. Show-Effekte vom Server (ueber "RustyFeat"):
    //   f|x|z|anzahl|streuung|sekunden      echtes Valheim-Feuerwerk (Yule), lokal bei jedem Spieler
    //   g|id|x|z|label|art                  Lichtsaeule + Wegweiser am Bildschirmrand (art: walls, build, stage, cup, raid, gold)
    //   g|id|off  /  g|clear
    //   m|name   /  m|stop                  Valheim-Musik (MusicMan, z. B. boss_eikthyr)
    public static class ShowFx
    {
        private static CultureInfo CI => CultureInfo.InvariantCulture;
        public static int Rockets, Guides, Musics, GuideUpdates;

        public static bool Handle(string[] f)
        {
            switch (f[0])
            {
                case "f": Fire(new Vector3(F(f, 1), 0f, F(f, 2)), Math.Max(1, (int)F(f, 3)), F(f, 4), F(f, 5)); return true;
                case "g":
                    if (f.Length > 1 && f[1] == "clear") { foreach (var g in s_guides.Values) g.Kill(); s_guides.Clear(); return true; }
                    if (f.Length > 2 && f[2] == "off") { if (s_guides.TryGetValue(f[1], out var g0)) { g0.Kill(); s_guides.Remove(f[1]); } return true; }
                    if (f.Length > 4) SetGuide(f[1], new Vector3(F(f, 2), 0f, F(f, 3)), f[4], f.Length > 5 ? f[5] : "gold", F(f, 6));
                    return true;
                case "m": Music(f.Length > 1 ? f[1] : "stop"); return true;
                case "z": Bolt(new Vector3(F(f, 1), F(f, 2), F(f, 3))); return true;
                case "w": Collapse(new Vector3(F(f, 2), 0f, F(f, 3)), F(f, 4), F(f, 1)); return true;
                case "t": TimeHold(f.Length > 1 && f[1] != "off" ? F(f, 1) : -1f); return true;
                case "s":
                    if (f.Length > 1 && f[1] == "free") { SeatFree("Server"); return true; }
                    SeatAt(new Vector3(F(f, 1), F(f, 2), F(f, 3)), F(f, 4)); return true;
                case "o": return OdinBar.Handle(f);
                case "x": return SpectacleFx.Handle(f);
                case "q": Diag(new Vector3(F(f, 1), 0f, F(f, 2)), Mathf.Max(1f, F(f, 3))); return true;
            }
            return false;
        }

        // ------------------------------------------------------------------------------- Einsturz (17.12.)
        // w|sekunden|x|z|radius: der Server reisst gleich Bauteile ab (z. B. The-Walls-Mauern) - solange das Fenster offen ist,
        // spielt jeder Client fuer jedes verschwindende Bauteil den echten Valheim-Zerstoerungseffekt + Truemmer (Fragmente), mit Budget
        private static Vector3 s_colC; private static float s_colR, s_colUntil, s_budgetT, s_shakeT; private static int s_budFx, s_budFrag; private static bool s_colLogged = true;
        public static int Collapsed; private static ZDOMan s_hooked;
        private static readonly System.Reflection.MethodInfo m_frag = HarmonyLib.AccessTools.Method(typeof(WearNTear), "RPC_CreateFragments");
        public static void Collapse(Vector3 c, float r, float secs)
        {
            s_colC = c; s_colR = Mathf.Max(10f, r); s_colUntil = Time.time + Mathf.Clamp(secs, 1f, 30f) + 3f;
            // VOR ZNetScene einhaengen: dessen Handler nimmt das Objekt sofort aus der Instanzliste (danach findet FindInstance nichts mehr)
            if (ZDOMan.instance != null && s_hooked != ZDOMan.instance)
            {
                ZDOMan.instance.m_onZDODestroyed = (Action<ZDO>)Delegate.Combine(new Action<ZDO>(OnGone), ZDOMan.instance.m_onZDODestroyed);
                s_hooked = ZDOMan.instance;
            }
            CrowdPlugin.Log.LogInfo("Einsturz: " + secs.ToString("0.0") + " s um " + c.x.ToString("0") + "," + c.z.ToString("0") + " r " + r.ToString("0"));
            s_colLogged = false; Collapsed = 0;
            try { var cam = GameCamera.instance; if (cam != null) cam.AddShake(cam.transform.position, 50f, 1.2f, false); } catch { }
        }
        private static void OnGone(ZDO z)
        {
            try
            {
                if (z == null || ZNetScene.instance == null) return;
                if (Time.time > s_colUntil) { if (!s_colLogged && s_colUntil > 0f) { s_colLogged = true; CrowdPlugin.Log.LogInfo("Einsturz: " + Collapsed + " Bauteile mit Effekt"); } return; }
                var p = z.GetPosition(); if (Mathf.Abs(p.x - s_colC.x) > s_colR || Mathf.Abs(p.z - s_colC.z) > s_colR) return;
                var nv = ZNetScene.instance.FindInstance(z); if (nv == null) return;
                var w = nv.GetComponent<WearNTear>(); if (w == null) return;
                if (Time.time - s_budgetT > 1f) { s_budgetT = Time.time; s_budFx = 0; s_budFrag = 0; }
                var cam = GameCamera.instance; Vector3 cp = cam != null ? cam.transform.position : p;
                float d = Vector3.Distance(cp, p); if (d > 220f) return;
                Collapsed++;
                if (s_budFx < 45) { s_budFx++; w.m_destroyedEffect.Create(nv.transform.position, nv.transform.rotation, null, 1f, -1); }
                if (d < 140f && s_budFrag < 28 && m_frag != null) { s_budFrag++; m_frag.Invoke(w, new object[] { 0L }); }
                if (cam != null && Time.time - s_shakeT > 0.35f && d < 120f) { s_shakeT = Time.time; cam.AddShake(p, 120f, Mathf.Lerp(2.2f, 0.6f, d / 120f), false); }
            }
            catch { }
        }
        static float F(string[] f, int i) => f.Length > i && float.TryParse(f[i], NumberStyles.Float, CI, out float v) ? v : 0f;
        public static void Clear() { foreach (var g in s_guides.Values) g.Kill(); s_guides.Clear(); TimeHold(-1f); s_seatUntil = 0f; SeatFree("Ende"); OdinBar.Active = false; }

        // ------------------------------------------------------------------------------- Diagnose (16.12. abends)
        // d|x|z|r: welche Objekte liegen hier (Netz) und welche davon gibt es als Spielobjekt - z. B. die Gastgeber-Figur
        private static void Diag(Vector3 c, float r)
        {
            var man = ZDOMan.instance; var scene = ZNetScene.instance; if (man == null || scene == null) return;
            var list = new List<ZDO>(); man.FindSectorObjects(ZoneSystem.GetZone(c), new SimulationDistance(1, 0), list);
            var sb = new System.Text.StringBuilder("Diagnose bei " + c.x.ToString("0") + "," + c.z.ToString("0") + ":");
            int n = 0;
            foreach (var z in list)
            {
                var p = z.GetPosition(); if ((new Vector2(p.x - c.x, p.z - c.z)).magnitude > r) continue;
                var go = scene.GetPrefab(z.GetPrefab()); string nm = go != null ? go.name : z.GetPrefab().ToString();
                if (nm.StartsWith("stone_") || nm.StartsWith("piece_brazier")) continue;
                var inst = scene.FindInstance(z);
                sb.Append(" | ").Append(nm).Append(" y=").Append(p.y.ToString("0.0")).Append(" owner=").Append(z.GetOwner() == 0L ? "-" : z.IsOwner() ? "ich" : "fremd").Append(" pers=").Append(z.Persistent);
                if (inst == null) sb.Append(" KEIN Spielobjekt");
                else
                {
                    var gobj = inst.gameObject; int ren = 0, on = 0; foreach (var rr in gobj.GetComponentsInChildren<Renderer>(true)) { ren++; if (rr.enabled && rr.gameObject.activeInHierarchy) on++; }
                    sb.Append(" aktiv=").Append(gobj.activeInHierarchy).Append(" pos=").Append(gobj.transform.position.ToString("0.0")).Append(" renderer ").Append(on).Append("/").Append(ren);
                    var pl = gobj.GetComponent<Player>(); if (pl != null) sb.Append(" name=").Append(pl.GetPlayerName()).Append(" inListe=").Append(Player.GetAllPlayers().Contains(pl));
                    if (pl != null)
                    {
                        sb.Append(" scale=").Append(gobj.transform.lossyScale.ToString("0.00"));
                        foreach (var rr in gobj.GetComponentsInChildren<Renderer>(true))
                            sb.Append(" [").Append(rr.name).Append(" en=").Append(rr.enabled).Append(" act=").Append(rr.gameObject.activeInHierarchy).Append(" off=").Append(rr.forceRenderingOff)
                              .Append(" vis=").Append(rr.isVisible).Append(" lay=").Append(LayerMask.LayerToName(rr.gameObject.layer)).Append(" b=").Append(rr.bounds.center.ToString("0.0")).Append("/").Append(rr.bounds.size.ToString("0.0"))
                              .Append(rr is SkinnedMeshRenderer smr ? " mesh=" + (smr.sharedMesh != null ? smr.sharedMesh.name : "NULL") : "").Append("]");
                        var an = gobj.GetComponentInChildren<Animator>(true); if (an != null) sb.Append(" anim=").Append(an.enabled).Append("/").Append(an.cullingMode);
                        var lg = gobj.GetComponentInChildren<LODGroup>(true); if (lg != null) sb.Append(" lod=").Append(lg.enabled);
                    }
                }
                if (++n > 25) break;
            }
            CrowdPlugin.Log.LogInfo(sb.ToString());
        }

        // ------------------------------------------------------------------------------- Tageszeit (16.12. abends)
        // t|0.66 / t|off: der Server haelt die Tageszeit fest - nur hier lokal (EnvMan-Tageszeit), die Netzzeit laeuft normal weiter.
        // Uebergang weich in ~6 s; "off" laesst EnvMan selbst zur echten Zeit zuruecklaufen.
        private static float s_tod = -1f, s_todFrom, s_todT0; private static bool s_todOn;
        public static void TimeHold(float v)
        {
            var e = EnvMan.instance;
            s_todFrom = e != null ? (s_todOn ? e.m_debugTime : e.GetDayFraction()) : v; s_todT0 = Time.time; s_tod = v < 0f ? -1f : Mathf.Repeat(v, 1f);
            if (s_tod < 0f && e != null && s_todOn) { e.m_debugTimeOfDay = false; s_todOn = false; }
            CrowdPlugin.Log.LogInfo("Event-Show: Tageszeit " + (s_tod < 0f ? "laeuft wieder normal" : "festgehalten bei " + s_tod.ToString("0.00", CI)));
        }
        private static void TodTick()
        {
            if (s_tod < 0f) return; var e = EnvMan.instance; if (e == null) return;
            float t = Mathf.Clamp01((Time.time - s_todT0) / 6f); t = t * t * (3f - 2f * t);
            e.m_debugTime = Mathf.Repeat(Mathf.LerpAngle(s_todFrom * 360f, s_tod * 360f, t) / 360f, 1f); e.m_debugTimeOfDay = true; s_todOn = true;
        }

        // ------------------------------------------------------------------------------- Sitzplatz (16.12. abends)
        // s|x|y|z: der Server hat dich auf deinen festen Platz in den Sitzraengen gesetzt - angekommen: hinsetzen (Sitz-Emote)
        // 19.12. (Generalprobe: "die Spieler sollen gelockt im Sitzen sein, sonst rennen alle durch die Gegend"): s|x|y|z|sekunden -
        // sobald du sitzt, bleibst du fuer so viele Sekunden sitzen (umschauen geht, laufen/springen/angreifen nicht). Die Sperre endet von
        // selbst: Zeit um, du bist nicht mehr am Platz (ein Spiel hat dich wegteleportiert), du bekommst Ausruestung, tot, oder s|free.
        private static Vector3 s_seat; private static float s_seatUntil, s_seatNext, s_lockSecs, s_lockUntil; private static bool s_lockOn; public static int Seated, SeatLocks, SeatFrees;
        public static bool SeatLocked => s_lockOn;
        public static void SeatAt(Vector3 p, float lockSecs = 0f)
        {
            if (s_lockOn) SeatFree("neuer Platz");
            s_seat = p; s_seatUntil = Time.time + 25f; s_seatNext = Time.time + 1.2f; s_lockSecs = Mathf.Clamp(lockSecs, 0f, 900f);
        }
        public static void SeatFree(string why)
        {
            s_lockSecs = 0f; if (!s_lockOn) return;
            s_lockOn = false; SeatFrees++; CrowdPlugin.Log.LogInfo("Event-Show: Sitzplatz-Sperre aus (" + why + ")");
        }
        private static void SeatTick()
        {
            if (s_lockOn)
            {
                if (Time.time < s_seatNext) return; s_seatNext = Time.time + 0.4f;
                var me = Player.m_localPlayer;
                if (me == null || me.IsDead()) { SeatFree("nicht mehr da"); return; }
                if (Time.time > s_lockUntil) { SeatFree("Zeit um"); return; }
                if (me.IsTeleporting()) return;
                Vector3 dl = me.transform.position - s_seat; dl.y = 0f;
                if (dl.magnitude > 5f) { SeatFree("nicht mehr am Platz"); return; }
                try { if (!me.InEmote()) me.StartEmote("sit", false); } catch { }
                return;
            }
            if (s_seatUntil <= 0f) return;
            if (Time.time > s_seatUntil) { s_seatUntil = 0f; return; }
            if (Time.time < s_seatNext) return; s_seatNext = Time.time + 0.4f;
            var pl = Player.m_localPlayer; if (pl == null || pl.IsTeleporting()) return;
            Vector3 d = pl.transform.position - s_seat; d.y = 0f;
            if (d.magnitude > 2.5f || Mathf.Abs(pl.transform.position.y - s_seat.y) > 1.6f) return;
            bool sits = false; try { sits = pl.IsSitting(); } catch { }      // sitzt schon (zweites Sammeln): StartEmote gibt dann false zurueck
            if (sits || pl.StartEmote("sit", false))
            {
                s_seatUntil = 0f; Seated++;
                bool mv0 = true; System.Reflection.MethodInfo mi = null; PlayerController pc = null;
                try { pc = pl.GetComponent<PlayerController>(); mi = HarmonyLib.AccessTools.Method(typeof(PlayerController), "TakeInput"); if (pc != null && mi != null) mv0 = (bool)mi.Invoke(pc, new object[] { false }); } catch { }
                if (s_lockSecs > 0f) { s_lockOn = true; s_lockUntil = Time.time + s_lockSecs; SeatLocks++; }
                try { if (s_lockOn && pc != null && mi != null) CrowdPlugin.Log.LogInfo("Event-Show: Sitzplatz-Sperre an - bewegen vorher " + mv0 + ", jetzt " + mi.Invoke(pc, new object[] { false }) + ", umschauen " + mi.Invoke(pc, new object[] { true })); } catch { }
                CrowdPlugin.Log.LogInfo("Event-Show: auf dem Sitzplatz hingesetzt" + (s_lockOn ? " (bleibt sitzen, " + s_lockSecs.ToString("0") + " s)" : ""));
            }
        }

        // ------------------------------------------------------------------------------- Feuerwerk
        private static List<EffectList> s_fx; public static float FireVol = 0.25f; public static int FireQuiet;
        private static void LoadFx()
        {
            s_fx = new List<EffectList>();
            try
            {
                if (ZNetScene.instance == null) return;
                foreach (var go in ZNetScene.instance.m_prefabs)
                {
                    var fp = go != null ? go.GetComponent<Fireplace>() : null;
                    if (fp == null || fp.m_fireworkItemList == null || fp.m_fireworkItemList.Length == 0) continue;
                    foreach (var it in fp.m_fireworkItemList) if (it.m_fireworksEffects != null && it.m_fireworksEffects.HasEffects()) s_fx.Add(it.m_fireworksEffects);
                    if (s_fx.Count > 0) { CrowdPlugin.Log.LogInfo("Feuerwerk: " + s_fx.Count + " Sorten aus " + go.name); break; }
                }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Feuerwerk: " + e.Message); }
        }
        public static void Fire(Vector3 c, int n, float spread, float secs)
        {
            if (s_fx == null || s_fx.Count == 0) LoadFx();
            if (s_fx.Count == 0 || FeatUi.I == null) return;
            FeatUi.I.StartCoroutine(FireRun(c, Mathf.Clamp(n, 1, 120), Mathf.Clamp(spread, 0f, 200f), Mathf.Clamp(secs, 0f, 60f)));
            CrowdPlugin.Log.LogInfo("Feuerwerk: " + n + " Raketen, Lautstaerke " + FireVol.ToString("0.00") + " (bisher " + FireQuiet + " Klangquellen leiser gestellt)");
        }
        private static IEnumerator FireRun(Vector3 c, int n, float spread, float secs)
        {
            var rnd = new System.Random(Environment.TickCount);
            float gap = n > 1 ? secs / n : 0f;
            for (int i = 0; i < n; i++)
            {
                float a = (float)rnd.NextDouble() * 6.2832f, r = spread * Mathf.Sqrt((float)rnd.NextDouble());
                var p = c + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                float y = 30f; try { if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(p, out float gh)) y = gh; } catch { }
                p.y = y + 0.5f;
                var rot = Quaternion.Euler((float)rnd.NextDouble() * 10f - 5f, (float)rnd.NextDouble() * 360f, (float)rnd.NextDouble() * 10f - 5f);
                try
                {
                    // 19.12.: "die Feuerwerke sind viel zu laut" - jede Rakete leiser (Start und Knall)
                    var made = s_fx[rnd.Next(s_fx.Count)].Create(p, rot); Rockets++;
                    if (made != null) foreach (var go in made)
                    {
                        if (go == null) continue;
                        foreach (var z in go.GetComponentsInChildren<ZSFX>(true)) { z.SetVolumeModifier(FireVol); FireQuiet++; }
                        foreach (var au in go.GetComponentsInChildren<AudioSource>(true)) if (au.GetComponent<ZSFX>() == null) { au.volume *= FireVol; FireQuiet++; }
                    }
                }
                catch { }
                if (gap > 0f) yield return new WaitForSeconds(gap * (0.5f + (float)rnd.NextDouble()));
            }
        }

        // ------------------------------------------------------------------------------- Wegweiser
        private class Guide
        {
            public string Id, Label, Kind; public Vector3 Pos; public Color Col; public float R; public LineRenderer Ring; public float RingAt; public Vector3 LogAt;
            public GameObject Go; public LineRenderer Beam; public RectTransform Ui; public TextMeshProUGUI Text; public CanvasGroup Cg; public Image Arrow;
            public void Kill() { if (Go != null) UnityEngine.Object.Destroy(Go); if (Ui != null) UnityEngine.Object.Destroy(Ui.gameObject); }
        }
        private static readonly Dictionary<string, Guide> s_guides = new Dictionary<string, Guide>();
        private static Material s_mat;
        private static Color KindColor(string k)
        {
            switch (k)
            {
                case "walls": return new Color(0.95f, 0.78f, 0.3f);
                case "build": return new Color(0.45f, 0.82f, 0.95f);
                case "cup": case "raid": return new Color(0.95f, 0.4f, 0.3f);
                case "stage": return new Color(1f, 0.92f, 0.75f);
                default: return new Color(1f, 0.84f, 0.42f);
            }
        }
        private static void SetGuide(string id, Vector3 pos, string label, string kind, float radius)
        {
            FeatUi.Ensure();
            bool isNew = !s_guides.TryGetValue(id, out var g);
            if (isNew) { g = new Guide { Id = id }; s_guides[id] = g; Guides++; }
            bool say = isNew || g.Label != label || (g.LogAt - pos).magnitude > 25f; if (say) g.LogAt = pos; GuideUpdates++;
            g.Pos = pos; g.Label = label; g.Kind = kind; g.Col = KindColor(kind); g.R = radius; g.RingAt = 0f;
            if (g.Go == null)
            {
                g.Go = new GameObject("VastheimGuide_" + id); UnityEngine.Object.DontDestroyOnLoad(g.Go);
                if (s_mat == null) s_mat = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("Legacy Shaders/Particles/Additive"));
                g.Beam = g.Go.AddComponent<LineRenderer>(); g.Beam.material = s_mat; g.Beam.positionCount = 2; g.Beam.useWorldSpace = true;
                g.Beam.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; g.Beam.receiveShadows = false;
            }
            if (g.R > 0f && g.Ring == null)
            {
                var rg = new GameObject("Ring"); rg.transform.SetParent(g.Go.transform, false);
                g.Ring = rg.AddComponent<LineRenderer>(); g.Ring.material = s_mat; g.Ring.useWorldSpace = true; g.Ring.loop = true; g.Ring.positionCount = 128;
                g.Ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; g.Ring.receiveShadows = false; g.Ring.startWidth = g.Ring.endWidth = 0.45f;
            }
            if (g.Ui == null && FeatUi.I != null)
            {
                g.Ui = VastUI.Rect(FeatUi.I.transform, "Guide", new Vector2(0, 0), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(360, 80));
                g.Cg = g.Ui.gameObject.AddComponent<CanvasGroup>();
                var sh = VastUI.Rect(g.Ui, "Shade", new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f), new Vector2(0, 46), new Vector2(330, 120));
                VastUI.Img(sh, VastUI.Glow, new Color(0, 0, 0, 0.6f), false);
                var ar = VastUI.Rect(g.Ui, "Arrow", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(22, 22));
                g.Arrow = VastUI.Img(ar, VastUI.Dot, Color.white, false);
                g.Text = VastUI.Label(g.Ui, "T", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 24), new Vector2(360, 56), "", 27, Color.white, true);
                g.Text.enableWordWrapping = false; VastUI.Outline(g.Text, 0.25f, new Color(0, 0, 0, 0.95f));
            }
            if (say) CrowdPlugin.Log.LogInfo("Wegweiser " + id + ": " + label + " bei " + pos.x.ToString("0") + "," + pos.z.ToString("0"));      // 19.12.: wandernde Wegweiser (Konvoi) nicht bei jedem Schritt mitschreiben
        }
        public static void Tick(bool visible)
        {
            try { TodTick(); } catch { }
            try { SeatTick(); } catch { }
            if (s_guides.Count == 0) return;
            var camT = GameCamera.instance != null ? GameCamera.instance.transform : null;
            var cam = camT != null ? camT.GetComponent<Camera>() : null;
            if (cam == null) cam = Camera.main;
            if (cam == null) return;
            float scale = FeatUi.I != null ? Mathf.Max(0.01f, FeatUi.I.GetComponent<Canvas>().scaleFactor) : 1f;
            foreach (var g in s_guides.Values)
            {
                float y0 = 30f; try { if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(g.Pos, out float gh)) y0 = gh; } catch { }
                var foot = new Vector3(g.Pos.x, y0, g.Pos.z);
                float dist = Vector3.Distance(cam.transform.position, foot);
                float w = Mathf.Max(1.2f, dist * 0.006f);
                float near = Mathf.Clamp01((dist - 30f) / 80f);       // nah verblassen
                float pulse = 0.8f + 0.2f * Mathf.Sin(Time.time * 1.7f + g.Id.GetHashCode() * 0.01f);
                g.Beam.enabled = near > 0.02f;
                g.Beam.startWidth = w; g.Beam.endWidth = w * 0.5f;
                g.Beam.SetPosition(0, foot); g.Beam.SetPosition(1, foot + Vector3.up * (320f + dist * 0.12f));
                g.Beam.startColor = new Color(g.Col.r, g.Col.g, g.Col.b, 0.75f * near * pulse); g.Beam.endColor = new Color(g.Col.r, g.Col.g, g.Col.b, 0f);
                if (g.Ring != null)
                {
                    // Bodenring: Hoehen neu holen, solange das Gelaende noch laedt
                    if (Time.time >= g.RingAt) { g.RingAt = Time.time + 2f; for (int i = 0; i < 128; i++) { float an = i / 128f * 6.2832f; var p = g.Pos + new Vector3(Mathf.Cos(an) * g.R, 0f, Mathf.Sin(an) * g.R); float gy = y0; try { if (ZoneSystem.instance.GetGroundHeight(p, out float h2)) gy = h2; } catch { } p.y = gy + 0.35f; g.Ring.SetPosition(i, p); } }
                    float rp = 0.65f + 0.35f * Mathf.Sin(Time.time * 2.2f);
                    g.Ring.startColor = g.Ring.endColor = new Color(g.Col.r, g.Col.g, g.Col.b, 0.85f * rp);
                }
                if (g.Ui == null) continue;
                // Wegweiser: ueber der Saeule, am Rand festgehalten
                Vector3 sp = cam.WorldToScreenPoint(foot + Vector3.up * 40f);
                bool behind = sp.z < 0f;
                if (behind) { sp.x = Screen.width - sp.x; sp.y = 0f; }
                float m = 60f * scale;
                sp.x = Mathf.Clamp(sp.x, m * 2.5f, Screen.width - m * 2.5f);
                sp.y = Mathf.Clamp(sp.y, m * 1.2f, Screen.height - m * 2.2f);
                g.Ui.anchoredPosition = new Vector2(sp.x / scale, sp.y / scale);
                string d = dist < 1000f ? dist.ToString("0", CI) + " m" : (dist / 1000f).ToString("0.0", CI) + " km";
                // 19.12.: Spiel-Ziele (Konvoi, Base, Insel) gross und hell - im Wald war der Wegweiser kaum zu sehen
                bool big = g.Kind == "raid" || g.Kind == "iron";
                var tc = big ? Color.Lerp(g.Col, Color.white, 0.35f) : g.Col;
                g.Text.text = (big ? "<size=38>" : "") + "<color=#" + ColorUtility.ToHtmlStringRGB(tc) + ">" + g.Label.ToUpperInvariant() + "</color>" + (big ? "</size>" : "")
                    + "\n<size=" + (big ? "26" : "19") + "><color=#E9E3D6>" + d + "</color></size>";
                g.Arrow.color = new Color(tc.r, tc.g, tc.b, 0.95f);
                g.Arrow.rectTransform.localScale = Vector3.one * (big ? 1.6f + 0.3f * Mathf.Sin(Time.time * 5f) : 1f);
                g.Cg.alpha = visible ? (dist < 40f ? Mathf.Clamp01((dist - 15f) / 25f) : 1f) : 0f;
            }
        }

        // ------------------------------------------------------------------------------- Blitz (Odin sagt)
        public static int Bolts;
        private static GameObject s_boltFx, s_boltSfx; private static bool s_boltLooked;
        private static void FindBoltFx()
        {
            s_boltLooked = true;
            if (ZNetScene.instance == null) return;
            var names = new List<string>();
            foreach (var go in ZNetScene.instance.m_prefabs)
            {
                if (go == null) continue; string n = go.name.ToLowerInvariant();
                if (!(n.Contains("lightning") || n.Contains("thunder"))) continue;
                names.Add(go.name);
                if (go.GetComponent<ZNetView>() != null || go.GetComponentInChildren<Aoe>() != null) continue;
                if (s_boltSfx == null && n.StartsWith("sfx_")) s_boltSfx = go;
                else if (s_boltFx == null && (n.StartsWith("fx_") || n.StartsWith("vfx_"))) s_boltFx = go;
            }
            CrowdPlugin.Log.LogInfo("Blitz: Vorlagen " + string.Join(", ", names.ToArray()) + " -> Effekt " + (s_boltFx ? s_boltFx.name : "-") + ", Ton " + (s_boltSfx ? s_boltSfx.name : "-"));
        }
        public static void Bolt(Vector3 at)
        {
            if (!s_boltLooked) FindBoltFx();
            Bolts++;
            try { if (s_boltFx != null) UnityEngine.Object.Instantiate(s_boltFx, at, Quaternion.identity); } catch { }
            try { if (s_boltSfx != null) UnityEngine.Object.Instantiate(s_boltSfx, at, Quaternion.identity); } catch { }
            if (FeatUi.I != null) FeatUi.I.StartCoroutine(BoltRun(at));
        }
        private static IEnumerator BoltRun(Vector3 at)
        {
            if (s_mat == null) s_mat = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("Legacy Shaders/Particles/Additive"));
            var go = new GameObject("VastheimBolt");
            var lr = go.AddComponent<LineRenderer>(); lr.material = s_mat; lr.useWorldSpace = true; lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; lr.receiveShadows = false;
            var lg = new GameObject("L"); lg.transform.SetParent(go.transform, false); lg.transform.position = at + Vector3.up * 3f;
            var li = lg.AddComponent<Light>(); li.type = LightType.Point; li.color = new Color(0.75f, 0.85f, 1f); li.range = 35f; li.shadows = LightShadows.None;
            var rnd = new System.Random(Environment.TickCount);
            float t0 = Time.time, dur = 0.55f;
            int seg = 18; var pts = new Vector3[seg];
            while (Time.time - t0 < dur)
            {
                float u = (Time.time - t0) / dur;
                // alle 60 ms neu verzweigen (Flackern)
                for (int i = 0; i < seg; i++)
                {
                    float k = i / (float)(seg - 1);
                    float j = i == 0 || i == seg - 1 ? 0f : 2.2f * (1f - k * 0.6f);
                    pts[i] = at + new Vector3(((float)rnd.NextDouble() - 0.5f) * j, (1f - k) * 70f + 0.2f, ((float)rnd.NextDouble() - 0.5f) * j);
                }
                lr.positionCount = seg; lr.SetPositions(pts);
                float a = (u < 0.15f ? 1f : (1f - u)) * (0.6f + 0.4f * (float)rnd.NextDouble());
                lr.startWidth = 0.9f; lr.endWidth = 0.35f;
                lr.startColor = new Color(0.8f, 0.9f, 1f, a); lr.endColor = new Color(1f, 1f, 1f, a);
                li.intensity = 9f * a;
                yield return new WaitForSeconds(0.06f);
            }
            UnityEngine.Object.Destroy(go);
        }

        // ------------------------------------------------------------------------------- Musik
        public static void Music(string name)
        {
            try
            {
                if (MusicMan.instance == null) return;
                if (s_names == null) { var l = new List<string>(); foreach (var m in MusicMan.instance.m_music) if (m != null) l.Add(m.m_name); s_names = string.Join(", ", l.ToArray()); CrowdPlugin.Log.LogInfo("Musik vorhanden: " + s_names); }
                if (name == "stop") { MusicMan.instance.TriggerMusic(""); CrowdPlugin.Log.LogInfo("Musik: aus"); return; }
                MusicMan.instance.TriggerMusic(name); Musics++;
                CrowdPlugin.Log.LogInfo("Musik: " + name);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Musik: " + e.Message); }
        }
        private static string s_names;
    }

    // 16.12. abends: Gastgeber-Figur auf der Buehne (Server-Objekt ohne Besitzer). Valheim versteckt Figuren ohne Besitzer jedes Mal in
    // Character.CustomFixedUpdate (SetVisible(HasOwner) -> LOD-Bezugspunkt ins Nirgendwo) - fuer die Figur danach wieder sichtbar schalten.
    [HarmonyLib.HarmonyPatch(typeof(Humanoid), "CustomFixedUpdate")]
    internal static class FigureVisPatch
    {
        internal static readonly HashSet<Character> Figs = new HashSet<Character>();
        private static readonly int k_figMark = "vh_figure".GetStableHashCode(), k_player = "Player".GetStableHashCode();
        private static readonly System.Reflection.MethodInfo m_setVis = HarmonyLib.AccessTools.Method(typeof(Character), "SetVisible");
        private static readonly object[] s_true = { true };
        private static readonly int k_noSmoke = "vh_nosmoke".GetStableHashCode();
        public static int SmokeOff;
        public static void OnCreated(ZDO zdo, GameObject go)
        {
            if (zdo == null || go == null) return;
            // 16.12. abends: Buehnen-Feuer ohne Rauch (die Rauchwolken lagen vor der Leinwand)
            if (zdo.GetBool(k_noSmoke))
            {
                foreach (var sp in go.GetComponentsInChildren<SmokeSpawner>(true)) { sp.enabled = false; SmokeOff++; }
                foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
                    if (ps.name.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) >= 0) { var em = ps.emission; em.enabled = false; ps.Clear(); }
                return;
            }
            if (zdo.GetPrefab() != k_player || !zdo.GetBool(k_figMark)) return;
            var ch = go.GetComponent<Character>(); if (ch == null) return;
            Figs.RemoveWhere(c => c == null); Figs.Add(ch);
            CrowdPlugin.Log.LogInfo("Event-Show: Gastgeber-Figur '" + zdo.GetString("playerName") + "' auf der Buehne");
        }
        private static void Postfix(Humanoid __instance)
        {
            if (Figs.Count == 0 || !Figs.Contains(__instance)) return;
            try { m_setVis.Invoke(__instance, s_true); } catch { }
        }
    }
}
