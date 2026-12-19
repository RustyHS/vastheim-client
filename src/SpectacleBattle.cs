using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RustyCrowd
{
    // 17.12. RAGNAROK-Bosskampf im Client: Odin + sein Wolf gegen Moder, das Publikum schiesst mit.
    //   x|path|id|sek|x,y,z;x,y,z;...            Flugbahn (Spline ab der aktuellen Position, schaut in Flugrichtung)
    //   x|leap|id|sek|ziel|bogen                   Sprung (ziel = x,y,z oder @riese[,dx,dy,dz])
    //   x|fall|id|sek|x,y,z                        Todessturz mit Aufschlag (Krater, Staub, Feuer, Beben)
    //   x|face|id|ziel-id|sek                      dreht sich zum anderen Riesen
    //   x|zap|von-id|zu-id|sek|r,g,b               Blitzkette aus Odins Stab
    //   x|breath|von-id|zu-id|sek                  Eisatem (Strahl + Eisbrocken + Einschlaege)
    //   x|spear|von-id|zu-id|sek|prefab|groesse    Gungnir: Speer fliegt, schlaegt ein, steckt fest
    //   x|slow|faktor|sek                          Zeitlupe fuer alle Riesen/Effekte (Ton leiser)
    //   x|flash|r,g,b|sek                          Bildschirm blitzt
    //   x|boss|id|titel|hp                         Boss-Balken (hp < 0 = weg); Treffer: Angriff, waehrend man auf den Boss zielt
    //   x|nopvp|1|0                                kein Schaden von anderen Spielern (Massenschiessen im Theater)
    //   x|hitfx|id                                 kleiner Treffer-Effekt am Riesen (Treffer der anderen)
    public partial class SpectacleFx
    {
        private static int s_battleErr;
        // ------------------------------------------------------------------------------------ Effekt-Uhr (Zeitlupe)
        private float m_ft, m_scale = 1f, m_scaleTarget = 1f, m_slowUntil; private bool m_volTouched;
        private void ClockTick()
        {
            float now = Time.time;
            if (m_slowUntil > 0f && now >= m_slowUntil) { m_scaleTarget = 1f; m_slowUntil = 0f; }
            m_scale = Mathf.MoveTowards(m_scale, m_scaleTarget, Time.deltaTime * (m_scaleTarget < m_scale ? 6f : 1.6f));
            m_ft += Time.deltaTime * m_scale;
            foreach (var g in m_g.Values) if (g.An != null) g.An.speed = m_scale;
            if (m_scale < 0.999f || m_volTouched)
            {
                try { AudioListener.volume = Mathf.Lerp(0.3f, 1f, Mathf.InverseLerp(0.12f, 1f, m_scale)); } catch { }
                m_volTouched = m_scale < 0.999f;
            }
        }

        // ------------------------------------------------------------------------------------ Anker an den Riesen
        private static void Measure(Giant g)
        {
            bool any = false; Bounds b = new Bounds(g.Go.transform.position, Vector3.one);
            foreach (var r in g.Go.GetComponentsInChildren<Renderer>(true)) { if (r is ParticleSystemRenderer) continue; if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
            g.LocalCenter = g.Go.transform.InverseTransformPoint(b.center); g.Ext = b.extents;
        }
        private static Vector3 Center(Giant g) => g.Go.transform.TransformPoint(g.LocalCenter);
        // Kopf/Stab-Hand: oberes Drittel, etwas nach vorn
        private static Vector3 Head(Giant g) => Center(g) + Vector3.up * g.Ext.y * 0.55f + g.Go.transform.forward * Mathf.Max(g.Ext.x, g.Ext.z) * 0.3f;
        private Giant G(string id) => id != null && m_g.TryGetValue(id.TrimStart('@'), out var g) && g.Go != null ? g : null;
        private Vector3 Target(string s)
        {
            if (s.StartsWith("@"))
            {
                var q = s.Substring(1).Split(','); var g = G(q[0]); if (g == null) return Vector3.zero;
                var p = Center(g);
                if (q.Length >= 4) p += new Vector3(Fl(q[1]), Fl(q[2]), Fl(q[3]));
                return p;
            }
            var v = s.Split(','); return v.Length >= 3 ? new Vector3(Fl(v[0]), Fl(v[1]), Fl(v[2])) : Vector3.zero;
        }
        private static float Fl(string s) => float.TryParse(s, NumberStyles.Float, CI, out float v) ? v : 0f;

        // ------------------------------------------------------------------------------------ Bewegungen
        private static Vector3 CR(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t) { float t2 = t * t, t3 = t2 * t; return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3); }
        private static Vector3 PathAt(List<Vector3> P, float u)
        {
            int n = P.Count; if (n == 1) return P[0];
            float f = Mathf.Clamp01(u) * (n - 1); int i = Mathf.Min((int)f, n - 2); float t = f - i;
            return CR(P[Mathf.Max(i - 1, 0)], P[i], P[i + 1], P[Mathf.Min(i + 2, n - 1)], t);
        }
        private readonly Dictionary<Giant, string> m_leapTarget = new Dictionary<Giant, string>();
        private readonly Dictionary<Giant, bool> m_landing = new Dictionary<Giant, bool>(), m_leapGround = new Dictionary<Giant, bool>();
        private bool MoveSpecial(Giant g, float ft)
        {
            var tr = g.Go.transform;
            if (g.Fall)
            {
                float u = Mathf.Clamp01((ft - g.FT0) / g.FDur);
                float h = 1f - (1f - u) * (1f - u);
                var p = new Vector3(Mathf.Lerp(g.F0.x, g.F1.x, h), Mathf.Lerp(g.F0.y, g.F1.y, u * u), Mathf.Lerp(g.F0.z, g.F1.z, h));
                var dir = g.F1 - g.F0; dir.y = 0f; if (dir.sqrMagnitude < 1f) dir = tr.forward;
                tr.position = p;
                tr.rotation = Quaternion.LookRotation(dir.normalized) * Quaternion.Euler(u * 18f, 0f, -u * 55f);
                if (u >= 1f && !g.Crashed) { g.Crashed = true; Crash(g, g.F1); }
                return true;
            }
            if (g.Leap)
            {
                float u = Mathf.Clamp01((ft - g.LT0) / g.LDur);
                if (m_leapTarget.TryGetValue(g, out var lt))
                {
                    var tg = G(lt);
                    if (tg != null)
                    {
                        var tc = Center(tg);
                        if (m_leapGround.ContainsKey(g))
                        {
                            var fl = g.L0 - tc; fl.y = 0f; fl = fl.sqrMagnitude > 1f ? fl.normalized : -tg.Go.transform.forward;
                            var at = tc + fl * (Mathf.Min(tg.Ext.x, tg.Ext.z) * 0.9f + Mathf.Min(g.Ext.x, g.Ext.z) * 0.5f);
                            at.y = tg.Go.transform.position.y; if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(at, out float agh)) at.y = agh;
                            g.L1 = at;
                        }
                        else g.L1 = tc - Vector3.up * g.Ext.y * 0.55f - (tc - g.L0).normalized * Mathf.Max(tg.Ext.x, tg.Ext.z) * 0.15f;
                    }
                }
                tr.position = Vector3.Lerp(g.L0, g.L1, u) + Vector3.up * g.LArc * 4f * u * (1f - u);
                var d = g.L1 - g.L0; d.y = 0f; if (d.sqrMagnitude > 1f) tr.rotation = Quaternion.Slerp(tr.rotation, Quaternion.LookRotation(d.normalized), Time.deltaTime * 6f);
                if (u >= 1f)
                {
                    g.Leap = false; g.From = g.To = g.L1; g.Dur = 0f;
                    if (m_leapTarget.TryGetValue(g, out var lt2)) { m_leapTarget.Remove(g); m_leapGround.Remove(g); var tg = G(lt2); if (tg != null) Bite(g, tg); }
                    float gh = g.L1.y; bool ground = ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(g.L1, out gh) && g.L1.y - gh < 12f;
                    if (ground) { PlayFx("fx_goblinbrute_groundslam", g.L1, g.LArc > 50f ? 16f : 9f, false); if (g.LArc > 50f) { PlayFx("fx_dragon_land", g.L1, 10f, false); PlayFx("sfx_frozenking_doubleslam_explosion", Vector3.zero, 1f, true); } PlayFx("sfx_gameltroll_stomp_attack_impact", Vector3.zero, 1f, true); if (GameCamera.instance != null) GameCamera.instance.AddShake(g.L1, 400f, 2f, false); }
                }
                return true;
            }
            if (g.Path != null)
            {
                float u = Mathf.Clamp01((ft - g.PT0) / g.PDur);
                var p = PathAt(g.Path, u); var ahead = PathAt(g.Path, Mathf.Min(1f, u + 0.015f)) - p;
                tr.position = p;
                if (ahead.sqrMagnitude > 0.01f)
                {
                    var flat = ahead; flat.y = 0f;
                    var look = Quaternion.LookRotation(ahead.normalized);
                    float turn = Vector3.SignedAngle(tr.forward, flat.sqrMagnitude > 0.01f ? flat.normalized : tr.forward, Vector3.up);
                    tr.rotation = Quaternion.Slerp(tr.rotation, look * Quaternion.Euler(0f, 0f, Mathf.Clamp(-turn * 1.5f, -35f, 35f)), Time.deltaTime * 3f);
                }
                if (u >= 1f)
                {
                    g.Path = null; g.From = g.To = p; g.Dur = 0f;
                    if (m_landing.Remove(g))
                    {
                        // Aufsetzen am Boden: aufrecht, Staub, Beben
                        var fw = tr.forward; fw.y = 0f; if (fw.sqrMagnitude > 0.01f) tr.rotation = Quaternion.LookRotation(fw.normalized);
                        PlayFx("fx_dragon_land", p, 14f, false); PlayFx("fx_goblinbrute_groundslam", p, 12f, false); PlayFx("sfx_frozenking_doubleslam_explosion", Vector3.zero, 1f, true);
                        if (GameCamera.instance != null) GameCamera.instance.AddShake(p, 3000f, 3f, false);
                    }
                }
                return true;
            }
            return false;
        }
        private void StartFall(Giant g, Vector3 to, float secs)
        {
            SetBool(g, "flying", false); SetBool(g, "dead", true);
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(to, out float gh)) to.y = gh - 3f;
            g.Orbit = false; g.Dur = 0f; g.Path = null; g.Leap = false; g.Fall = true; g.Crashed = false;
            g.F0 = g.Go.transform.position; g.F1 = to; g.FT0 = m_ft; g.FDur = secs;
            PlayFx("sfx_dragon_death", Vector3.zero, 1f, true);
            // brennt im Fallen
            for (int i = 0; i < 3; i++) { var fire = SpawnVisual("fx_fenring_flames", Center(g), Quaternion.identity, 7f); if (fire != null) { fire.transform.SetParent(g.Go.transform, true); fire.transform.position = Center(g) + UnityEngine.Random.insideUnitSphere * Mathf.Min(g.Ext.x, g.Ext.y) * 0.4f; } }
            CrowdPlugin.Log.LogInfo("Live-Event: " + g.Id + " stuerzt ab");
        }
        // Wolf erwischt den Drachen: Biss, Funken, Schrei
        private void Bite(Giant w, Giant d)
        {
            Trig(w, "attack_claw0", "attack1", "attack_claw1");
            var c = Center(d);
            PlayFx("fx_himminafl_hit", c, 9f, false); PlayFx("fx_fenring_icenova", c, 5f, false); PlayFx("fx_iceshard_hit", c, 6f, false); PlayFx("sfx_fenring_claw_hit", Vector3.zero, 1f, true);
            PlayFx("sfx_dragon_hurt", Vector3.zero, 1f, true); PlayFx("sfx_fenring_alerted", Vector3.zero, 1f, true);
            Trig(d, "attack_taunt");
            if (GameCamera.instance != null) GameCamera.instance.AddShake(c, 1500f, 2.2f, false);
            Flash(new Color(0.85f, 0.95f, 1f), 0.3f, 0.3f);
        }
        // Schlag/Biss zwischen zwei Riesen (Bodenkampf): Animation, Treffer zwischen beiden, Beben
        private void Strike(Giant a, Giant t, string anim)
        {
            if (anim.Length > 0) Trig(a, anim); else Trig(a, "attack_claw0", "attack_claw1", "attack_bite", "attack1");
            StartCoroutine(Later(0.35f, () =>
            {
                if (a.Go == null || t.Go == null) return;
                var ca = Center(a); var ct = Center(t); var hit = Vector3.Lerp(ct, ca, 0.35f);
                PlayFx("fx_himminafl_hit", hit, 7f, false);
                float hgh; if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(hit, out hgh) && hit.y - hgh < 40f) PlayFx("fx_goblinbrute_groundslam", new Vector3(hit.x, hgh, hit.z), 8f, false);
                PlayFx(a.Id == "dragon" ? "sfx_dragon_melee_hit" : "sfx_fenring_claw_hit", Vector3.zero, 1f, true);
                PlayFx(t.Id == "dragon" ? "sfx_dragon_hurt" : "sfx_fenring_alerted", Vector3.zero, 1f, true);
                Trig(t, "attack_taunt");
                if (GameCamera.instance != null) GameCamera.instance.AddShake(hit, 2000f, 2.4f, false);
            }));
        }
        private void FaceTick(Giant g, float now)
        {
            if (g.FaceId.Length == 0 || now > g.FaceUntil || g.Orbit || g.Path != null || g.Leap || g.Fall) return;
            var t = G(g.FaceId); if (t == null) return;
            var d = Center(t) - g.Go.transform.position; d.y = 0f; if (d.sqrMagnitude < 1f) return;
            g.Go.transform.rotation = Quaternion.Slerp(g.Go.transform.rotation, Quaternion.LookRotation(d.normalized), Time.deltaTime * 1.5f);
        }
        private static void Trig(Giant g, params string[] names)
        {
            if (g == null || g.An == null) return;
            foreach (var n in names) foreach (var ap in g.An.parameters) if (ap.name == n && ap.type == AnimatorControllerParameterType.Trigger) { g.An.SetTrigger(n); return; }
        }
        private static void SetBool(Giant g, string n, bool v) { if (g == null || g.An == null) return; foreach (var ap in g.An.parameters) if (ap.name == n && ap.type == AnimatorControllerParameterType.Bool) g.An.SetBool(n, v); }

        // ------------------------------------------------------------------------------------ Befehle
        private void BattleCmd(string[] f)
        {
            switch (f[1])
            {
                case "path":
                    {
                        var g = G(f[2]); if (g == null) return;
                        var pts = new List<Vector3> { g.Go.transform.position };
                        foreach (var t in (f.Length > 4 ? f[4] : "").Split(';')) { if (t.Length == 0) continue; var v = Target(t); if (v != Vector3.zero) pts.Add(v); }
                        bool land = f.Length > 5 && f[5] == "g";
                        if (land && pts.Count > 1 && ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(pts[pts.Count - 1], out float pgh)) { var lp = pts[pts.Count - 1]; lp.y = pgh; pts[pts.Count - 1] = lp; }
                        g.Orbit = false; g.Dur = 0f; g.Leap = false; g.Path = pts; g.PT0 = m_ft; g.PDur = Mathf.Max(0.2f, F(f, 3));
                        if (land) m_landing[g] = true; else m_landing.Remove(g);
                        return;
                    }
                case "leap":
                    {
                        var g = G(f[2]); if (g == null) return;
                        var to = Target(f.Length > 4 ? f[4] : ""); if (to == Vector3.zero) return;
                        // auf einen Riesen zu: mit den Fuessen auf Hoehe von dessen Mitte landen (Pivot der Modelle = Fuesse)
                        if (f.Length > 6 && f[6] == "g") m_leapGround[g] = true; else m_leapGround.Remove(g);
                        if (f[4].StartsWith("@")) m_leapTarget[g] = f[4].Substring(1).Split(',')[0];
                        else { m_leapTarget.Remove(g); if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(to, out float lgh) && to.y < lgh) to.y = lgh; }
                        g.Orbit = false; g.Dur = 0f; g.Path = null; g.Leap = true; g.L0 = g.Go.transform.position; g.L1 = to; g.LArc = F(f, 5); g.LT0 = m_ft; g.LDur = Mathf.Max(0.3f, F(f, 3));
                        Trig(g, "attack_jump", "jump", "attack1");
                        StartCoroutine(Later(g.LDur * 0.45f, () => Trig(g, "attack_claw0", "attack2", "attack_claw1")));
                        return;
                    }
                case "fall":
                    {
                        var g = G(f[2]); if (g == null) return;
                        SetBool(g, "flying", false); SetBool(g, "dead", true);
                        g.Orbit = false; g.Dur = 0f; g.Path = null; g.Leap = false; g.Fall = true; g.Crashed = false;
                        StartFall(g, Target(f.Length > 4 ? f[4] : ""), Mathf.Max(0.5f, F(f, 3)));
                        return;
                    }
                case "face": { var g = G(f[2]); if (g == null) return; g.FaceId = f.Length > 3 ? f[3] : ""; g.FaceUntil = Time.time + Mathf.Max(0.5f, F(f, 4)); return; }
                case "zap": Zap(f[2], f.Length > 3 ? f[3] : "", Mathf.Max(0.2f, F(f, 4)), f.Length > 5 ? Col(f[5]) : new Color(1f, 0.85f, 0.45f)); return;
                case "breath": Breath(f[2], f.Length > 3 ? f[3] : "", Mathf.Max(0.5f, F(f, 4))); return;
                case "spear": Spear(f[2], f.Length > 3 ? f[3] : "", Mathf.Max(0.3f, F(f, 4)), f.Length > 5 ? f[5] : "AtgeirHimminAfl", f.Length > 6 ? F(f, 6) : 40f, f.Length > 7 ? F(f, 7) : 0f, f.Length > 8 ? Target(f[8]) : Vector3.zero); return;
                case "volley": Volley(f.Length > 2 ? f[2] : "", f.Length > 3 ? f[3] : ""); return;
                case "strike": { var a1 = G(f[2]); var t1 = G(f.Length > 3 ? f[3] : ""); if (a1 != null && t1 != null) Strike(a1, t1, f.Length > 4 ? f[4] : ""); return; }
                case "banner": EnsureUi(); Banner(f.Length > 3 ? f[3] : "", f.Length > 4 ? f[4] : "", Mathf.Max(1f, F(f, 2)), 0f); return;
                case "slow": { float k = Mathf.Clamp(F(f, 2), 0.05f, 1f); m_scaleTarget = k; m_slowUntil = k < 1f ? Time.time + Mathf.Max(0.1f, F(f, 3)) : 0f; return; }
                case "flash": Flash(f.Length > 2 ? Col(f[2]) : Color.white, Mathf.Max(0.1f, F(f, 3)), f.Length > 4 ? F(f, 4) : 1f); return;
                case "topple": Topple(f); return;
                case "boss": Boss(f.Length > 2 ? f[2] : "", f.Length > 3 ? f[3] : "", F(f, 4)); return;
                case "nopvp": NoPvp = f.Length > 2 && f[2] == "1"; return;
                case "duel":
                    {
                        if (f.Length > 3 && long.TryParse(f[2], out long da) && long.TryParse(f[3], out long db)) { DuelA = da; DuelB = db; } else { DuelA = DuelB = 0; }
                        CrowdPlugin.Log.LogInfo("Live-Event: Duell " + (DuelA != 0 ? DuelA + " gegen " + DuelB : "vorbei"));
                        return;
                    }
                case "hitfx": { var g = G(f[2]); if (g != null && Time.time > m_nextRemoteHitFx) { m_nextRemoteHitFx = Time.time + 0.25f; var c = Center(g) + UnityEngine.Random.insideUnitSphere * Mathf.Min(g.Ext.x, g.Ext.y) * 0.5f; SmallFx("fx_chainlightning_hit", c, 5f); } return; }
            }
        }
        private float m_nextRemoteHitFx;
        private System.Collections.IEnumerator Later(float secs, Action a) { float t = 0f; while (t < secs) { t += Time.deltaTime * m_scale; yield return null; } try { a(); } catch { } }

        // ------------------------------------------------------------------------------------ Strahlen (Blitz, Eisatem)
        private class Beam { public GameObject Go; public LineRenderer L, L2; public Light Lt; public string A, B; public float Until, Next, Width; public Color C; public bool Ice; public float NextBall, NextHit; }
        private readonly List<Beam> m_beams = new List<Beam>();
        private static Material s_beamMat;
        private static Material BeamMat() { if (s_beamMat == null) s_beamMat = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("Legacy Shaders/Particles/Additive")); return s_beamMat; }
        private LineRenderer NewLine(GameObject parent, float w, Color c, int n)
        {
            var go = new GameObject("Line"); go.transform.SetParent(parent.transform, false);
            var l = go.AddComponent<LineRenderer>(); l.material = BeamMat(); l.positionCount = n; l.useWorldSpace = true; l.numCapVertices = 4;
            l.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; l.receiveShadows = false; l.startWidth = w; l.endWidth = w * 0.7f; l.startColor = c; l.endColor = c;
            return l;
        }
        private void Zap(string from, string to, float secs, Color c)
        {
            var a = G(from); var b = G(to); if (a == null || b == null) return;
            var go = new GameObject("VastheimZap");
            var bm = new Beam { Go = go, A = from, B = to, Until = Time.time + secs, C = c, Width = 3.2f };
            bm.L = NewLine(go, 3.2f, new Color(1f, 1f, 1f, 0.95f), 28); bm.L2 = NewLine(go, 7f, new Color(c.r, c.g, c.b, 0.45f), 28);
            var lg = new GameObject("Light"); lg.transform.SetParent(go.transform, false); bm.Lt = lg.AddComponent<Light>(); bm.Lt.type = LightType.Point; bm.Lt.color = c; bm.Lt.range = 220f; bm.Lt.intensity = 5f; bm.Lt.shadows = LightShadows.None;
            m_beams.Add(bm);
            PlayFx("sfx_staffthunderblood_thunder", Vector3.zero, 1f, true);
            PlayFx("fx_himminafl_hit", Center(b), 5f, false);
            Flash(new Color(1f, 0.92f, 0.7f), 0.25f, 0.22f);
            Trig(b, "attack_taunt");
            if (GameCamera.instance != null) GameCamera.instance.AddShake(Center(b), 600f, 1.2f, false);
        }
        private void Breath(string from, string to, float secs)
        {
            var a = G(from); var b = G(to); if (a == null || b == null) return;
            Trig(a, "attack_breath");
            PlayFx("sfx_dragon_coldbreath_start", Vector3.zero, 1f, true);
            var go = new GameObject("VastheimBreath");
            var bm = new Beam { Go = go, A = from, B = to, Until = Time.time + secs + 0.6f, Next = Time.time + 0.6f, C = new Color(0.55f, 0.85f, 1f), Width = 16f, Ice = true };
            bm.L = NewLine(go, 16f, new Color(0.75f, 0.92f, 1f, 0.55f), 20); bm.L2 = NewLine(go, 34f, new Color(0.4f, 0.75f, 1f, 0.22f), 20);
            bm.L.enabled = bm.L2.enabled = false;
            var lg = new GameObject("Light"); lg.transform.SetParent(go.transform, false); bm.Lt = lg.AddComponent<Light>(); bm.Lt.type = LightType.Point; bm.Lt.color = bm.C; bm.Lt.range = 180f; bm.Lt.intensity = 3f; bm.Lt.shadows = LightShadows.None;
            m_beams.Add(bm);
        }
        private void BeamTick(float now)
        {
            for (int i = m_beams.Count - 1; i >= 0; i--)
            {
                var bm = m_beams[i]; var a = G(bm.A); var b = G(bm.B);
                if (a == null || b == null || now > bm.Until) { if (bm.Go != null) Destroy(bm.Go); m_beams.RemoveAt(i); continue; }
                if (bm.Ice)
                {
                    if (now < bm.Next) continue;      // Atem holt Luft
                    bm.L.enabled = bm.L2.enabled = true;
                    var p0 = Head(a); var p1 = Center(b); var d = p1 - p0; var side = Vector3.Cross(d.normalized, Vector3.up);
                    for (int k = 0; k < bm.L.positionCount; k++)
                    {
                        float t = k / (float)(bm.L.positionCount - 1);
                        var w = side * Mathf.Sin(t * 9f + now * 7f) * 3f * t + Vector3.up * Mathf.Cos(t * 7f + now * 5f) * 2f * t;
                        bm.L.SetPosition(k, p0 + d * t + w); bm.L2.SetPosition(k, p0 + d * t + w * 1.6f);
                    }
                    bm.L.startWidth = 6f; bm.L.endWidth = 26f; bm.L2.startWidth = 14f; bm.L2.endWidth = 60f;
                    bm.Lt.transform.position = p1;
                    if (now >= bm.NextBall) { bm.NextBall = now + 0.35f; PlayFx("fx_iceshard_launch", p0, 5f, false); }
                    if (now >= bm.NextHit) { bm.NextHit = now + 0.45f; PlayFx(UnityEngine.Random.value < 0.5f ? "fx_fenring_icenova" : "fx_iceshard_hit", p1 + UnityEngine.Random.insideUnitSphere * 12f, 5f, false); PlayFx("sfx_dragon_coldball_explode", Vector3.zero, 1f, true); }
                    continue;
                }
                if (now < bm.Next) continue;
                bm.Next = now + 0.05f;
                var s0 = Head(a); var s1 = Center(b) + UnityEngine.Random.insideUnitSphere * Mathf.Min(b.Ext.x, b.Ext.y) * 0.25f; var dd = s1 - s0;
                var perp1 = Vector3.Cross(dd.normalized, Vector3.up).normalized; var perp2 = Vector3.Cross(dd.normalized, perp1).normalized;
                float amp = dd.magnitude * 0.035f;
                for (int k = 0; k < bm.L.positionCount; k++)
                {
                    float t = k / (float)(bm.L.positionCount - 1); float e = Mathf.Sin(t * Mathf.PI);
                    var off = (perp1 * UnityEngine.Random.Range(-1f, 1f) + perp2 * UnityEngine.Random.Range(-1f, 1f)) * amp * e;
                    var pt = s0 + dd * t + off; bm.L.SetPosition(k, pt); bm.L2.SetPosition(k, pt);
                }
                float flick = UnityEngine.Random.Range(0.5f, 1f);
                bm.L.startWidth = 3.2f * flick; bm.L.endWidth = 2.2f * flick; bm.L2.startWidth = 9f * flick; bm.L2.endWidth = 6f * flick;
                bm.Lt.transform.position = s1; bm.Lt.intensity = 6f * flick;
            }
        }

        // ------------------------------------------------------------------------------------ fliegende Effekte (Eisbrocken)
        private class MoveFx { public GameObject Go; public Vector3 A, B; public float T0, Dur; }
        private readonly List<MoveFx> m_movers = new List<MoveFx>();
        private void Mover(string prefab, Vector3 a, Vector3 b, float dur, float scale)
        {
            if (m_movers.Count > 90) return;
            var go = SpawnVisual(prefab, a, Quaternion.LookRotation((b - a).normalized), scale); if (go == null) return;
            m_movers.Add(new MoveFx { Go = go, A = a, B = b, T0 = m_ft, Dur = dur }); Destroy(go, dur * 4f + 2f);
        }
        private void MoverTick()
        {
            for (int i = m_movers.Count - 1; i >= 0; i--)
            {
                var m = m_movers[i]; if (m.Go == null) { m_movers.RemoveAt(i); continue; }
                float u = (m_ft - m.T0) / m.Dur; m.Go.transform.position = Vector3.Lerp(m.A, m.B, u); if ((m.B - m.A).sqrMagnitude > 0.01f) m.Go.transform.rotation = Quaternion.LookRotation((m.B - m.A).normalized);
                if (u >= 1f) { Destroy(m.Go); m_movers.RemoveAt(i); }
            }
        }

        // ------------------------------------------------------------------------------------ Gungnir
        private class SpearFx { public GameObject Go; public string A, B; public Vector3 Start, AxisLocal, FallTo; public float T0, Dur, FallSecs; public bool Hit; }
        private SpearFx m_spear;
        private void Spear(string from, string to, float secs, string prefab, float scale, float fallSecs, Vector3 fallTo)
        {
            var a = G(from); var b = G(to); if (a == null || b == null) return;
            if (m_spear != null && m_spear.Go != null) Destroy(m_spear.Go);
            var start = Head(a) + a.Go.transform.right * a.Ext.x * 0.35f + Vector3.up * a.Ext.y * 0.1f;
            var go = SpawnVisual(prefab, start, Quaternion.identity, scale); if (go == null) { CrowdPlugin.Log.LogWarning("Live-Event: kein Speer " + prefab); return; }
            // laengste Achse des Modells = Speerachse
            Bounds bb = new Bounds(start, Vector3.zero); bool any = false;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) { if (r is ParticleSystemRenderer) continue; if (!any) { bb = r.bounds; any = true; } else bb.Encapsulate(r.bounds); }
            var e = bb.extents; var axis = e.x >= e.y && e.x >= e.z ? Vector3.right : (e.y >= e.z ? Vector3.up : Vector3.forward);
            Glow(go, new Color(1f, 0.85f, 0.45f), 4f, 160f);
            var tr = go.AddComponent<TrailRenderer>(); tr.material = BeamMat(); tr.time = 0.7f; tr.startWidth = Mathf.Max(e.x, Mathf.Max(e.y, e.z)) * 0.25f; tr.endWidth = 0f;
            tr.startColor = new Color(1f, 0.9f, 0.55f, 0.9f); tr.endColor = new Color(1f, 0.7f, 0.3f, 0f); tr.minVertexDistance = 2f;
            m_spear = new SpearFx { Go = go, A = from, B = to, Start = start, AxisLocal = axis, T0 = m_ft, Dur = secs, FallSecs = fallSecs, FallTo = fallTo };
            PlayFx("sfx_staffthunderblood_thunder", Vector3.zero, 1f, true);
            PlayFx("fx_himminafl_aoe", start, 6f, false);
            CrowdPlugin.Log.LogInfo("Live-Event: Gungnir (" + prefab + " x" + scale.ToString("0") + ", Achse " + axis + ")");
        }
        private void SpearTick()
        {
            var s = m_spear; if (s == null || s.Go == null || s.Hit) return;
            var b = G(s.B); if (b == null) { Destroy(s.Go); m_spear = null; return; }
            float u = Mathf.Clamp01((m_ft - s.T0) / s.Dur); float e = u * u;
            var end = Center(b);
            var pos = Vector3.Lerp(s.Start, end, e) + Vector3.up * 30f * 4f * e * (1f - e);
            var dir = (Vector3.Lerp(s.Start, end, Mathf.Min(1f, e + 0.02f)) - Vector3.Lerp(s.Start, end, e)); if (dir.sqrMagnitude < 0.001f) dir = end - s.Start;
            s.Go.transform.position = pos; s.Go.transform.rotation = Quaternion.FromToRotation(s.AxisLocal, dir.normalized);
            if (u >= 1f)
            {
                s.Hit = true;
                s.Go.transform.SetParent(b.Go.transform, true);      // steckt im Drachen
                var t = s.Go.GetComponent<TrailRenderer>(); if (t != null) t.emitting = false;
                foreach (var fx in new[] { "fx_himminafl_aoe", "fx_JotunWitch_LightningBolt_Explosion", "fx_chainlightning_hit" }) PlayFx(fx, end, 14f, false);
                { var mh = PlayFx("fx_goblinking_meteor_hit", end, 8f, false, 25f); if (mh != null) Tint(mh, new Color(1f, 0.8f, 0.35f)); }
                PlayFx("sfx_fader_death_explosion", Vector3.zero, 1f, true); PlayFx("sfx_dragon_hurt", Vector3.zero, 1f, true);
                try { ShowFx.Bolt(end + Vector3.up * 10f); } catch { }
                Flash(Color.white, 0.9f, 1f);
                if (GameCamera.instance != null) GameCamera.instance.AddShake(end, 2000f, 3f, false);
                CrowdPlugin.Log.LogInfo("Live-Event: Gungnir trifft");
                if (s.FallSecs > 0f && s.FallTo != Vector3.zero) { var bb = b; var ft2 = s.FallTo; float fs = s.FallSecs; StartCoroutine(Later(0.12f, () => StartFall(bb, ft2, fs))); }
            }
        }

        // ------------------------------------------------------------------------------------ Absturz
        private void Crash(Giant g, Vector3 at)
        {
            PlayFx("fx_dragon_land", at, 14f, false);
            for (int i = 0; i < 5; i++) { var cg = PlayFx(i % 2 == 0 ? "fx_goblinking_meteor_hit" : "fx_goblinbrute_groundslam", at + new Vector3(UnityEngine.Random.Range(-40f, 40f), 0f, UnityEngine.Random.Range(-40f, 40f)), 10f, false, 25f); if (cg != null && i % 2 == 0) Tint(cg, new Color(1f, 0.5f, 0.12f)); }
            for (int i = 0; i < 4; i++) { var fire = SpawnVisual("fx_fenring_flames", at + new Vector3(UnityEngine.Random.Range(-35f, 35f), 2f, UnityEngine.Random.Range(-35f, 35f)), Quaternion.identity, 9f); if (fire != null) Destroy(fire, 40f); }
            PlayFx("sfx_frozenking_doubleslam_explosion", Vector3.zero, 1f, true); PlayFx("sfx_fader_spawn_meteor_impact", Vector3.zero, 1f, true);
            Flash(new Color(1f, 0.75f, 0.45f), 0.6f, 0.6f);
            if (GameCamera.instance != null) GameCamera.instance.AddShake(at, 3000f, 3.5f, false);
            m_shake = 1.2f; m_shakeUntil = Time.time + 4f;
            CrowdPlugin.Log.LogInfo("Live-Event: Absturz bei " + at.ToString("0"));
            if (g.Id == m_lastBoss) { try { EnsureUi(); Victory(); } catch { } }
        }

        // ------------------------------------------------------------------------------------ Bildschirm-Blitz, Boss-Balken
        private GameObject m_ui; private Image m_flash; private float m_flashT0, m_flashDur; private Color m_flashC;
        private RectTransform m_boss; private CanvasGroup m_bossCg; private Image m_bossFill; private TextMeshProUGUI m_bossTitle, m_bossPct, m_bossHint;
        private string m_bossId = ""; private float m_bossHp = -1f, m_bossShown = 1f;
        private void EnsureUi()
        {
            if (m_ui != null) return;
            m_ui = VastUI.Canvas("VastheimBattle", 56); DontDestroyOnLoad(m_ui);
            var fr = VastUI.Stretch(m_ui.transform, "Flash"); m_flash = VastUI.Img(fr, VastUI.White, new Color(1f, 1f, 1f, 0f), false);
            m_boss = VastUI.Rect(m_ui.transform, "Boss", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -150f), new Vector2(980f, 110f));
            m_bossCg = m_boss.gameObject.AddComponent<CanvasGroup>(); m_bossCg.alpha = 0f;
            m_bossTitle = VastUI.Label(m_boss, "T", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, 0f), new Vector2(980f, 46f), "", 36f, VastUI.Gold, true);
            VastUI.Outline(m_bossTitle, 0.2f, Color.black);
            var bg = VastUI.Rect(m_boss, "Bg", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -50f), new Vector2(900f, 26f)); VastUI.Img(bg, VastUI.Panel, new Color(1f, 1f, 1f, 0.95f));
            var fl = VastUI.Rect(bg, "Fill", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(4f, 0f), new Vector2(892f, 18f));
            m_bossFill = VastUI.Img(fl, VastUI.White, new Color(0.85f, 0.15f, 0.08f, 1f), false);
            m_bossPct = VastUI.Label(bg, "P", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(300f, 26f), "", 18f, Color.white, false); VastUI.Outline(m_bossPct, 0.25f, Color.black);
            m_bossHint = VastUI.Label(m_boss, "H", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -80f), new Vector2(980f, 30f), "", 21f, VastUI.Text, false); VastUI.Outline(m_bossHint, 0.2f, Color.black);
        }
        private float m_flashK = 1f;
        private void Flash(Color c, float secs, float k = 1f) { try { EnsureUi(); m_flashC = c; m_flashT0 = Time.time; m_flashDur = secs; m_flashK = Mathf.Clamp01(k); } catch { } }
        private TextMeshProUGUI m_big, m_bigSub; private float m_bigT0 = -99f; private string m_lastBoss = "";
        private void Boss(string id, string title, float hp)
        {
            EnsureUi();
            if (id.Length > 0) m_lastBoss = id;
            m_bossId = id; m_bossHp = hp;
            if (hp < 0f) { m_bossId = ""; return; }
            m_bossTitle.text = title.Length > 0 ? title.ToUpperInvariant() : m_bossTitle.text;
        }
        private float m_bigLen = 6f, m_bigDelay = 0.5f;
        private void Banner(string title, string sub, float secs, float delay)
        {
            if (m_big == null)
            {
                m_big = VastUI.Label(m_ui.transform, "Big", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 120f), new Vector2(1800f, 160f), "", 120f, VastUI.Gold, true); VastUI.Outline(m_big, 0.25f, Color.black);
                m_bigSub = VastUI.Label(m_ui.transform, "BigSub", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 20f), new Vector2(1600f, 60f), "", 38f, Color.white, false); VastUI.Outline(m_bigSub, 0.25f, Color.black);
            }
            m_big.text = title.ToUpperInvariant(); m_bigSub.text = sub; m_bigT0 = Time.time; m_bigLen = secs; m_bigDelay = delay;
        }
        private void Victory()
        {
            Banner("MODER HAS FALLEN", m_myHits > 0 ? "your arrows hit " + m_myHits + " times" : "odin thanks you, warriors", 6.5f, 0.5f);
        }
        private void UiTick(float now)
        {
            if (m_ui == null) return;
            if (m_big != null)
            {
                float bt = now - m_bigT0 - m_bigDelay;
                float al = bt < 0f ? 0f : bt < 0.4f ? bt / 0.4f : bt > m_bigLen ? Mathf.Clamp01(1f - (bt - m_bigLen) / 1.0f) : 1f;
                m_big.alpha = al; m_bigSub.alpha = al;
                float sc = bt < 0f ? 1.6f : Mathf.Lerp(1.6f, 1f, Mathf.Clamp01(bt / 0.35f));
                m_big.transform.localScale = Vector3.one * sc;
            }
            float a = m_flashDur > 0f ? Mathf.Clamp01(1f - (now - m_flashT0) / m_flashDur) : 0f;
            m_flash.color = new Color(m_flashC.r, m_flashC.g, m_flashC.b, a * 0.85f * m_flashK);
            bool on = m_bossId.Length > 0 && m_bossHp >= 0f;
            m_bossCg.alpha = Mathf.MoveTowards(m_bossCg.alpha, on ? 1f : 0f, Time.unscaledDeltaTime * 2f);
            if (on)
            {
                m_bossShown = Mathf.MoveTowards(m_bossShown, Mathf.Clamp01(m_bossHp), Time.unscaledDeltaTime * 0.6f);
                var r = (RectTransform)m_bossFill.transform; r.sizeDelta = new Vector2(892f * m_bossShown, 18f);
                m_bossFill.color = Color.Lerp(new Color(1f, 0.75f, 0.2f), new Color(0.85f, 0.12f, 0.08f), m_bossShown);
                m_bossPct.text = Mathf.CeilToInt(m_bossShown * 100f) + " %";
                m_bossHint.text = m_myHits > 0 ? "aim at the dragon and shoot - your hits: " + m_myHits : "aim at the dragon and shoot - every hit counts";
            }
        }

        // ------------------------------------------------------------------------------------ Treffer vom Publikum
        // Jeder echte Pfeil (Bogen/Stab) des eigenen Spielers, der grob auf den Boss zielt, wird zum Zielsuchpfeil: fliegt schnell und gerade
        // zum Drachen (die anderen sehen den echten Pfeil fliegen), explodiert dort und zaehlt als Treffer.
        private class Homing { public Projectile P; public float Until; public Vector3 Off; }
        private readonly List<Homing> m_homing = new List<Homing>();
        private int m_myHits, m_pendingHits; private float m_nextSend;
        public static int HitsSent, ArrowsHomed;
        private static readonly AccessTools.FieldRef<Projectile, Vector3> s_vel = AccessTools.FieldRefAccess<Projectile, Vector3>("m_vel");
        public static SpectacleFx Inst;
        public static bool GiantCenter(string id, out Vector3 c) { c = Vector3.zero; if (Inst == null) return false; var g = Inst.G(id); if (g == null) return false; c = Center(g); return true; }
        public static bool BossCenter(out Vector3 c) { c = Vector3.zero; return Inst != null && Inst.m_bossId.Length > 0 && GiantCenter(Inst.m_bossId, out c); }
        internal void OnShot(Projectile p, Character owner, Vector3 vel)
        {
            if (owner == null || owner != Player.m_localPlayer || m_bossId.Length == 0 || m_bossHp <= 0f || m_homing.Count > 30) return;
            var g = G(m_bossId); if (g == null) return;
            var c = Center(g); var to = c - p.transform.position;
            float allow = Mathf.Clamp(Mathf.Atan2(Mathf.Max(g.Ext.x, g.Ext.y) * 0.9f, to.magnitude) * Mathf.Rad2Deg + 8f, 12f, 40f);
            if (Vector3.Angle(vel, to) > allow) return;
            p.m_gravity = 0f; p.m_drag = 0f; p.m_ttl = 8f;
            s_vel(p) = to.normalized * 170f;
            m_homing.Add(new Homing { P = p, Until = Time.time + 6f, Off = UnityEngine.Random.insideUnitSphere * Mathf.Min(g.Ext.x, g.Ext.y) * 0.35f });
            ArrowsHomed++;
        }
        private void HitTick(float now)
        {
            var g = m_bossId.Length > 0 ? G(m_bossId) : null;
            for (int i = m_homing.Count - 1; i >= 0; i--)
            {
                var h = m_homing[i];
                if (h.P == null) { m_homing.RemoveAt(i); continue; }
                if (g == null) { m_homing.RemoveAt(i); continue; }
                var c = Center(g) + h.Off; var d = c - h.P.transform.position;
                if (d.magnitude < 14f || now > h.Until)
                {
                    m_homing.RemoveAt(i);
                    SmallFx("fx_goblinking_meteor_hit", h.P.transform.position, 1.3f);
                    PlayFx("sfx_arrow_hit", Vector3.zero, 1f, true);
                    try { var nv = h.P.GetComponent<ZNetView>(); if (nv != null && nv.IsValid() && nv.IsOwner()) ZNetScene.instance.Destroy(h.P.gameObject); else Destroy(h.P.gameObject); } catch { }
                    if (m_bossHp > 0f) { m_pendingHits++; m_myHits++; }
                    continue;
                }
                s_vel(h.P) = d.normalized * 170f;
            }
            if (m_pendingHits > 0 && now >= m_nextSend)
            {
                m_nextSend = now + 0.5f;
                try { var rpc = ZNet.instance != null ? ZNet.instance.GetServerRPC() : null; if (rpc != null) { rpc.Invoke("RustyFxHit", m_pendingHits); HitsSent += m_pendingHits; } } catch { }
                m_pendingHits = 0;
            }
        }
        // Pfeile anderer (nur fuer die Simulation mit Bots in der Vorschau): x|volley|ziel-id|x,y,z;x,y,z;...
        private void Volley(string id, string list)
        {
            var g = G(id); if (g == null) return;
            foreach (var t in list.Split(';'))
            {
                var v = t.Split(','); if (v.Length < 3) continue;
                var a = new Vector3(Fl(v[0]), Fl(v[1]), Fl(v[2])); var c = Center(g) + UnityEngine.Random.insideUnitSphere * Mathf.Min(g.Ext.x, g.Ext.y) * 0.35f;
                float dur = Vector3.Distance(a, c) / 170f;
                Mover("bow_projectile_fire", a, c, dur, 1f);
                if (UnityEngine.Random.value < 0.35f) StartCoroutine(Later(dur, () => { SmallFx("fx_goblinking_meteor_hit", c, 1.3f); }));
            }
        }

        // ------------------------------------------------------------------------------------ Druckwelle: Baeume fallen um (nur Optik, lokal)
        //   x|topple|cx,cy,cz|radius|tempo m/s|ax,ay,az|schutzradius     (a = Mittelpunkt, um den nichts umfaellt: Theater)
        //   x|topple|reset    alle wieder aufstellen
        private class Fallen { public Transform T; public Quaternion R0; public Vector3 Axis; public float At, Ang; public bool Dust, Done; }
        private readonly List<Fallen> m_fallen = new List<Fallen>();
        public static int Toppled;
        private void Topple(string[] f)
        {
            if (f.Length > 2 && f[2] == "reset") { foreach (var x in m_fallen) if (x.T != null) x.T.rotation = x.R0; m_fallen.Clear(); return; }
            var c = Target(f.Length > 2 ? f[2] : ""); float rad = F(f, 3), speed = Mathf.Max(10f, F(f, 4)); var a = f.Length > 5 ? Target(f[5]) : Vector3.zero; float ar = F(f, 6);
            if (c == Vector3.zero || rad <= 0f) return;
            int n = 0, dust = 0;
            var have = new HashSet<Transform>(); foreach (var x in m_fallen) if (x.T != null) have.Add(x.T);
            foreach (var tb in UnityEngine.Object.FindObjectsOfType<TreeBase>())
            {
                if (tb == null) continue; var tr = tb.transform; if (have.Contains(tr)) continue;
                var d = tr.position - c; d.y = 0f; float dist = d.magnitude; if (dist > rad) continue;
                if (ar > 0f) { var e = tr.position - a; e.y = 0f; if (e.magnitude < ar) continue; }
                var dir = dist > 0.5f ? d / dist : Vector3.forward;
                dir = Quaternion.Euler(0f, UnityEngine.Random.Range(-18f, 18f), 0f) * dir;
                m_fallen.Add(new Fallen { T = tr, R0 = tr.rotation, Axis = Vector3.Cross(Vector3.up, dir).normalized, At = m_ft + dist / speed + UnityEngine.Random.Range(0f, 0.25f), Ang = UnityEngine.Random.Range(78f, 92f), Dust = (n % 5 == 0) && dust++ < 60 });
                n++;
            }
            Toppled += n;
            CrowdPlugin.Log.LogInfo("Live-Event: Druckwelle wirft " + n + " Baeume um (Radius " + rad.ToString("0") + ")");
        }
        private void ToppleTick()
        {
            if (m_fallen.Count == 0) return;
            const float dur = 1.5f;
            foreach (var x in m_fallen)
            {
                if (x.Done || x.T == null || m_ft < x.At) continue;
                float u = Mathf.Clamp01((m_ft - x.At) / dur);
                float e = u < 0.85f ? Mathf.Pow(u / 0.85f, 2.2f) : 1f - Mathf.Sin((u - 0.85f) / 0.15f * Mathf.PI) * 0.04f;      // faellt immer schneller, federt kurz
                x.T.rotation = Quaternion.AngleAxis(x.Ang * e, x.Axis) * x.R0;
                if (u >= 1f)
                {
                    x.Done = true;
                    if (x.Dust) { PlayFx("fx_goblinbrute_groundslam", x.T.position + x.T.up * 6f, 2.5f, false); if (UnityEngine.Random.value < 0.4f) PlayFx("sfx_branch_break", x.T.position, 1f, false); }
                }
            }
        }

        // ------------------------------------------------------------------------------------ Takt, Aufraeumen
        private void BattleTick(float now)
        {
            Inst = this; BeamTick(now); MoverTick(); SpearTick(); HitTick(now); UiTick(now); ToppleTick();
        }
        private void BattleClear()
        {
            foreach (var b in m_beams) if (b.Go != null) Destroy(b.Go); m_beams.Clear();
            foreach (var m in m_movers) if (m.Go != null) Destroy(m.Go); m_movers.Clear();
            if (m_spear != null && m_spear.Go != null) Destroy(m_spear.Go); m_spear = null; m_homing.Clear(); m_leapTarget.Clear();
            m_bossId = ""; m_bossHp = -1f; NoPvp = false; DuelA = DuelB = 0; m_scaleTarget = 1f; m_slowUntil = 0f;
            foreach (var x in m_fallen) if (x.T != null) x.T.rotation = x.R0; m_fallen.Clear();
        }

        // ------------------------------------------------------------------------------------ kein Spieler-Schaden waehrend des Kampfs
        public static bool NoPvp;
        public static int PvpBlocked;
        // 18.12. Jarl-Duell: x|duel|pidA|pidB -> die beiden treffen nur sich, alle anderen Spieler koennen ihnen nichts tun (und umgekehrt); x|duel|off
        public static long DuelA, DuelB;
    }

    [HarmonyPatch(typeof(Projectile), "Setup")]
    public static class SpectacleShotPatch
    {
        static void Postfix(Projectile __instance, Character owner, Vector3 velocity)
        {
            try { if (SpectacleFx.Inst != null) SpectacleFx.Inst.OnShot(__instance, owner, velocity); } catch { }
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class SpectacleNoPvpPatch
    {
        static bool Prefix(Character __instance, HitData hit)
        {
            if ((!SpectacleFx.NoPvp && SpectacleFx.DuelA == 0) || hit == null || __instance != Player.m_localPlayer) return true;
            Character att = null; try { att = hit.GetAttacker(); } catch { }
            var ap = att as Player;
            if (ap == null || att == __instance) return true;
            if (SpectacleFx.DuelA != 0)
            {
                long me = Player.m_localPlayer.GetPlayerID(), from = ap.GetPlayerID();
                bool meIn = me == SpectacleFx.DuelA || me == SpectacleFx.DuelB, fromIn = from == SpectacleFx.DuelA || from == SpectacleFx.DuelB;
                if (meIn && fromIn) return true;              // Duellanten unter sich: Treffer zaehlen
                if (meIn || fromIn) { SpectacleFx.PvpBlocked++; return false; }      // niemand mischt sich ein
            }
            if (SpectacleFx.NoPvp) { SpectacleFx.PvpBlocked++; return false; }
            return true;
        }
    }
}
