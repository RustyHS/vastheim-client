using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace RustyCrowd
{
    // 16.12. spaet: LIVE-EVENT im Client - der Server schickt Regieanweisungen ("x|..."), hier werden sie abgespielt.
    //   x|giant|id|prefab|x|y|z|yaw|scale      Riese (nur Optik: Modell + Animator, keine Physik, kein Netz)
    //   x|move|id|secs|x|y|z|yaw               weich hinbewegen
    //   x|orbit|id|cx|cy|cz|r|grad/s|start|secs   kreisen (schaut in Flugrichtung)
    //   x|anim|id|param|wert                   Animator (bool/float/int, "trigger" = Trigger)
    //   x|kill|id|[bolt]                       weg (mit Blitz)
    //   x|shake|staerke|sek                    Kamerabeben
    //   x|env|name|off                         Wetter/Licht erzwingen
    //   x|meteor|x|y|z|r|n|sek                 Einschlaege (Blitz + Beben) rund um einen Punkt
    //   x|lift|tx|ty|tz|sek|cx|cy|cz|r          Walkueren tragen jeden im Umkreis zum Ziel (eigene Figur) - andere sieht man mit eigener Walkuere
    //   x|clear
    public partial class SpectacleFx : MonoBehaviour
    {
        public static SpectacleFx I;
        private static CultureInfo CI => CultureInfo.InvariantCulture;
        public static int Giants, Lifts;
        public static void Init(GameObject go) { if (I == null) I = go.AddComponent<SpectacleFx>(); }

        private class Giant
        {
            public string Id = ""; public GameObject Go; public Animator An;
            public Vector3 From, To; public float YawFrom, YawTo, T0, Dur;
            public bool Orbit; public Vector3 C; public float R, W, S0, OT0, ODur;
            // 17.12. Bosskampf: Mittelpunkt/Ausdehnung, Flugbahn, Sprung, Absturz, Blickrichtung
            public Vector3 LocalCenter, Ext = Vector3.one;
            public List<Vector3> Path; public float PT0, PDur;
            public bool Leap; public Vector3 L0, L1; public float LArc, LT0, LDur;
            public bool Fall, Crashed; public Vector3 F0, F1; public float FT0, FDur;
            public string FaceId = ""; public float FaceUntil;
        }
        private readonly Dictionary<string, Giant> m_g = new Dictionary<string, Giant>();
        private float m_shakeUntil, m_shake;
        private readonly List<KeyValuePair<float, Vector3>> m_meteors = new List<KeyValuePair<float, Vector3>>();

        private static float F(string[] f, int i) => i < f.Length && float.TryParse(f[i], NumberStyles.Float, CI, out float v) ? v : 0f;
        private static Vector3 V(string[] f, int i) => new Vector3(F(f, i), F(f, i + 1), F(f, i + 2));

        public static bool Handle(string[] f)
        {
            if (I == null || f.Length < 2) return true;
            try { I.Do(f); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Live-Event " + f[1] + ": " + e.Message); }
            return true;
        }

        private void Do(string[] f)
        {
            switch (f[1])
            {
                case "giant":
                    {
                        string id = f[2]; Kill(id, false);
                        var go = SpawnVisual(f[3], V(f, 4), Quaternion.Euler(0f, F(f, 7), 0f), F(f, 8));
                        if (go == null) { CrowdPlugin.Log.LogWarning("Live-Event: kein Modell " + f[3]); return; }
                        var g = new Giant { Id = id, Go = go, An = go.GetComponentInChildren<Animator>(), From = go.transform.position, To = go.transform.position, YawFrom = F(f, 7), YawTo = F(f, 7) };
                        Measure(g);
                        m_g[id] = g; Giants++;
                        var sb = new System.Text.StringBuilder("Live-Event: Riese " + id + " (" + f[3] + " x" + F(f, 8) + ")");
                        if (g.An != null) { sb.Append(" Animator:"); foreach (var p in g.An.parameters) sb.Append(' ').Append(p.name).Append('(').Append(p.type.ToString()[0]).Append(')'); }
                        CrowdPlugin.Log.LogInfo(sb.ToString());
                        return;
                    }
                case "move":
                    {
                        if (!m_g.TryGetValue(f[2], out var g)) return;
                        g.Orbit = false; g.Path = null; g.Leap = false; g.From = g.Go.transform.position; g.YawFrom = g.Go.transform.eulerAngles.y;
                        g.To = V(f, 4); g.YawTo = F(f, 7); g.T0 = m_ft; g.Dur = Mathf.Max(0.01f, F(f, 3)); g.Path = null; g.Leap = false;
                        return;
                    }
                case "orbit":
                    {
                        if (!m_g.TryGetValue(f[2], out var g)) return;
                        g.Orbit = true; g.C = V(f, 3); g.R = F(f, 6); g.W = F(f, 7); g.S0 = F(f, 8); g.OT0 = m_ft; g.ODur = F(f, 9); g.Path = null; g.Leap = false;
                        return;
                    }
                case "anim":
                    {
                        if (!m_g.TryGetValue(f[2], out var g) || g.An == null) return;
                        string p = f[3], v = f.Length > 4 ? f[4] : "";
                        foreach (var ap in g.An.parameters)
                        {
                            if (ap.name != p) continue;
                            switch (ap.type)
                            {
                                case AnimatorControllerParameterType.Trigger: g.An.SetTrigger(p); break;
                                case AnimatorControllerParameterType.Bool: g.An.SetBool(p, v == "1" || v == "true" || v == "on"); break;
                                case AnimatorControllerParameterType.Float: g.An.SetFloat(p, F(f, 4)); break;
                                case AnimatorControllerParameterType.Int: g.An.SetInteger(p, (int)F(f, 4)); break;
                            }
                        }
                        return;
                    }
                case "kill": Kill(f[2], f.Length > 3 && f[3].Length > 0); return;
                case "shake": m_shake = F(f, 2); m_shakeUntil = Time.time + F(f, 3); return;
                case "env":
                    {
                        var e = EnvMan.instance; if (e == null) return;
                        try { EnsureEnvs(); } catch (Exception ee) { CrowdPlugin.Log.LogWarning("Live-Event Wetter: " + ee.Message); }
                        e.SetForceEnvironment(f.Length > 2 && f[2] != "off" ? f[2] : "");
                        return;
                    }
                case "meteor":
                    {
                        var c = V(f, 2); float r = F(f, 5), secs = Mathf.Max(0.5f, F(f, 7)); int n = (int)F(f, 6);
                        var rnd = new System.Random(n * 7919 + (int)(c.x * 13));     // alle sehen dieselben Einschlaege
                        for (int i = 0; i < n; i++)
                        {
                            float a = (float)rnd.NextDouble() * Mathf.PI * 2f, d = r * (0.35f + 0.65f * (float)rnd.NextDouble());
                            var p = c + new Vector3(Mathf.Cos(a) * d, 0f, Mathf.Sin(a) * d);
                            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(p, out float gh)) p.y = gh;
                            m_meteors.Add(new KeyValuePair<float, Vector3>(Time.time + secs * (float)rnd.NextDouble(), p));
                        }
                        return;
                    }
                case "lift": StartLift(V(f, 2), F(f, 5), V(f, 6), F(f, 9)); return;
                case "glow": { if (m_g.TryGetValue(f[2], out var gg) && gg.Go != null) Glow(gg.Go, Col(f.Length > 3 ? f[3] : ""), F(f, 4), F(f, 5)); return; }
                case "sfx": PlayFx(f[2], f.Length > 5 ? V(f, 3) : Vector3.zero, F(f, 6), true); return;
                case "vfx": PlayFx(f[2], V(f, 3), F(f, 6), false); return;
                case "dump": Dump(); return;
                case "path": case "leap": case "fall": case "face": case "zap": case "breath": case "spear": case "slow": case "flash": case "boss": case "nopvp": case "hitfx": case "volley": case "topple": case "strike": case "banner": case "duel":
                    BattleCmd(f); return;
                case "crown": Crown(F(f, 2), f.Length > 3 ? f[3] : ""); return;
                case "iron": IronRunUi.Handle(f); return;
                case "kit": GiveKit(f.Length > 2 ? f[2] : "", f.Length > 3 ? f[3].Replace("\\n", "\n") : null); return;
                case "sail": Sail(F(f, 2)); return;
                case "clear": BattleClear(); foreach (var c in m_champs) if (c.Go != null) Destroy(c.Go); m_champs.Clear(); foreach (var id in new List<string>(m_g.Keys)) Kill(id, false); m_meteors.Clear(); m_shakeUntil = 0f; EndLift(true); try { EnvMan.instance?.SetForceEnvironment(""); } catch { } return;
            }
        }

        private void Kill(string id, bool bolt)
        {
            if (id == "all") { foreach (var k in new List<string>(m_g.Keys)) Kill(k, bolt); return; }
            if (!m_g.TryGetValue(id, out var g)) return;
            if (bolt && g.Go != null) { try { ShowFx.Bolt(g.Go.transform.position + Vector3.up * 5f); } catch { } }
            if (g.Go != null) Destroy(g.Go);
            m_g.Remove(id);
        }

        // ---------------------------------------------------------------- Modell ohne Spiel-Logik
        public static GameObject SpawnVisual(string prefab, Vector3 pos, Quaternion rot, float scale)
        {
            var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            if (pf == null) return null;
            var an0 = pf.GetComponentInChildren<Animator>(true);
            GameObject go;
            if (an0 != null) go = Instantiate(an0.gameObject, pos, rot);
            else { ZNetView.m_forceDisableInit = true; try { go = Instantiate(pf, pos, rot); } finally { ZNetView.m_forceDisableInit = false; } }
            go.name = "VastheimGiant_" + prefab;
            for (int pass = 0; pass < 3; pass++)
                foreach (var c in go.GetComponentsInChildren<Component>(true))
                {
                    if (c == null || c is Transform || c is Renderer || c is MeshFilter || c is Animator || c is ParticleSystem || c is LODGroup || c is Light || c is Cloth) continue;
                    try { DestroyImmediate(c); } catch { }
                }
            go.transform.localScale = go.transform.localScale * scale;
            var an = go.GetComponentInChildren<Animator>();
            if (an != null) { an.cullingMode = AnimatorCullingMode.AlwaysAnimate; an.applyRootMotion = false; an.fireEvents = false; }
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) { r.forceRenderingOff = false; if (r is SkinnedMeshRenderer s) s.updateWhenOffscreen = true; }
            return go;
        }

        // ---------------------------------------------------------------- 17.12. Ragnarok: Wetter, Leuchten, Klang, Meteore
        public static string s_impactFx = "fx_goblinking_meteor_hit"; public static float MeteorSecs = 6f;
        private static EnvSetup FindEnv(string n) { var e = EnvMan.instance; if (e == null) return null; foreach (var x in e.m_environments) if (x != null && x.m_name == n) return x; return null; }
        private static Gradient Grad(params Color[] cs)
        {
            var g = new Gradient(); var ck = new GradientColorKey[cs.Length]; var ak = new GradientAlphaKey[2];
            for (int i = 0; i < cs.Length; i++) ck[i] = new GradientColorKey(cs[i], cs.Length == 1 ? 0f : i / (float)(cs.Length - 1));
            ak[0] = new GradientAlphaKey(1f, 0f); ak[1] = new GradientAlphaKey(1f, 1f); g.SetKeys(ck, ak); return g;
        }
        private static GameObject[] Cat(params GameObject[][] arrs) { var l = new List<GameObject>(); foreach (var a in arrs) if (a != null) foreach (var g in a) if (g != null && !l.Contains(g)) l.Add(g); return l.ToArray(); }
        private static void EnsureEnvs()
        {
            var e = EnvMan.instance; if (e == null) return;
            var cur = e.GetCurrentEnvironment();
            var storm = FindEnv("ThunderStorm") ?? FindEnv("Rain") ?? cur; var clear = FindEnv("Clear") ?? cur; var shower = FindEnv("Ashlands_meteorshower");
            if (storm == null || clear == null) return;
            if (FindEnv("vh_ragnarok") == null)
            {
                // Weltuntergang: blutroter Himmel, hell genug, dass man die Riesen sieht, Regen + Gewitter + Meteorschauer (Aschland)
                var rg = storm.Clone(); rg.m_name = "vh_ragnarok"; rg.m_default = false; rg.m_alwaysDark = false;
                rg.m_psystems = Cat(storm.m_psystems, shower != null ? shower.m_psystems : null);
                Color amb = new Color(0.46f, 0.22f, 0.18f), fog = new Color(0.52f, 0.17f, 0.08f), sun = new Color(1f, 0.4f, 0.14f);
                rg.m_ambColorDay = amb; rg.m_ambColorNight = amb * 0.9f;
                rg.m_fogColorDay = rg.m_fogColorEvening = rg.m_fogColorMorning = fog; rg.m_fogColorNight = fog * 0.85f;
                rg.m_fogColorSunDay = rg.m_fogColorSunEvening = rg.m_fogColorSunMorning = new Color(1f, 0.5f, 0.18f); rg.m_fogColorSunNight = new Color(0.85f, 0.3f, 0.1f);
                rg.m_fogDensityDay = rg.m_fogDensityEvening = rg.m_fogDensityMorning = rg.m_fogDensityNight = 0.0011f;
                rg.m_sunColorDay = rg.m_sunColorEvening = rg.m_sunColorMorning = sun; rg.m_sunColorNight = new Color(0.95f, 0.32f, 0.1f);
                rg.m_lightIntensityDay = 1.15f; rg.m_lightIntensityNight = 0.95f;
                rg.m_isWet = true; rg.m_isCold = rg.m_isColdAtNight = rg.m_isFreezing = rg.m_isFreezingAtNight = false;
                rg.m_windMin = 0.7f; rg.m_windMax = 1f; rg.m_musicDay = rg.m_musicNight = rg.m_musicEvening = rg.m_musicMorning = "";
                rg.m_auroraColors = Grad(new Color(1f, 0.25f, 0.05f), new Color(0.9f, 0.05f, 0.05f)); rg.m_auroraIntensityNight = rg.m_auroraIntensityEvening = 0.6f;
                e.AppendEnvironment(rg);
            }
            if (FindEnv("vh_valhalla") == null)
            {
                // Walhalla: goldenes Licht, klare Sicht, Polarlicht
                var vh = clear.Clone(); vh.m_name = "vh_valhalla"; vh.m_default = false; vh.m_alwaysDark = false;
                vh.m_psystems = Cat(clear.m_psystems); vh.m_envObject = null;
                Color gold = new Color(1f, 0.72f, 0.38f);
                vh.m_ambColorDay = new Color(0.4f, 0.32f, 0.26f); vh.m_ambColorNight = new Color(0.3f, 0.25f, 0.25f);
                vh.m_fogColorDay = vh.m_fogColorEvening = vh.m_fogColorMorning = new Color(0.85f, 0.5f, 0.26f); vh.m_fogColorNight = new Color(0.35f, 0.22f, 0.25f);
                vh.m_fogColorSunDay = vh.m_fogColorSunEvening = vh.m_fogColorSunMorning = new Color(1f, 0.65f, 0.3f); vh.m_fogColorSunNight = new Color(0.6f, 0.4f, 0.3f);
                vh.m_fogDensityDay = vh.m_fogDensityEvening = vh.m_fogDensityMorning = vh.m_fogDensityNight = 0.0008f;
                vh.m_sunColorDay = vh.m_sunColorEvening = vh.m_sunColorMorning = gold; vh.m_sunColorNight = new Color(0.6f, 0.5f, 0.45f);
                vh.m_lightIntensityDay = 0.9f; vh.m_lightIntensityNight = 0.55f;
                vh.m_isWet = false; vh.m_isCold = vh.m_isColdAtNight = vh.m_isFreezing = vh.m_isFreezingAtNight = false;
                vh.m_windMin = 0.1f; vh.m_windMax = 0.3f; vh.m_musicDay = vh.m_musicNight = vh.m_musicEvening = vh.m_musicMorning = "";
                vh.m_auroraColors = Grad(new Color(0.2f, 1f, 0.6f), new Color(0.3f, 0.6f, 1f), new Color(1f, 0.8f, 0.3f)); vh.m_auroraIntensityNight = vh.m_auroraIntensityEvening = 1.4f;
                e.AppendEnvironment(vh);
            }
            CrowdPlugin.Log.LogInfo("Live-Event: Wetter vh_ragnarok (aus " + storm.m_name + (shower != null ? " + Meteorschauer" : "") + "), vh_valhalla (aus " + clear.m_name + ") bereit");
        }
        private static Color Col(string s)
        {
            var q = s.Split(','); float r = 1f, g = 1f, b = 1f;
            if (q.Length >= 3) { float.TryParse(q[0], NumberStyles.Float, CI, out r); float.TryParse(q[1], NumberStyles.Float, CI, out g); float.TryParse(q[2], NumberStyles.Float, CI, out b); }
            return new Color(r, g, b);
        }
        // Riese leuchtet: Materialien mit Eigenleuchten (wo der Shader es kann) + Punktlichter in der Mitte und vor dem Kopf
        private static void Glow(GameObject go, Color c, float emit, float range)
        {
            Bounds b = new Bounds(go.transform.position, Vector3.zero); bool any = false; int mats = 0, em = 0; var shaders = new HashSet<string>();
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                if (emit <= 0f) continue;
                foreach (var m in r.materials)
                {
                    if (m == null) continue; mats++; if (m.shader != null) shaders.Add(m.shader.name);
                    if (m.HasProperty("_EmissionColor")) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", c * emit); em++; }
                }
            }
            foreach (var old in go.GetComponentsInChildren<Light>(true)) if (old.gameObject.name == "VastheimGiantLight") Destroy(old.gameObject);
            if (range > 0f)
            {
                AddLight(go, b.center, c, range, 2.2f);
                AddLight(go, b.center + Vector3.up * b.extents.y * 0.55f + go.transform.forward * Mathf.Max(b.extents.x, b.extents.z) * 0.9f, c, range * 0.8f, 2.6f);
            }
            CrowdPlugin.Log.LogInfo("Live-Event: Leuchten " + go.name + " " + em + "/" + mats + " Materialien, Groesse " + b.size.ToString("0") + ", Shader " + string.Join(",", new List<string>(shaders).ToArray()));
        }
        private static void AddLight(GameObject parent, Vector3 at, Color c, float range, float intensity)
        {
            var lg = new GameObject("VastheimGiantLight"); lg.transform.position = at; lg.transform.SetParent(parent.transform, true);
            var l = lg.AddComponent<Light>(); l.type = LightType.Point; l.color = c; l.range = range; l.intensity = intensity; l.shadows = LightShadows.None; l.renderMode = LightRenderMode.ForcePixel;
        }
        // Prefabs auch ausserhalb von ZNetScene (Effekte, Meteore)
        private static Dictionary<string, GameObject> s_any;
        private static GameObject AnyPrefab(string name)
        {
            var pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(name) : null; if (pf != null) return pf;
            if (s_any == null)
            {
                s_any = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
                foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>()) if (go != null && go.transform.parent == null && !go.scene.IsValid() && !s_any.ContainsKey(go.name)) s_any[go.name] = go;
            }
            return s_any.TryGetValue(name, out var g) ? g : null;
        }
        public static int FxPlayed;
        private static void PlayFx(string prefab, Vector3 at, float scale, bool sound) => PlayFx(prefab, at, scale, sound, 25f);
        public static void PlayFxPublic(string prefab, Vector3 at, float scale) { try { PlayFx(prefab, at, scale, at == Vector3.zero, 8f); } catch { } }
        // 17.12.: kleine Einschlaege (Pfeile) leben kurz und es gibt hoechstens 10 gleichzeitig - sonst bricht die Bildrate im Kampf ein
        private static readonly List<GameObject> s_small = new List<GameObject>();
        private static void SmallFx(string prefab, Vector3 at, float scale)
        {
            s_small.RemoveAll(x => x == null);
            if (s_small.Count >= 10) return;
            var go = PlayFx(prefab, at, scale, false, 2.5f); if (go != null) { s_small.Add(go); if (prefab == "fx_goblinking_meteor_hit") Tint(go, new Color(1f, 0.55f, 0.15f)); }
        }
        private static GameObject PlayFx(string prefab, Vector3 at, float scale, bool sound, float life)
        {
            var pf = AnyPrefab(prefab); if (pf == null) { CrowdPlugin.Log.LogWarning("Live-Event: kein Effekt " + prefab); return null; }
            if (sound && at == Vector3.zero && GameCamera.instance != null) at = GameCamera.instance.transform.position;
            GameObject go; bool nv = pf.GetComponent<ZNetView>() != null;
            if (nv) ZNetView.m_forceDisableInit = true;
            try { go = Instantiate(pf, at, Quaternion.identity); } finally { if (nv) ZNetView.m_forceDisableInit = false; }
            if (scale > 0f && Mathf.Abs(scale - 1f) > 0.01f) go.transform.localScale = go.transform.localScale * scale;
            Destroy(go, life); FxPlayed++;
            return go;
        }
        // Effekt umfaerben (Partikel, Materialien, Lichter)
        private static void Tint(GameObject go, Color c)
        {
            foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main; var sc = main.startColor; Color a = c, b = new Color(c.r, c.g * 0.6f, c.b * 0.4f);
                a.a = sc.mode == ParticleSystemGradientMode.Color ? sc.color.a : 1f; b.a = a.a;
                main.startColor = new ParticleSystem.MinMaxGradient(a, b);
                var col = ps.colorOverLifetime; if (col.enabled) col.enabled = false;
            }
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                foreach (var m in r.materials)
                {
                    if (m == null || m.shader == null) continue;
                    // alle Farb-Eigenschaften des Shaders (Valheim-Partikelshader heissen unterschiedlich), Helligkeit + Alpha behalten
                    int n = m.shader.GetPropertyCount();
                    for (int i = 0; i < n; i++)
                    {
                        if (m.shader.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Color) continue;
                        int id = m.shader.GetPropertyNameId(i); var t = m.GetColor(id);
                        float v = Mathf.Max(t.r, Mathf.Max(t.g, t.b)); if (v <= 0.001f) continue;
                        m.SetColor(id, new Color(c.r * v, c.g * v, c.b * v, t.a));
                    }
                }
                if (r is TrailRenderer tr) { tr.startColor = new Color(c.r, c.g, c.b, tr.startColor.a); tr.endColor = new Color(c.r, c.g * 0.5f, c.b * 0.3f, tr.endColor.a); }
                if (r is LineRenderer lr) { lr.startColor = new Color(c.r, c.g, c.b, lr.startColor.a); lr.endColor = new Color(c.r, c.g * 0.5f, c.b * 0.3f, lr.endColor.a); }
            }
            foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true)) { var tm = ps.trails; if (tm.enabled) tm.colorOverLifetime = new ParticleSystem.MinMaxGradient(c); }
            foreach (var l in go.GetComponentsInChildren<Light>(true)) l.color = c;
        }
        private static MeteorSmash s_meteorPf; private static bool s_meteorLooked;
        public static int Meteors;
        private float Meteor(Vector3 p)
        {
            if (!s_meteorLooked)
            {
                s_meteorLooked = true;
                foreach (var m in Resources.FindObjectsOfTypeAll<MeteorSmash>()) if (m != null && !m.gameObject.scene.IsValid() && m.transform.parent == null) { s_meteorPf = m; break; }
                CrowdPlugin.Log.LogInfo("Live-Event: Meteor-Vorlage " + (s_meteorPf != null ? s_meteorPf.name + " (" + s_meteorPf.m_timeToLand.ToString("0.0") + " s)" : "keine"));
            }
            if (s_meteorPf == null) return 0f;
            var go = Instantiate(s_meteorPf.gameObject, p, Quaternion.identity);
            go.transform.localScale = go.transform.localScale * 2.5f;
            Tint(go, new Color(1f, 0.45f, 0.12f));      // Faders Meteore sind gruen - hier Feuer
            var ms = go.GetComponent<MeteorSmash>(); float land = s_meteorPf.m_timeToLand;
            if (ms != null) { ms.m_timeToLand = MeteorSecs; ms.m_spawnDistance = 420f; ms.m_spawnAngle = 55f; land = MeteorSecs; }
            Destroy(go, land + 15f); Meteors++;
            return land;
        }
        private static void Dump()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                var names = ZNetScene.instance.GetPrefabNames(); names.Sort();
                sb.Append("# ZNetScene ").Append(names.Count).Append('\n'); foreach (var n in names) sb.Append(n).Append('\n');
                sb.Append("# MeteorSmash\n"); foreach (var m in Resources.FindObjectsOfTypeAll<MeteorSmash>()) sb.Append(m.gameObject.name).Append(m.gameObject.scene.IsValid() ? " (scene)" : " (asset)").Append(m.transform.parent == null ? " root" : " child").Append(" land ").Append(m.m_timeToLand.ToString("0.0")).Append('\n');
                sb.Append("# ZSFX\n"); var seen = new HashSet<string>();
                foreach (var z in Resources.FindObjectsOfTypeAll<ZSFX>()) { if (z == null || z.gameObject.scene.IsValid()) continue; var root = z.transform.root.gameObject.name; if (seen.Add(root)) sb.Append(root).Append('\n'); }
                sb.Append("# Envs\n"); foreach (var e in EnvMan.instance.m_environments) sb.Append(e.m_name).Append(" aurora ").Append(e.m_auroraIntensityNight.ToString("0.00")).Append(" ps ").Append(e.m_psystems != null ? e.m_psystems.Length : 0).Append(" obj ").Append(e.m_envObject != null ? e.m_envObject.name : "-").Append('\n');
            }
            catch (Exception ex) { sb.Append("FEHLER ").Append(ex.Message); }
            string f = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "vastheim_dump.txt");
            System.IO.File.WriteAllText(f, sb.ToString());
            CrowdPlugin.Log.LogInfo("Live-Event: Liste geschrieben " + f);
        }

        // ---------------------------------------------------------------- 17.12. Kroenung: Champions bekommen Lichtsaeule + Krone + Licht
        private class Champ { public long Uid; public Player P; public GameObject Go; public LineRenderer Beam; public Transform Crown; }
        private readonly List<Champ> m_champs = new List<Champ>(); private float m_champUntil; private static Material s_champMat;
        public static int Crowned;
        private void Crown(float secs, string list)
        {
            foreach (var c in m_champs) if (c.Go != null) Destroy(c.Go);
            m_champs.Clear(); m_champUntil = Time.time + Mathf.Max(5f, secs);
            if (s_champMat == null) s_champMat = new Material(Shader.Find("Sprites/Default") ?? Shader.Find("Legacy Shaders/Particles/Additive"));
            foreach (var t in list.Split(','))
            {
                if (!long.TryParse(t, NumberStyles.Integer, CI, out long uid)) continue;
                var go = new GameObject("VastheimChampion"); var c = new Champ { Uid = uid, Go = go };
                var bg = new GameObject("Beam"); bg.transform.SetParent(go.transform, false);
                c.Beam = bg.AddComponent<LineRenderer>(); c.Beam.material = s_champMat; c.Beam.positionCount = 2; c.Beam.useWorldSpace = true;
                c.Beam.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; c.Beam.receiveShadows = false;
                var cg = new GameObject("Crown"); cg.transform.SetParent(go.transform, false);
                var sr = cg.AddComponent<SpriteRenderer>(); sr.sprite = BountyMark.CrownSprite(); sr.material = s_champMat; sr.color = new Color(1f, 0.86f, 0.42f, 1f); c.Crown = cg.transform;
                var lg = new GameObject("Light"); lg.transform.SetParent(cg.transform, false);
                var l = lg.AddComponent<Light>(); l.type = LightType.Point; l.color = new Color(1f, 0.8f, 0.4f); l.range = 10f; l.intensity = 2.5f; l.shadows = LightShadows.None;
                go.SetActive(false); m_champs.Add(c);
            }
            Crowned++;
            CrowdPlugin.Log.LogInfo("Live-Event: Kroenung, " + m_champs.Count + " Champions, " + secs.ToString("0") + " s");
        }
        private void ChampTick()
        {
            if (m_champs.Count == 0) return;
            if (Time.time > m_champUntil) { foreach (var c in m_champs) if (c.Go != null) Destroy(c.Go); m_champs.Clear(); return; }
            var cam = GameCamera.instance != null ? GameCamera.instance.transform : null; if (cam == null) return;
            foreach (var c in m_champs)
            {
                if (c.P == null || c.P.IsDead())
                {
                    c.P = null;
                    foreach (var p in Player.GetAllPlayers()) { var nv = p != null ? p.GetComponent<ZNetView>() : null; if (nv != null && nv.IsValid() && nv.GetZDO().GetOwner() == c.Uid) { c.P = p; break; } }
                }
                if (c.P == null) { c.Go.SetActive(false); continue; }
                c.Go.SetActive(true);
                var foot = c.P.transform.position; float dist = Vector3.Distance(cam.position, foot);
                float w = Mathf.Max(0.5f, dist * 0.004f), pulse = 0.85f + 0.15f * Mathf.Sin(Time.time * 2.4f);
                c.Beam.startWidth = w; c.Beam.endWidth = w * 0.6f;
                c.Beam.SetPosition(0, foot + Vector3.up * 2.6f); c.Beam.SetPosition(1, foot + Vector3.up * 220f);
                c.Beam.startColor = new Color(1f, 0.86f, 0.45f, 0.7f * pulse); c.Beam.endColor = new Color(1f, 0.75f, 0.3f, 0f);
                c.Crown.position = foot + Vector3.up * (2.45f + 0.08f * Mathf.Sin(Time.time * 3f));
                c.Crown.rotation = Quaternion.LookRotation(c.Crown.position - cam.position);
                c.Crown.localScale = Vector3.one * Mathf.Clamp(dist * 0.035f, 0.5f, 3.5f);
            }
        }

        // ---------------------------------------------------------------- 17.12. Raid mit Schiffen: Ausruestung direkt ins Inventar, Rueckenwind
        public static int Kits, Sails;
        // 19.12. (Generalprobe): Kits haben sich im Inventar gestapelt (jedes Spiel legte ein neues dazu), man hatte nichts gegessen, keine
        // Skills und kein Rested. Die Liste kann jetzt mit Schaltern anfangen (alte Clients ueberspringen sie, weil es keine Gegenstaende sind):
        //   *new            volles Kit: vorher alles aus frueheren Kits aus dem Inventar nehmen (Namen stehen beim Charakter + *wipe=a;b;c)
        //   *eat            die Essen aus dem Kit gleich essen, danach volle Lebens- und Ausdauerleiste
        //   *skills=50      alle Skills mindestens auf diesen Wert        *rested=1500   Rested fuer so viele Sekunden
        // Ohne *new (z. B. Bogen fuers Finale) wird nur ergaenzt: was schon da ist, kommt nicht doppelt.
        private const string KitKey = "vastheim_kit";
        public static int KitRemoved, KitEaten, KitSkills; public static float KitRested;
        private static float Num(string s) => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : 0f;
        private static void GiveKit(string list, string msg = null)
        {
            var p = Player.m_localPlayer; if (p == null || ObjectDB.instance == null || list.Length == 0) return;
            try { ShowFx.SeatFree("Ausruestung"); } catch { }      // ein Spiel beginnt: niemand bleibt auf dem Sitzplatz gesperrt
            var inv = p.GetInventory(); int added = 0, dropped = 0, removed = 0, eaten = 0, raised = 0;
            bool fresh = false, eat = false; float skill = 0f, rested = 0f;
            var parts = new List<string>(); var mine = new HashSet<string>(); var now = new HashSet<string>();
            try { if (p.m_customData.TryGetValue(KitKey, out string old) && !string.IsNullOrEmpty(old)) foreach (var n0 in old.Split(',')) if (n0.Length > 0) mine.Add(n0); } catch { }
            foreach (var e in list.Split(','))
            {
                if (e.StartsWith("*"))
                {
                    if (e == "*new") fresh = true; else if (e == "*eat") eat = true;
                    else if (e.StartsWith("*skills=")) skill = Mathf.Clamp(Num(e.Substring(8)), 0f, 100f);
                    else if (e.StartsWith("*rested=")) rested = Mathf.Clamp(Num(e.Substring(8)), 0f, 7200f);
                    else if (e.StartsWith("*wipe=")) foreach (var n0 in e.Substring(6).Split(';')) if (n0.Length > 0) mine.Add(n0);
                    continue;
                }
                parts.Add(e); var nm = e.Split(':')[0].TrimEnd('!'); if (nm.Length > 0) now.Add(nm);
            }
            if (fresh)
            {
                try
                {
                    foreach (var n0 in now) mine.Add(n0);
                    var rm = new List<ItemDrop.ItemData>();
                    foreach (var it in inv.GetAllItems()) if (it != null && it.m_dropPrefab != null && mine.Contains(it.m_dropPrefab.name)) rm.Add(it);
                    foreach (var it in rm) { try { if (it.m_equipped) p.UnequipItem(it, false); } catch { } try { if (inv.RemoveItem(it)) removed++; } catch { } }
                }
                catch (Exception ex) { CrowdPlugin.Log.LogWarning("Live-Event: altes Kit entfernen: " + ex.Message); }
                mine.Clear();
            }
            foreach (var e in parts)
            {
                var kv = e.Split(':'); if (kv.Length < 1 || kv[0].Length == 0) continue;
                bool force = kv[0].EndsWith("!"); if (force) kv[0] = kv[0].TrimEnd('!');
                int n = kv.Length > 1 && int.TryParse(kv[1], out int nn) ? nn : 1;
                var pf = ObjectDB.instance.GetItemPrefab(kv[0]); var idr = pf != null ? pf.GetComponent<ItemDrop>() : null; if (idr == null) continue;
                mine.Add(kv[0]);
                if (!fresh)
                {
                    // ergaenzen: nichts doppelt
                    int have = 0; ItemDrop.ItemData first = null;
                    foreach (var it in inv.GetAllItems()) if (it != null && it.m_dropPrefab != null && it.m_dropPrefab.name == kv[0]) { have += it.m_stack; if (first == null) first = it; }
                    if (idr.m_itemData.m_shared.m_maxStackSize <= 1) { if (have > 0) { if (force && first != null && !first.m_equipped) { try { p.EquipItem(first, true); } catch { } } continue; } }
                    else n = Mathf.Max(0, n - have);
                }
                int guard = 0;
                while (n > 0 && guard++ < 10)
                {
                    var it = idr.m_itemData.Clone(); it.m_dropPrefab = pf; int st = Mathf.Max(1, Mathf.Min(n, it.m_shared.m_maxStackSize)); it.m_stack = st; it.m_quality = 1;
                    try { it.m_durability = it.GetMaxDurability(); } catch { }
                    n -= st;
                    if (inv.CanAddItem(it) && inv.AddItem(it)) { added++; if (force) { try { p.EquipItem(it, true); } catch { } } else if (it.m_shared.m_maxStackSize <= 1) TryEquip(p, it); }
                    else { try { ItemDrop.DropItem(it, st, p.transform.position + p.transform.forward * 0.8f + Vector3.up, Quaternion.identity); dropped++; } catch { } }
                }
            }
            Kits++;
            try { p.m_customData[KitKey] = string.Join(",", new List<string>(mine).ToArray()); } catch { }
            if (eat)
            {
                try
                {
                    foreach (var it in new List<ItemDrop.ItemData>(inv.GetAllItems()))
                    {
                        if (it == null || it.m_dropPrefab == null || it.m_shared.m_food <= 0f || !now.Contains(it.m_dropPrefab.name)) continue;
                        bool busy = false; int fixedFoods = 0;
                        foreach (var f in p.GetFoods()) { if (f.m_item != null && f.m_item.m_shared.m_name == it.m_shared.m_name && !f.CanEatAgain()) busy = true; if (!f.CanEatAgain()) fixedFoods++; }
                        if (busy || fixedFoods >= 3) continue;
                        if (p.ConsumeItem(inv, it)) eaten++;
                    }
                    p.Heal(p.GetMaxHealth(), false); p.AddStamina(p.GetMaxStamina());
                }
                catch (Exception ex) { CrowdPlugin.Log.LogWarning("Live-Event: essen: " + ex.Message); }
            }
            if (skill > 0f)
            {
                try
                {
                    var sk = p.GetSkills();
                    foreach (Skills.SkillType t in Enum.GetValues(typeof(Skills.SkillType)))
                    {
                        if (t == Skills.SkillType.None || t == Skills.SkillType.All) continue;
                        float cur = sk.GetSkillLevel(t); if (cur >= skill) continue;
                        sk.CheatRaiseSkill(t.ToString(), skill - cur, false); raised++;
                    }
                }
                catch (Exception ex) { CrowdPlugin.Log.LogWarning("Live-Event: Skills: " + ex.Message); }
            }
            if (rested > 0f)
            {
                try
                {
                    int h = "Rested".GetStableHashCode(); var sm = p.GetSEMan();
                    var se = sm.AddStatusEffect(h, true) ?? sm.GetStatusEffect(h);      // schon aktiv: AddStatusEffect gibt null zurueck und setzt nur die Zeit zurueck
                    if (se != null) se.m_ttl = Mathf.Max(se.m_ttl, rested); else rested = -1f;
                }
                catch (Exception ex) { rested = -1f; CrowdPlugin.Log.LogWarning("Live-Event: Rested: " + ex.Message); }
            }
            KitRemoved += removed; KitEaten += eaten; KitSkills += raised; KitRested = rested;
            try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, msg != null ? msg : dropped > 0 ? "YOUR GEAR IS READY\nyour bag was full - the rest lies at your feet" : "YOUR GEAR IS READY\nweapons and armor are on"); } catch { }
            CrowdPlugin.Log.LogInfo("Live-Event: Ausruestung " + added + " Stapel" + (dropped > 0 ? ", " + dropped + " auf den Boden" : "")
                + (fresh ? ", altes Kit raus: " + removed : " (ergaenzt)") + (eat ? ", gegessen " + eaten + " (Essen aktiv " + p.GetFoods().Count + ")" : "")
                + (skill > 0f ? ", Skills auf " + skill.ToString("0") + ": " + raised + " angehoben" : "") + (rested != 0f ? ", Rested " + rested.ToString("0") + " s" : "") + ", Inventar jetzt " + inv.GetAllItems().Count + " Stapel");
        }
        private static void TryEquip(Player p, ItemDrop.ItemData it)
        {
            var t = it.m_shared.m_itemType;
            if (t == ItemDrop.ItemData.ItemType.Helmet || t == ItemDrop.ItemData.ItemType.Chest || t == ItemDrop.ItemData.ItemType.Legs || t == ItemDrop.ItemData.ItemType.Shoulder
                || t == ItemDrop.ItemData.ItemType.Shield || t == ItemDrop.ItemData.ItemType.OneHandedWeapon)
                try { p.EquipItem(it, true); } catch { }
        }
        private static void Sail(float secs)
        {
            var p = Player.m_localPlayer; if (p == null || ObjectDB.instance == null) return;
            StatusEffect se = ObjectDB.instance.GetStatusEffect("GP_Moder".GetStableHashCode());
            if (se == null) foreach (var s in ObjectDB.instance.m_StatusEffects) if (s != null && (s.m_attributes & StatusEffect.StatusAttribute.SailingPower) != 0) { se = s; break; }
            if (se == null) { CrowdPlugin.Log.LogWarning("Live-Event: kein Segel-Effekt gefunden"); return; }
            var inst = p.GetSEMan().AddStatusEffect(se.NameHash(), true);
            if (inst != null && secs > 0f) inst.m_ttl = secs;
            Sails++;
            CrowdPlugin.Log.LogInfo("Live-Event: Rueckenwind (" + se.name + ", " + secs.ToString("0") + " s)" + (inst == null ? " - NICHT gesetzt" : ""));
        }

        // ---------------------------------------------------------------- Walkueren
        private GameObject m_valk; private Vector3 m_l0, m_lTarget, m_lTop; private float m_lT0, m_lDur; private bool m_lifting; private int m_lPhase; private float m_lLogNext;
        private readonly Dictionary<Player, GameObject> m_otherValk = new Dictionary<Player, GameObject>();
        private float m_othersUntil, m_nextOthers;
        private static readonly Quaternion s_valkFlip = Quaternion.Euler(0f, 180f, 0f);      // 19.12.: Walkueren-Modell schaut entlang -Z
        private static readonly Vector3 s_carry = new Vector3(0f, -2.3f, -0.4f);      // Spieler haengt unter der Walkuere
        private void StartLift(Vector3 target, float secs, Vector3 c, float rad)
        {
            m_othersUntil = Time.time + secs + 8f; m_nextOthers = 0f;
            var p = Player.m_localPlayer; if (p == null || p.IsDead()) return;
            Vector3 d = p.transform.position - c; d.y = 0f; if (d.magnitude > rad) return;
            EndLift(true);
            m_l0 = p.transform.position; m_lTarget = target; m_lDur = Mathf.Max(6f, secs); m_lT0 = Time.time; m_lPhase = 0;
            // jeder bekommt einen leicht anderen Landeplatz (nicht alle auf einem Punkt)
            float h = Mathf.Abs(p.GetPlayerID() % 997) / 997f, a = h * Mathf.PI * 2f, rr = 3f + 14f * Mathf.Sqrt((p.GetPlayerID() % 101 + 101) % 101 / 101f);
            m_lTarget += new Vector3(Mathf.Cos(a) * rr, 0f, Mathf.Sin(a) * rr);
            m_lTop = Vector3.Lerp(m_l0, m_lTarget, 0.35f); m_lTop.y = Mathf.Max(m_l0.y, m_lTarget.y) + 35f;
            m_valk = SpawnVisual("Valkyrie", m_l0 + Vector3.up * 40f, Quaternion.LookRotation(-Flat(m_lTarget - m_l0)), 1f);      // 19.12.: das Modell schaut entlang -Z -> umgedreht, sonst fliegt sie rueckwaerts
            m_lifting = true; Lifts++;
            CrowdPlugin.Log.LogInfo("Live-Event: Walkuere holt dich (" + secs.ToString("0") + " s)");
        }
        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 0.001f ? v.normalized : Vector3.forward; }
        private void EndLift(bool abort)
        {
            var p = Player.m_localPlayer;
            if (m_lifting && p != null)
            {
                try { p.SetIntro(false); } catch { }
                if (!abort)
                {
                    p.transform.position = m_lTarget + Vector3.up * 0.3f; var rb = p.GetComponent<Rigidbody>(); if (rb != null) { rb.position = p.transform.position; rb.velocity = Vector3.zero; }
                    try { p.GetComponent<ZSyncTransform>()?.SyncNow(); } catch { }
                }
            }
            m_lifting = false;
            if (m_valk != null) { var v = m_valk; m_valk = null; StartCoroutine(FlyAway(v)); }
        }
        private System.Collections.IEnumerator FlyAway(GameObject v)
        {
            float t0 = Time.time; var dir = -v.transform.forward + Vector3.up * 0.6f;      // 19.12.: in Blickrichtung davon (Modell schaut entlang -Z)
            while (v != null && Time.time - t0 < 5f) { v.transform.position += dir * 18f * Time.deltaTime; yield return null; }
            if (v != null) Destroy(v);
        }
        private Vector3 Bez(Vector3 a, Vector3 b, Vector3 c, float t) { float u = 1f - t; return u * u * a + 2f * u * t * b + t * t * c; }
        private void LiftTick()
        {
            var p = Player.m_localPlayer;
            if (!m_lifting || p == null || m_valk == null) return;
            float el = Time.time - m_lT0;
            Vector3 vp;
            if (el < 2.2f)
            {
                // Walkuere stuerzt herab
                float t = el / 2.2f; t = t * t * (3f - 2f * t);
                vp = Vector3.Lerp(m_l0 + Vector3.up * 40f, m_l0 - s_carry, t);
                m_valk.transform.position = vp;
                return;
            }
            if (m_lPhase == 0) { m_lPhase = 1; try { p.SetIntro(true); } catch { } }
            float u = Mathf.Clamp01((el - 2.2f) / (m_lDur - 2.2f)); float s = u * u * (3f - 2f * u);
            vp = Bez(m_l0 - s_carry, m_lTop, m_lTarget - s_carry, s);
            Vector3 ahead = Bez(m_l0 - s_carry, m_lTop, m_lTarget - s_carry, Mathf.Min(1f, s + 0.02f)) - vp;
            // 19.12.: die Walkuere fliegt waagerecht in Flugrichtung, Nase nur leicht hoch/runter. Vorher zeigte sie genau entlang der Bahn:
            // beim steilen Steigen senkrecht nach oben, beim Sinken steil nach unten ("guckt nach unten").
            Vector3 fl = ahead; fl.y = 0f;
            if (fl.sqrMagnitude > 0.0000001f)
            {
                float pitch = Mathf.Clamp(Mathf.Atan2(ahead.y, fl.magnitude) * Mathf.Rad2Deg, -8f, 18f);
                var want = Quaternion.LookRotation(-fl.normalized) * Quaternion.Euler(pitch, 0f, 0f);      // Gesicht (-Z des Modells) in Flugrichtung, Nase leicht mit der Bahn
                m_valk.transform.rotation = Quaternion.Slerp(m_valk.transform.rotation, want, Time.deltaTime * 3f);
                if (Time.time >= m_lLogNext) { m_lLogNext = Time.time + 4f; CrowdPlugin.Log.LogInfo("Live-Event: Walkuere Flug " + (u * 100f).ToString("0") + " %, Neigung " + Mathf.DeltaAngle(0f, m_valk.transform.eulerAngles.x).ToString("0") + " Grad (Bahn " + (Mathf.Atan2(ahead.y, fl.magnitude) * Mathf.Rad2Deg).ToString("0") + ")"); }
            }
            m_valk.transform.position = vp;
            p.transform.position = vp + s_carry; p.transform.rotation = Quaternion.LookRotation(Flat(ahead.sqrMagnitude > 0.0001f ? ahead : m_valk.transform.forward));
            var rb = p.GetComponent<Rigidbody>(); if (rb != null) { rb.position = p.transform.position; rb.velocity = Vector3.zero; }
            if (u >= 1f) { EndLift(false); CrowdPlugin.Log.LogInfo("Live-Event: gelandet bei " + m_lTarget.ToString("0")); }
        }
        // Walkueren ueber den anderen (die sind im Intro-Zustand und fliegen)
        private static readonly int k_intro = "intro".GetStableHashCode();
        private void OthersTick()
        {
            if (Time.time > m_othersUntil) { if (m_otherValk.Count > 0) { foreach (var v in m_otherValk.Values) if (v != null) Destroy(v); m_otherValk.Clear(); } return; }
            if (Time.time >= m_nextOthers)
            {
                m_nextOthers = Time.time + 0.5f;
                var me = Player.m_localPlayer;
                foreach (var o in Player.GetAllPlayers())
                {
                    if (o == null || o == me || m_otherValk.ContainsKey(o) || m_otherValk.Count >= 60) continue;
                    var nv = o.GetComponent<ZNetView>(); var z = nv != null ? nv.GetZDO() : null;
                    if (z == null || !z.GetBool(k_intro)) continue;
                    var v = SpawnVisual("Valkyrie", o.transform.position - s_carry, o.transform.rotation * s_valkFlip, 1f); if (v != null) m_otherValk[o] = v;
                }
                var gone = new List<Player>();
                foreach (var kv in m_otherValk)
                {
                    var nv = kv.Key != null ? kv.Key.GetComponent<ZNetView>() : null; var z = nv != null ? nv.GetZDO() : null;
                    if (kv.Key == null || z == null || !z.GetBool(k_intro)) gone.Add(kv.Key);
                }
                foreach (var g in gone) { if (m_otherValk.TryGetValue(g, out var v) && v != null) StartCoroutine(FlyAway(v)); m_otherValk.Remove(g); }
            }
            foreach (var kv in m_otherValk)
                if (kv.Key != null && kv.Value != null) { kv.Value.transform.position = Vector3.Lerp(kv.Value.transform.position, kv.Key.transform.position - s_carry, Time.deltaTime * 10f); kv.Value.transform.rotation = Quaternion.Slerp(kv.Value.transform.rotation, kv.Key.transform.rotation * s_valkFlip, Time.deltaTime * 4f); }
        }

        // ---------------------------------------------------------------- jedes Bild
        private void Update()
        {
            ClockTick();
            try { IronRunUi.Tick(); } catch (Exception e) { if (IronRunUi.Errors++ < 5) CrowdPlugin.Log.LogWarning("Eisenlauf: " + e.Message); }
            float now = Time.time, ft = m_ft;
            foreach (var g in m_g.Values)
            {
                if (g.Go == null) continue;
                if (MoveSpecial(g, ft)) { }
                else if (g.Orbit)
                {
                    float e = (g.S0 + g.W * (ft - g.OT0)) * Mathf.Deg2Rad;
                    var pos = g.C + new Vector3(Mathf.Sin(e), 0f, Mathf.Cos(e)) * g.R;
                    var tan = new Vector3(Mathf.Cos(e), 0f, -Mathf.Sin(e)) * Mathf.Sign(g.W == 0f ? 1f : g.W);
                    float dts = Time.deltaTime * m_scale;
                    g.Go.transform.position = Vector3.Lerp(g.Go.transform.position, pos, Mathf.Clamp01(dts * 2.5f));
                    g.Go.transform.rotation = Quaternion.Slerp(g.Go.transform.rotation, Quaternion.LookRotation(tan) * Quaternion.Euler(0f, 0f, -18f * Mathf.Sign(g.W)), dts * 2f);
                    if (g.ODur > 0f && ft - g.OT0 > g.ODur) g.Orbit = false;
                }
                else if (g.Dur > 0f)
                {
                    float t = Mathf.Clamp01((ft - g.T0) / g.Dur); float s = t * t * (3f - 2f * t);
                    g.Go.transform.position = Vector3.Lerp(g.From, g.To, s);
                    g.Go.transform.rotation = Quaternion.Euler(0f, Mathf.LerpAngle(g.YawFrom, g.YawTo, s), 0f);
                    if (t >= 1f) g.Dur = 0f;
                }
                FaceTick(g, now);
            }
            try { BattleTick(now); } catch (Exception e) { if (s_battleErr++ < 5) CrowdPlugin.Log.LogWarning("Live-Event Kampf: " + e); }
            if (now < m_shakeUntil && GameCamera.instance != null)
                GameCamera.instance.AddShake(GameCamera.instance.transform.position, 50f, m_shake * Mathf.Clamp01((m_shakeUntil - now) / 1.5f), false);
            for (int i = m_meteors.Count - 1; i >= 0; i--)
            {
                if (m_meteors[i].Key > now) continue;
                var p = m_meteors[i].Value; m_meteors.RemoveAt(i);
                float land = 0f;
                try { land = Meteor(p); } catch { land = 0f; }
                if (land <= 0f) { try { ShowFx.Bolt(p + Vector3.up * 2f); } catch { } if (GameCamera.instance != null) GameCamera.instance.AddShake(p, 80f, 1.2f, false); }
                else m_later.Add(new KeyValuePair<float, Vector3>(now + land, p));
            }
            for (int i = m_later.Count - 1; i >= 0; i--)
            {
                if (m_later[i].Key > now) continue;
                var p = m_later[i].Value; m_later.RemoveAt(i);
                if (GameCamera.instance != null) GameCamera.instance.AddShake(p, 160f, 2.2f, false);
                if (s_impactFx.Length > 0) { try { PlayFx(s_impactFx, p, 3f, false); } catch { } }
            }
            try { OthersTick(); } catch { }
            try { ChampTick(); } catch { }
        }
        private readonly List<KeyValuePair<float, Vector3>> m_later = new List<KeyValuePair<float, Vector3>>();
        private void LateUpdate() { try { LiftTick(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Walkuere: " + e.Message); EndLift(true); } }
        private void FixedUpdate() { if (m_lifting) { var p = Player.m_localPlayer; var rb = p != null ? p.GetComponent<Rigidbody>() : null; if (rb != null) rb.velocity = Vector3.zero; } }
    }
}
