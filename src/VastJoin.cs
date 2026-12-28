using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace RustyCrowd
{
    // 09.12. (Client 0.6.2): "Join Vastheim" - ein Klick im Hauptmenue statt Server hinzufuegen / IP tippen.
    //  Hauptmenue: Karte mit Realm-Status (offen / oeffnet in / zu, Spieler online) aus vastheim.com/live/status.json und grossem Button.
    //  Klick: Valheims eigener "Beitreten"-Weg (ProceedJoinRequest) -> Charakter-Bildschirm im Vastheim-Look (Rasse/Klasse als
    //  "coming soon", eigene Musik). Hat der Spieler noch keinen Vastheim-Charakter, geht gleich "neuer Charakter" auf; nach dem
    //  Erstellen geht es ohne weiteren Klick los. Dann Ladebildschirm mit Artwork, Tipps und Fortschritt bis zum Spawn.
    //  Alles nur Oberflaeche: wer nicht updatet oder per IP joint, merkt nichts. Fehler hier duerfen das Spiel nie stoeren (try/catch).
    public static class VastJoin
    {
        public const string Version = "0.6.6";
        public static ConfigEntry<bool> CfgButton;
        public static ConfigEntry<string> CfgAddress, CfgStatusUrl, CfgMusicSelect, CfgMusicLoad;

        public static bool Mode;                 // Spieler kam ueber den Button -> Charakter-Bildschirm im Vastheim-Look
        public static string Via = "ip";         // fuer den Server: wie gejoint
        public static bool Fresh;                // mit einem ueber den Button erstellten Charakter
        public static bool Dev;                  // -vastui_dev: Befehlsdatei fuer Tests (Screenshots, Klicks)

        static readonly MethodInfo s_proceed = AccessTools.Method(typeof(FejdStartup), "ProceedJoinRequest");
        static readonly FieldInfo s_profiles = AccessTools.Field(typeof(FejdStartup), "m_profiles");
        static readonly FieldInfo s_index = AccessTools.Field(typeof(FejdStartup), "m_profileIndex");
        static readonly MethodInfo s_setSel = AccessTools.Method(typeof(FejdStartup), "SetSelectedProfile");
        static readonly MethodInfo s_startMusic = AccessTools.Method(typeof(MusicMan), "StartMusic", new[] { typeof(string) });

        public static void Init(ConfigFile cfg, Harmony h)
        {
            CfgButton = cfg.Bind("Vastheim", "JoinButton", true, "Show the Join Vastheim button in the main menu");
            CfgAddress = cfg.Bind("Vastheim", "JoinAddress", "46.62.200.6:2456", "Server the Join Vastheim button connects to");
            CfgStatusUrl = cfg.Bind("Vastheim", "StatusUrl", "https://vastheim.com/live/status.json", "Live realm status shown on the button (players online, opening time). Empty = off");
            CfgMusicSelect = cfg.Bind("Vastheim", "CharacterMusic", "Mistlands,HomeBase,Plains", "Music on the Vastheim character screen (parts of Valheim track names, first found is used)");
            CfgMusicLoad = cfg.Bind("Vastheim", "LoadingMusic", "Sailing4,Dawn,Meadows", "Music on the Vastheim loading screen");
            VastMenuStyle.Init(cfg);
            Dev = Array.Exists(Environment.GetCommandLineArgs(), a => a.Equals("-vastui_dev", StringComparison.OrdinalIgnoreCase));
            try { h.PatchAll(typeof(VastJoinPatches)); CrowdPlugin.Log.LogInfo("Join-Button: bereit (" + CfgAddress.Value + ")"); }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Join-Button Patches: " + e.Message); }
            try { h.PatchAll(typeof(GraveLock)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Grab-Sperre: " + e.Message); }
            if (Dev)
            {
                try
                {
                    foreach (var t in new[] { typeof(FejdStartup), AccessTools.TypeByName("CinematicsManager") })
                    {
                        var m = t == null ? null : AccessTools.Method(t, "TryPlayIntroCinematic");
                        if (m != null) { h.Patch(m, prefix: new HarmonyMethod(typeof(VastJoin), nameof(NoIntro))); CrowdPlugin.Log.LogInfo("vastui_dev: Intro-Film aus (" + t.Name + ")"); }
                    }
                }
                catch (Exception e) { CrowdPlugin.Log.LogWarning("vastui_dev Intro: " + e.Message); }
            }
        }

        // ---- Charaktere, die ueber den Button entstanden sind (nur Dateinamen, in BepInEx\config)
        static string ListPath => Path.Combine(Paths.ConfigPath, "vastheim_characters.txt");
        public static HashSet<string> Chars()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { if (File.Exists(ListPath)) foreach (var l in File.ReadAllLines(ListPath)) if (l.Trim().Length > 0) s.Add(l.Trim()); } catch { }
            return s;
        }
        public static void AddChar(string file)
        {
            try { var s = Chars(); if (s.Add(file)) File.AppendAllText(ListPath, file + Environment.NewLine); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Charakterliste: " + e.Message); }
        }

        static string UsedPath => Path.Combine(Paths.ConfigPath, "vastheim_characters_used.txt");
        public static List<string> Used()
        {
            var l = new List<string>();
            try { if (File.Exists(UsedPath)) foreach (var x in File.ReadAllLines(UsedPath)) if (x.Trim().Length > 0) l.Add(x.Trim()); } catch { }
            return l;
        }
        public static void AddUsed(string file)
        {
            try
            {
                var l = Used(); l.RemoveAll(x => string.Equals(x, file, StringComparison.OrdinalIgnoreCase)); l.Add(file);
                if (l.Count > 20) l.RemoveRange(0, l.Count - 20);
                File.WriteAllLines(UsedPath, l);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Charakterliste (benutzt): " + e.Message); }
        }

        public static string Info() { return "via=" + Via + ",fresh=" + (Fresh ? 1 : 0) + ",ver=" + Version; }

        // ---- Klick auf den Button
        public static void Click()
        {
            try
            {
                var fs = FejdStartup.instance; if (fs == null) return;
                Mode = true; Via = "button"; Fresh = false;
                VastSound.Click();
                var jd = new ServerJoinData(new ServerJoinDataDedicated(CfgAddress.Value.Trim()));
                CrowdPlugin.Log.LogInfo("Join-Button: " + CfgAddress.Value + " (Realm " + VastStatus.Realm + ")");
                s_proceed.Invoke(fs, new object[] { jd });
            }
            catch (Exception e) { Mode = false; CrowdPlugin.Log.LogWarning("Join-Button Klick: " + e); }
        }

        // Charakterauswahl geht im Vastheim-Modus auf: vorhandenen Vastheim-Charakter waehlen, sonst gleich "neuer Charakter"
        public static void OnCharacterScreen(FejdStartup fs)
        {
            if (!Mode) return;
            try
            {
                var list = s_profiles.GetValue(fs) as List<PlayerProfile>;
                var mine = Chars(); string pick = null;
                // zuletzt in Vastheim gespielte Figur zuerst (11.12.), sonst die zuletzt ueber den Button erstellte
                var used = Used();
                if (list != null) for (int u = used.Count - 1; u >= 0 && pick == null; u--) foreach (var pp in list) if (string.Equals(pp.GetFilename(), used[u], StringComparison.OrdinalIgnoreCase)) { pick = pp.GetFilename(); break; }
                if (list != null && pick == null) for (int i = list.Count - 1; i >= 0; i--) if (mine.Contains(list[i].GetFilename())) { pick = list[i].GetFilename(); break; }
                if (pick != null) { s_setSel.Invoke(fs, new object[] { pick }); CrowdPlugin.Log.LogInfo("Join-Button: Vastheim-Charakter " + pick + " gewaehlt"); }
                else { fs.OnCharacterNew(); CrowdPlugin.Log.LogInfo("Join-Button: noch kein Vastheim-Charakter -> neu erstellen"); }
                PlayMusic(CfgMusicSelect.Value, false);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Join-Button Charakter: " + e.Message); }
        }

        public static void Select(FejdStartup fs, string file) { s_setSel.Invoke(fs, new object[] { file }); }

        public static string SelectedFile(FejdStartup fs)
        {
            try
            {
                var list = s_profiles.GetValue(fs) as List<PlayerProfile>; int i = (int)s_index.GetValue(fs);
                return list != null && i >= 0 && i < list.Count ? list[i].GetFilename() : null;
            }
            catch { return null; }
        }

        public static void Leave()
        {
            if (!Mode) return;
            Mode = false;
            try { if (MusicMan.instance != null && Game.instance == null) MusicMan.instance.TriggerMusic("menu"); } catch { }
        }

        // ---- Musik: Valheims eigene Stuecke, gesucht ueber Teile des Namens (Stueck oder Clip)
        public static string FindMusic(string wanted)
        {
            var mm = MusicMan.instance; if (mm == null || wanted == null) return null;
            foreach (var part in wanted.Split(','))
            {
                string w = part.Trim(); if (w.Length == 0) continue;
                foreach (var m in mm.m_music)
                {
                    if (m == null) continue;
                    if (m.m_name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return m.m_name;
                    if (m.m_clips != null) foreach (var c in m.m_clips) if (c != null && c.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return m.m_name;
                }
            }
            return null;
        }
        public static bool NoIntro() => false;
        public static string LoadingMusic;
        public static void PlayMusic(string wanted, bool loading)
        {
            try
            {
                string n = FindMusic(wanted);
                CrowdPlugin.Log.LogInfo("Join-Button Musik (" + (loading ? "Laden" : "Charakter") + "): " + (n ?? "nicht gefunden: " + wanted));
                if (n == null) return;
                if (loading) LoadingMusic = n;
                else MusicMan.instance.TriggerMusic(n);
            }
            catch { }
        }
        public static bool StartMusicNow(string n) { try { return (bool)s_startMusic.Invoke(MusicMan.instance, new object[] { n }); } catch { return false; } }

        public static void LogMusic()
        {
            try
            {
                var sb = new System.Text.StringBuilder("Musik-Stuecke:");
                foreach (var m in MusicMan.instance.m_music) { sb.Append(" ").Append(m.m_name).Append("["); if (m.m_clips != null) foreach (var c in m.m_clips) if (c != null) sb.Append(c.name).Append(";"); sb.Append("]"); }
                CrowdPlugin.Log.LogInfo(sb.ToString());
            }
            catch { }
        }
    }

    // ======================================================================================== Status von vastheim.com
    public static class VastStatus
    {
        public static string Realm = "unknown";     // open / closed / offline / unknown
        public static int Players;
        public static long OpensAt;                 // Unix-Sekunden, 0 = unbekannt
        public static string Message = "", Latest = "";
        public static float FetchedAt = -100f;
        static bool s_busy;

        public static IEnumerator Fetch()
        {
            if (s_busy) yield break;
            string url = VastJoin.CfgStatusUrl.Value;
            if (string.IsNullOrEmpty(url)) yield break;
            s_busy = true;
            var rq = UnityWebRequest.Get(url + "?t=" + DateTime.UtcNow.Ticks / 10000000);
            rq.timeout = 6;
            yield return rq.SendWebRequest();
            try
            {
                if (rq.result == UnityWebRequest.Result.Success) Parse(rq.downloadHandler.text);
                else if (FetchedAt < 0f) Realm = "unknown";
            }
            catch { }
            finally { s_busy = false; rq.Dispose(); }
        }

        static string Str(string j, string k) { var m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : null; }
        static double Num(string j, string k) { var m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*(-?[0-9.]+)"); return m.Success ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : -1; }

        public static void Parse(string j)
        {
            Realm = Str(j, "realm") ?? "unknown";
            Players = Math.Max(0, (int)Num(j, "players"));
            double o = Num(j, "opens_at"); OpensAt = o > 0 ? (long)o : 0;
            Message = Str(j, "message") ?? ""; Latest = Str(j, "client_latest") ?? "";
            FetchedAt = Time.unscaledTime;
        }

        public static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; }

        public static bool NewerAvailable()
        {
            try { return Latest.Length > 0 && new System.Version(Latest) > new System.Version(VastJoin.Version); } catch { return false; }
        }
    }

    // ======================================================================================== Bausteine (Texturen, Schriften)
    public static class VastUI
    {
        public static readonly Color Gold = new Color32(232, 196, 116, 255);
        public static readonly Color GoldDim = new Color32(201, 163, 90, 255);
        public static readonly Color Ink = new Color32(26, 19, 10, 255);
        public static readonly Color Text = new Color32(236, 229, 214, 255);
        public static readonly Color Muted = new Color32(166, 158, 142, 255);
        public static readonly Color Green = new Color32(118, 214, 120, 255);
        public static readonly Color Amber = new Color32(240, 176, 70, 255);
        public static readonly Color Gray = new Color32(140, 140, 140, 255);

        static Sprite s_panel, s_panelSel, s_button, s_glow, s_dot, s_pill, s_white, s_vignette, s_bar;
        static TMP_FontAsset s_head, s_body;

        static Texture2D Tex(int w, int h) { var t = new Texture2D(w, h, TextureFormat.RGBA32, false); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear; return t; }

        // abgerundetes Rechteck: Fuellung (oben/unten Verlauf), Rand, Radius
        static Sprite Rounded(int size, int radius, Color top, Color bottom, Color border, int bw, Color? hi = null)
        {
            var t = Tex(size, size); var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float fx = Mathf.Min(x + 0.5f, size - x - 0.5f), fy = Mathf.Min(y + 0.5f, size - y - 0.5f);
                    float d;      // Abstand zum Rand (innen positiv)
                    if (fx < radius && fy < radius) d = radius - Vector2.Distance(new Vector2(fx, fy), new Vector2(radius, radius));
                    else d = Mathf.Min(fx, fy);
                    float a = Mathf.Clamp01(d + 0.5f);
                    Color c = Color.Lerp(bottom, top, y / (float)(size - 1));
                    if (hi.HasValue && y == size - bw - 2) c = Color.Lerp(c, hi.Value, 0.6f);
                    if (d < bw) c = border;
                    c.a *= a;
                    px[y * size + x] = c;
                }
            t.SetPixels(px); t.Apply();
            int b = Mathf.Max(radius, bw) + 2;
            return Sprite.Create(t, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
        }

        static Sprite Radial(int size, float pow)
        {
            var t = Tex(size, size); var px = new Color[size * size]; float r = size / 2f;
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)) / r;
                    px[y * size + x] = new Color(1, 1, 1, Mathf.Pow(Mathf.Clamp01(1f - d), pow));
                }
            t.SetPixels(px); t.Apply();
            return Sprite.Create(t, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        static Sprite Vignette()
        {
            int w = 256, h = 144; var t = Tex(w, h); var px = new Color[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    float dx = (x + 0.5f) / w - 0.5f, dy = (y + 0.5f) / h - 0.5f;
                    float d = Mathf.Sqrt(dx * dx * 1.2f + dy * dy * 2.2f);
                    float a = Mathf.Clamp01((d - 0.22f) * 1.6f);
                    float bottom = Mathf.Clamp01((0.38f - (y + 0.5f) / h) * 2.6f);        // unten dunkler (fuer Text)
                    px[y * w + x] = new Color(0, 0, 0, Mathf.Clamp01(a * 0.85f + bottom * 0.75f));
                }
            t.SetPixels(px); t.Apply();
            return Sprite.Create(t, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f));
        }

        public static Sprite Panel => s_panel ?? (s_panel = Rounded(64, 10, new Color32(28, 25, 22, 236), new Color32(12, 11, 10, 242), new Color32(176, 140, 72, 255), 2));
        public static Sprite PanelSel => s_panelSel ?? (s_panelSel = Rounded(64, 10, new Color32(70, 55, 28, 240), new Color32(34, 27, 16, 246), new Color32(240, 204, 120, 255), 3));
        public static Sprite Button => s_button ?? (s_button = Rounded(64, 12, new Color32(250, 220, 146, 255), new Color32(170, 118, 40, 255), new Color32(92, 62, 22, 255), 2, new Color32(255, 246, 214, 255)));
        public static Sprite Pill => s_pill ?? (s_pill = Rounded(32, 15, new Color32(60, 56, 50, 235), new Color32(42, 39, 35, 235), new Color32(110, 100, 84, 255), 1));
        public static Sprite Glow => s_glow ?? (s_glow = Radial(128, 2.2f));
        public static Sprite Dot => s_dot ?? (s_dot = Radial(32, 0.25f));
        public static Sprite VignetteSprite => s_vignette ?? (s_vignette = Vignette());
        public static Sprite White
        {
            get
            {
                if (s_white != null) return s_white;
                var t = Tex(4, 4); var px = new Color[16]; for (int i = 0; i < 16; i++) px[i] = Color.white; t.SetPixels(px); t.Apply();
                return s_white = Sprite.Create(t, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            }
        }
        public static Sprite Bar => s_bar ?? (s_bar = Rounded(32, 7, new Color32(255, 222, 140, 255), new Color32(190, 130, 46, 255), new Color32(120, 84, 30, 255), 1));

        public static TMP_FontAsset Head { get { if (s_head == null) PickFonts(); return s_head; } }
        public static TMP_FontAsset Body { get { if (s_body == null) PickFonts(); return s_body; } }
        static void PickFonts()
        {
            var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            var names = new List<string>();
            foreach (var f in all) { if (f == null) continue; names.Add(f.name); }
            TMP_FontAsset Find(params string[] keys) { foreach (var k in keys) foreach (var f in all) if (f != null && f.name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return f; return null; }
            s_head = Find("Norsebold", "Norse-Bold", "Norse") ?? TMP_Settings.defaultFontAsset;
            s_body = Find("AveriaSerifLibre-Bold", "Averia", "Norse") ?? TMP_Settings.defaultFontAsset;
            CrowdPlugin.Log.LogInfo("Join-Button Schriften: Titel " + (s_head ? s_head.name : "-") + ", Text " + (s_body ? s_body.name : "-") + " | vorhanden: " + string.Join(", ", names.ToArray()));
        }

        // ---- Bausteine
        public static GameObject Canvas(string name, int order, Transform parent = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null) go.transform.SetParent(parent, false);
            var c = go.AddComponent<Canvas>(); c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = order;
            var s = go.AddComponent<CanvasScaler>(); s.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; s.referenceResolution = new Vector2(1920, 1080); s.matchWidthOrHeight = 0.5f;
            go.AddComponent<GraphicRaycaster>();
            return go;
        }

        public static RectTransform Rect(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform)); go.transform.SetParent(parent, false);
            var r = (RectTransform)go.transform; r.anchorMin = r.anchorMax = anchor; r.pivot = pivot; r.anchoredPosition = pos; r.sizeDelta = size;
            return r;
        }
        public static RectTransform Stretch(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform)); go.transform.SetParent(parent, false);
            var r = (RectTransform)go.transform; r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = r.offsetMax = Vector2.zero;
            return r;
        }
        public static Image Img(RectTransform r, Sprite s, Color c, bool sliced = true)
        {
            var i = r.gameObject.AddComponent<Image>(); i.sprite = s; i.color = c; i.type = sliced ? Image.Type.Sliced : Image.Type.Simple; i.raycastTarget = false;
            return i;
        }
        public static TextMeshProUGUI Txt(RectTransform r, string text, float size, Color c, bool head = false, TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            var t = r.gameObject.AddComponent<TextMeshProUGUI>();
            var f = head ? Head : Body; if (f != null) t.font = f;
            t.text = text; t.fontSize = size; t.color = c; t.alignment = align; t.enableWordWrapping = true; t.raycastTarget = false; t.richText = true;
            t.overflowMode = TextOverflowModes.Overflow;
            return t;
        }
        public static TextMeshProUGUI Label(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size, string text, float fs, Color c, bool head = false, TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            return Txt(Rect(parent, name, anchor, pivot, pos, size), text, fs, c, head, align);
        }
        public static void Outline(TextMeshProUGUI t, float w, Color c)
        {
            try { t.outlineWidth = w; t.outlineColor = c; } catch { }
        }
    }

    // ======================================================================================== Klang (kleiner Klick)
    public static class VastSound
    {
        public static void Click()
        {
            try
            {
                // Valheims eigener Knopf-Klang, falls vorhanden
                var fs = FejdStartup.instance; if (fs == null) return;
                var src = fs.GetComponentInChildren<ButtonSfx>(true);
                if (src != null && src.m_sfxPrefab != null) UnityEngine.Object.Instantiate(src.m_sfxPrefab);
            }
            catch { }
        }
    }

    // ======================================================================================== Knopf mit Leuchten und Pulsieren
    public class VastButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        public Image Glow; public RectTransform Body; public bool Pulse; public float Hover, Press;
        bool m_over, m_down;
        public void OnPointerEnter(PointerEventData e) { m_over = true; }
        public void OnPointerExit(PointerEventData e) { m_over = false; m_down = false; }
        public void OnPointerDown(PointerEventData e) { m_down = true; }
        public void OnPointerUp(PointerEventData e) { m_down = false; }
        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            Hover = Mathf.MoveTowards(Hover, m_over ? 1f : 0f, dt * 6f);
            Press = Mathf.MoveTowards(Press, m_down ? 1f : 0f, dt * 12f);
            float pulse = Pulse ? (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 2.4f)) : 0f;
            if (Body != null) Body.localScale = Vector3.one * (1f + 0.035f * Hover - 0.03f * Press);
            if (Glow != null) { var c = Glow.color; c.a = 0.16f + 0.30f * pulse + 0.45f * Hover; Glow.color = c; Glow.rectTransform.localScale = Vector3.one * (1f + 0.05f * pulse + 0.06f * Hover); }
        }
    }

    // ======================================================================================== Karte im Hauptmenue
    public class VastMenu : MonoBehaviour
    {
        GameObject m_root; RectTransform m_card;
        TextMeshProUGUI m_status, m_sub, m_btnText, m_note; Image m_dot; VastButton m_btn; CanvasGroup m_group;
        float m_nextFetch, m_show;
        public static VastMenu Instance;

        void OnDestroy() { if (m_root != null) Destroy(m_root); VastMenuStyle.Reset(); }

        void Start()
        {
            Instance = this;
            try { Build(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Join-Button aufbauen: " + e); enabled = false; }
            try { VastMenuStyle.Apply(FejdStartup.instance); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Menue: " + e.Message); }
            try { VastJoin.LogMusic(); } catch { }
        }

        void Build()
        {
            m_root = VastUI.Canvas("VastheimMenu", 40);   // eigene Wurzel: unter FejdStartup waere es ein 100x100-Unter-Canvas
            m_group = m_root.AddComponent<CanvasGroup>(); m_group.alpha = 0f;
            // Karte rechts, vertikal mittig
            m_card = VastUI.Rect(m_root.transform, "Card", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-90f, 10f), new Vector2(470f, 316f));
            var glowBack = VastUI.Rect(m_card, "Aura", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760f, 560f));
            VastUI.Img(glowBack, VastUI.Glow, new Color(0.95f, 0.70f, 0.30f, 0.10f), false);
            VastUI.Img(m_card, VastUI.Panel, Color.white);
            var title = VastUI.Label(m_card, "Title", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, -20f), new Vector2(440f, 70f), "VASTHEIM", 60f, VastUI.Gold, true);
            VastUI.Outline(title, 0.18f, new Color(0.12f, 0.08f, 0.03f, 1f));
            m_sub = VastUI.Label(m_card, "Sub", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, -88f), new Vector2(440f, 26f), "1,000 VIKINGS  ·  ONE SERVER", 19f, VastUI.Muted);
            m_sub.characterSpacing = 6f;
            var sep = VastUI.Rect(m_card, "Sep", new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0, -120f), new Vector2(330f, 2f));
            VastUI.Img(sep, VastUI.White, new Color(0.91f, 0.77f, 0.45f, 0.45f), false);
            var gem = VastUI.Rect(m_card, "Gem", new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0, -120f), new Vector2(9f, 9f));
            gem.localRotation = Quaternion.Euler(0, 0, 45f);
            VastUI.Img(gem, VastUI.White, VastUI.Gold, false);
            // Realm-Zeile
            var row = VastUI.Rect(m_card, "Realm", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, -136f), new Vector2(420f, 30f));
            var dotR = VastUI.Rect(row, "Dot", new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(24f, 0f), new Vector2(18f, 18f));
            m_dot = VastUI.Img(dotR, VastUI.Dot, VastUI.Gray, false);
            m_status = VastUI.Label(row, "Text", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(42f, 0f), new Vector2(370f, 30f), "checking realm …", 21f, VastUI.Text, false, TextAlignmentOptions.MidlineLeft);
            // grosser Knopf
            var btnR = VastUI.Rect(m_card, "Join", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 56f), new Vector2(390f, 84f));
            var glow = VastUI.Rect(btnR, "Glow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(560f, 230f));
            var glowImg = VastUI.Img(glow, VastUI.Glow, new Color(1f, 0.78f, 0.36f, 0.2f), false);
            var body = VastUI.Rect(btnR, "Body", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(390f, 84f));
            var img = VastUI.Img(body, VastUI.Button, Color.white); img.raycastTarget = true;
            var b = body.gameObject.AddComponent<UnityEngine.UI.Button>(); b.targetGraphic = img; b.transition = Selectable.Transition.None;
            b.onClick.AddListener(VastJoin.Click);
            m_btnText = VastUI.Label(body, "Label", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 2f), new Vector2(380f, 80f), "JOIN VASTHEIM", 40f, VastUI.Ink, true);
            m_btn = body.gameObject.AddComponent<VastButton>(); m_btn.Glow = glowImg; m_btn.Body = body;
            m_note = VastUI.Label(m_card, "Note", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 14f), new Vector2(440f, 26f), "", 17f, VastUI.Muted);
        }

        void Update()
        {
            if (m_root == null) return;
            var fs = FejdStartup.instance;
            bool want = VastJoin.CfgButton.Value && VastMenuStyle.CfgJoin.Value == 0 && fs != null && fs.m_mainMenu != null && fs.m_mainMenu.activeInHierarchy && !UnifiedPopup.IsVisible()
                        && Settings.instance == null && (fs.m_creditsPanel == null || !fs.m_creditsPanel.activeInHierarchy) && (fs.m_changeLog == null || !fs.m_changeLog.activeInHierarchy);
            m_show = Mathf.MoveTowards(m_show, want ? 1f : 0f, Time.unscaledDeltaTime * 3f);
            m_group.alpha = m_show; m_group.interactable = m_group.blocksRaycasts = m_show > 0.6f;
            if (want && VastJoin.Mode) VastJoin.Leave();       // zurueck im Hauptmenue
            // Status auch holen, wenn die Karte gerade nicht zu sehen ist (Intro-Film, Charakter-Bildschirm)
            if (Time.unscaledTime >= m_nextFetch) { m_nextFetch = Time.unscaledTime + (VastStatus.Realm == "unknown" ? 5f : 20f); StartCoroutine(VastStatus.Fetch()); }
            Refresh();
        }

        void Refresh()
        {
            string realm = VastStatus.Realm; long now = VastStatus.Now();
            m_btn.Pulse = realm == "open";
            if (realm == "open")
            {
                m_dot.color = VastUI.Green;
                m_status.text = "<color=#7BD67F>REALM OPEN</color>  ·  " + VastStatus.Players.ToString("N0") + (VastStatus.Players == 1 ? " viking" : " vikings") + " online";
            }
            else if (realm == "closed" && VastStatus.OpensAt > now)
            {
                long s = VastStatus.OpensAt - now;
                m_dot.color = VastUI.Amber;
                m_status.text = "<color=#F0B046>REALM OPENS IN</color>  " + (s / 3600).ToString("0") + ":" + (s / 60 % 60).ToString("00") + ":" + (s % 60).ToString("00");
            }
            else if (realm == "closed")
            {
                m_dot.color = VastUI.Amber;
                m_status.text = "<color=#F0B046>REALM CLOSED</color>  ·  next test on discord";
            }
            else if (realm == "offline")
            {
                m_dot.color = VastUI.Gray; m_status.text = "REALM OFFLINE  ·  next test on discord";
            }
            else { m_dot.color = VastUI.Gray; m_status.text = "realm status unknown"; }
            try
            {
                string g;
                if (realm == "open") g = "<color=#8FE08A>Realm open</color>  ·  " + VastStatus.Players.ToString("N0") + (VastStatus.Players == 1 ? " viking" : " vikings") + " online";
                else if (realm == "closed" && VastStatus.OpensAt > now) { long s2 = VastStatus.OpensAt - now; g = "<color=#FFB347>Realm opens in " + (s2 / 3600).ToString("0") + ":" + (s2 / 60 % 60).ToString("00") + ":" + (s2 % 60).ToString("00") + "</color>"; }
                else if (realm == "closed") g = "<color=#FFB347>Realm closed</color>  ·  next test on discord";
                else if (realm == "offline") g = "<color=#B0A898>Realm offline</color>  ·  next test on discord";
                else g = "<color=#B0A898>checking realm ...</color>";
                if (VastStatus.NewerAvailable()) g += "\n<size=16><color=#FFB347>update available: " + VastStatus.Latest + "</color></size>";
                VastMenuStyle.Refresh(g, realm == "open");
            }
            catch { }
            float blink = 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * 3f);
            var dc = m_dot.color; dc.a = realm == "open" ? blink : 1f; m_dot.color = dc;
            string note = VastStatus.NewerAvailable() ? "<color=#F0B046>update available: " + VastStatus.Latest + "</color>  ·  you have " + VastJoin.Version
                        : (VastStatus.Message.Length > 0 ? VastStatus.Message : "client " + VastJoin.Version);
            m_note.text = note;
        }
    }

    // ======================================================================================== Charakter-Bildschirm im Vastheim-Look
    public class VastCharScreen : MonoBehaviour
    {
        GameObject m_root; CanvasGroup m_group; TextMeshProUGUI m_title, m_realm, m_hint; float m_show; bool m_newMode;
        static readonly string[] Races = { "VIKING", "DWARF", "ELF", "JOTUNN" };
        static readonly string[] RaceText = { "the first people of Vastheim", "", "", "" };
        static readonly string[] Classes = { "WARRIOR", "RANGER", "MYSTIC", "SHIELDMAIDEN" };

        void Start() { try { Build(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Charakterbild: " + e); enabled = false; } }
        void OnDestroy() { if (m_root != null) Destroy(m_root); }

        void Build()
        {
            m_root = VastUI.Canvas("VastheimCharacter", 45);
            m_group = m_root.AddComponent<CanvasGroup>(); m_group.alpha = 0f; m_group.interactable = false; m_group.blocksRaycasts = false;
            // Kopf oben links (oben mittig steht Valheims eigener Titel); dunkler Schein dahinter, damit es vor hellem Feuer lesbar bleibt
            var shadeTop = VastUI.Rect(m_root.transform, "ShadeTop", new Vector2(0f, 1f), new Vector2(0.5f, 0.5f), new Vector2(300f, -80f), new Vector2(1100f, 420f));
            VastUI.Img(shadeTop, VastUI.Glow, new Color(0f, 0f, 0f, 0.78f), false);
            var shadeBot = VastUI.Rect(m_root.transform, "ShadeBot", new Vector2(0f, 0f), new Vector2(0.5f, 0.5f), new Vector2(300f, 40f), new Vector2(1000f, 260f));
            VastUI.Img(shadeBot, VastUI.Glow, new Color(0f, 0f, 0f, 0.7f), false);
            // Vastheim-Logo wie im Hauptmenue (Valheim zeigt oben mittig selbst "New Character")
            var logo = VastMenuStyle.LogoImage(m_root.transform, new Vector2(44f, -18f), 190f);
            float below = logo != null ? -18f - 190f - 4f : -40f;
            m_realm = VastUI.Label(m_root.transform, "Realm", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(96f, below), new Vector2(700f, 28f), "", 19f, VastUI.Text, false, TextAlignmentOptions.TopLeft);
            try { var fs0 = FejdStartup.instance; var src = fs0 != null && fs0.m_csStartButton != null ? fs0.m_csStartButton.GetComponentInChildren<TextMeshProUGUI>(true) : null; if (src != null) { m_realm.font = src.font; m_realm.fontSharedMaterial = src.fontSharedMaterial; } } catch { }
            m_realm.characterSpacing = 1f;
            // eine Tafel rechts: Volk + Klasse (links ist Valheims Aussehen-Tafel, in der Mitte die Figur)
            var col = VastUI.Rect(m_root.transform, "Picks", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-56f, 6f), new Vector2(350f, 676f));
            VastUI.Img(col, VastUI.Panel, new Color(1, 1, 1, 0.97f));
            float y = Section(col, -14f, "RACE", Races, RaceText, 0);
            Section(col, y - 14f, "CLASS", Classes, new string[4], -1);
            VastUI.Label(col, "Foot", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 12f), new Vector2(320f, 44f), "more races and classes are coming\nfor now every viking can do everything", 15f, VastUI.Muted);
            m_hint = VastUI.Label(m_root.transform, "Hint", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(72f, 34f), new Vector2(600f, 52f), "", 17f, VastUI.Muted, false, TextAlignmentOptions.BottomLeft);
        }

        float Section(RectTransform col, float y, string head, string[] names, string[] sub, int selected)
        {
            var h = VastUI.Label(col, head + "Head", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, y), new Vector2(320f, 38f), head, 28f, VastUI.Gold, true);
            h.characterSpacing = 8f;
            var line = VastUI.Rect(col, head + "Line", new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0, y - 42f), new Vector2(260f, 2f));
            VastUI.Img(line, VastUI.White, new Color(0.79f, 0.64f, 0.35f, 0.6f), false);
            y -= 54f;
            for (int i = 0; i < names.Length; i++)
            {
                bool sel = i == selected; bool hasSub = sel && !string.IsNullOrEmpty(sub[i]);
                float hgt = hasSub ? 66f : 52f;
                var e = VastUI.Rect(col, names[i], new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, y), new Vector2(314f, hgt));
                VastUI.Img(e, sel ? VastUI.PanelSel : VastUI.Panel, sel ? Color.white : new Color(1, 1, 1, 0.72f));
                VastUI.Label(e, "Name", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(18f, hasSub ? 10f : 0f), new Vector2(170f, 34f), names[i], 23f, sel ? VastUI.Gold : VastUI.Muted, true, TextAlignmentOptions.MidlineLeft);
                if (hasSub) VastUI.Label(e, "Sub", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(18f, -15f), new Vector2(250f, 22f), sub[i], 14f, VastUI.Text, false, TextAlignmentOptions.MidlineLeft);
                if (sel) VastUI.Label(e, "Check", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(40f, 40f), "✓", 28f, VastUI.Gold, false);
                else
                {
                    var pill = VastUI.Rect(e, "Soon", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-12f, 0f), new Vector2(112f, 26f));
                    VastUI.Img(pill, VastUI.Pill, Color.white);
                    VastUI.Label(pill, "T", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 1f), new Vector2(110f, 24f), "COMING SOON", 12.5f, new Color32(200, 190, 170, 255)).characterSpacing = 2f;
                }
                y -= hgt + 6f;
            }
            return y;
        }

        void Update()
        {
            if (m_root == null) return;
            var fs = FejdStartup.instance;
            bool on = VastJoin.Mode && fs != null && fs.m_characterSelectScreen != null && fs.m_characterSelectScreen.activeInHierarchy;
            m_show = Mathf.MoveTowards(m_show, on ? 1f : 0f, Time.unscaledDeltaTime * 3f);
            m_group.alpha = m_show;
            if (m_show <= 0f) return;
            bool creating = fs != null && fs.m_newCharacterPanel != null && fs.m_newCharacterPanel.activeInHierarchy;
            m_newMode = creating;
            string pl = VastStatus.Realm == "open" ? VastStatus.Players.ToString("N0") + " ONLINE" : (VastStatus.Realm == "closed" ? "OPENS SOON" : "");
            m_realm.text = VastStatus.Realm == "open" ? "<color=#8FE08A>Realm open</color>  ·  " + VastStatus.Players.ToString("N0") + " vikings online"
                         : VastStatus.Realm == "closed" ? "<color=#FFB347>Realm closed</color>  ·  opens soon" : "";
            m_hint.text = creating ? "pick a name and press done\neveryone starts fresh at the same stones"
                                   : "this is your vastheim viking\npress start to enter the realm";
        }
    }

    // ======================================================================================== Ladebildschirm
    public class VastLoading : MonoBehaviour
    {
        public static VastLoading Active;
        static readonly string[] Tips =
        {
            "type <color=#E8C474>!bug</color> and what happened in chat - it goes straight to the devs with your position and fps",
            "type <color=#E8C474>!status</color> in chat to see your fps, your ping and the server fps",
            "hold <color=#E8C474>B</color> to talk - everyone around you hears you",
            "pvp is on for everyone - the start stones are a safe zone",
            "after you spawn you are protected for 30 seconds",
            "up to 1,000 vikings can be on this server at the same time - say hi",
            "far away vikings are drawn simpler so your fps stay up (F8 toggles it)",
            "this is a test - things will break, and every report helps",
        };
        static readonly string[] Steps = { "CONNECTING TO THE REALM", "ENTERING VASTHEIM", "LOADING THE WORLD", "THE VALKYRIE IS ON HER WAY", "WELCOME TO VASTHEIM" };

        GameObject m_root; CanvasGroup m_group; RectTransform m_art, m_fill; TextMeshProUGUI m_step, m_tip, m_pct, m_realm, m_esc;
        float m_t0, m_progress, m_tipAt, m_doneAt = -1f, m_alpha; int m_tipIdx; bool m_failed, m_sawGame;

        public static bool Preview;
        public static void Show(bool preview = false)
        {
            try
            {
                if (Active != null) return;
                Preview = preview;
                var go = new GameObject("VastheimLoading");
                DontDestroyOnLoad(go);
                Active = go.AddComponent<VastLoading>();
                VastJoin.PlayMusic(VastJoin.CfgMusicLoad.Value, true);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Ladebildschirm: " + e.Message); }
        }

        void Start()
        {
            try { Build(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Ladebildschirm aufbauen: " + e); Destroy(gameObject); return; }
            m_t0 = Time.unscaledTime; m_tipIdx = UnityEngine.Random.Range(0, Tips.Length); m_tipAt = m_t0;
        }

        static Texture2D Artwork()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly(); var names = new List<string>();
                foreach (var n in asm.GetManifestResourceNames()) if (n.StartsWith("Vastheim.load_", StringComparison.OrdinalIgnoreCase)) names.Add(n);
                if (names.Count == 0) return null;
                string pick = names[UnityEngine.Random.Range(0, names.Count)];
                using (var s = asm.GetManifestResourceStream(pick)) using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    var t = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    if (!ImageConversion.LoadImage(t, ms.ToArray())) return null;
                    t.wrapMode = TextureWrapMode.Clamp; return t;
                }
            }
            catch { return null; }
        }

        void Build()
        {
            m_root = VastUI.Canvas("VastheimLoadingCanvas", 32000, transform);
            m_group = m_root.AddComponent<CanvasGroup>(); m_group.alpha = 0f; m_group.blocksRaycasts = true;
            var bg = VastUI.Stretch(m_root.transform, "Black"); VastUI.Img(bg, VastUI.White, Color.black, false);
            var tex = Artwork();
            m_art = VastUI.Stretch(m_root.transform, "Art");
            if (tex != null)
            {
                var ri = m_art.gameObject.AddComponent<RawImage>(); ri.texture = tex; ri.raycastTarget = false;
                var fit = m_art.gameObject.AddComponent<AspectRatioFitter>(); fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent; fit.aspectRatio = tex.width / (float)tex.height;
            }
            var vig = VastUI.Stretch(m_root.transform, "Vignette"); VastUI.Img(vig, VastUI.VignetteSprite, Color.white, false);
            // Titel oben links
            var logo = VastMenuStyle.LogoImage(m_root.transform, new Vector2(40f, -24f), 250f);
            if (logo == null) { var t = VastUI.Label(m_root.transform, "Logo", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(70f, -48f), new Vector2(900f, 130f), "VASTHEIM", 112f, VastUI.Gold, true, TextAlignmentOptions.TopLeft); }
            var sub = VastUI.Label(m_root.transform, "Sub", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(98f, logo != null ? -24f - 250f - 2f : -170f), new Vector2(900f, 30f), "1,000 VIKINGS  ·  ONE SERVER", 22f, VastUI.Text, false, TextAlignmentOptions.TopLeft);
            sub.characterSpacing = 8f;
            var shade = VastUI.Rect(m_root.transform, "Shade", new Vector2(0.5f, 0f), new Vector2(0.5f, 0.5f), new Vector2(0, 40f), new Vector2(2600f, 620f));
            VastUI.Img(shade, VastUI.Glow, new Color(0f, 0f, 0f, 0.85f), false);
            // Tipp unten
            var tipBox = VastUI.Rect(m_root.transform, "Tip", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 150f), new Vector2(1240f, 80f));
            VastUI.Label(tipBox, "Head", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0, 0f), new Vector2(400f, 28f), "TIP", 20f, VastUI.Gold, true).characterSpacing = 10f;
            m_tip = VastUI.Label(tipBox, "Text", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 0f), new Vector2(1240f, 50f), "", 24f, VastUI.Text);
            // Fortschritt
            m_step = VastUI.Label(m_root.transform, "Step", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 92f), new Vector2(1200f, 30f), Steps[0], 20f, VastUI.Text, true);
            m_step.characterSpacing = 6f;
            var barBack = VastUI.Rect(m_root.transform, "Bar", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0, 64f), new Vector2(1100f, 16f));
            VastUI.Img(barBack, VastUI.Pill, Color.white);
            m_fill = VastUI.Rect(barBack, "Fill", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(2f, 0f), new Vector2(0f, 12f));
            VastUI.Img(m_fill, VastUI.Bar, Color.white);
            m_pct = VastUI.Label(m_root.transform, "Pct", new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(566f, 58f), new Vector2(100f, 28f), "0%", 18f, VastUI.Muted, false, TextAlignmentOptions.MidlineLeft);
            m_realm = VastUI.Label(m_root.transform, "Realm", new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-40f, 22f), new Vector2(700f, 26f), "", 16f, VastUI.Muted, false, TextAlignmentOptions.MidlineRight);
            // 11.12. (Test 1: "kein Exit-Button, der Bildschirm bleibt fuer immer"): nach 15 s Hinweis, ESC schliesst ihn
            m_esc = VastUI.Label(m_root.transform, "Esc", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-40f, -36f), new Vector2(600f, 26f), "", 16f, VastUI.Muted, false, TextAlignmentOptions.MidlineRight);
            m_esc.characterSpacing = 4f;
        }

        void Update()
        {
            if (m_root == null) return;
            float now = Time.unscaledTime, age = now - m_t0;
            // Stufe aus dem Zustand des Spiels
            int stage = 0;
            if (Preview)
            {
                stage = age < 4f ? 0 : age < 8f ? 1 : age < 17f ? 2 : age < 22f ? 3 : 4;
                if (stage == 4 && m_doneAt < 0f) m_doneAt = now + 1.5f;
            }
            bool game = !Preview && Game.instance != null;
            if (game) { m_sawGame = true; stage = 2; }
            else if (ZNet.instance != null) stage = 1;
            var p = Player.m_localPlayer;
            if (game && p != null)
            {
                stage = 3;
                if (!p.InIntro() || age > 8f) { stage = 4; if (m_doneAt < 0f) m_doneAt = now + 1.2f; }
            }
            // abgebrochen: zurueck im Hauptmenue, Passwort-Abfrage oder Fehler-Fenster
            var fs = FejdStartup.instance;
            if (!Preview && !m_sawGame && age > 2f && fs != null && fs.m_mainMenu != null && fs.m_mainMenu.activeInHierarchy) m_failed = true;
            if (!Preview && age > 1f && UnifiedPopup.IsVisible()) m_failed = true;
            // 11.12.: schon im Spiel gewesen und jetzt wieder im Hauptmenue (Rauswurf, Verbindung weg) -> weg damit.
            // Vorher blieb der Bildschirm dann bis zu 4 Minuten ueber dem Menue liegen und man kam an nichts ran.
            if (!Preview && m_sawGame && Game.instance == null && fs != null) m_failed = true;
            if (!Preview && age > 5f && Input.GetKeyDown(KeyCode.Escape)) { m_failed = true; CrowdPlugin.Log.LogInfo("Ladebildschirm: mit ESC geschlossen"); }
            if (m_esc != null) m_esc.text = !Preview && age > 15f ? "PRESS ESC TO CLOSE THIS SCREEN" : "";
            // Passwort-Abfrage (Realm zu): Bild kurz weg, damit man tippen kann, danach geht es weiter
            bool pwd = !Preview && ZNet.instance != null && ZNet.instance.InPasswordDialog();
            if (age > 240f) m_failed = true;
            float[] target = { 0.18f, 0.34f, 0.72f, 0.92f, 1f };
            float goal = target[stage];
            if (stage < 4) goal = Mathf.Lerp(target[Mathf.Max(0, stage - 1)], goal, 1f - Mathf.Exp(-age * 0.12f));
            m_progress = Mathf.MoveTowards(m_progress, Mathf.Max(m_progress, goal), Time.unscaledDeltaTime * 0.35f);
            m_fill.sizeDelta = new Vector2(1096f * m_progress, 12f);
            m_pct.text = Mathf.RoundToInt(m_progress * 100f) + "%";
            m_step.text = Steps[stage];
            if (now >= m_tipAt) { m_tipAt = now + 6.5f; m_tipIdx = (m_tipIdx + 1) % Tips.Length; m_tip.text = Tips[m_tipIdx]; }
            float tf = Mathf.Clamp01((m_tipAt - now) / 0.4f) * Mathf.Clamp01((6.5f - (m_tipAt - now)) / 0.4f);
            m_tip.alpha = tf;
            m_art.localScale = Vector3.one * (1.02f + age * 0.0025f);
            m_realm.text = "REALM VASTHEIM  ·  EU" + (VastStatus.Realm == "open" ? "  ·  " + VastStatus.Players.ToString("N0") + " VIKINGS ONLINE" : "") + "  ·  CLIENT " + VastJoin.Version;
            bool end = m_failed || (m_doneAt > 0f && now >= m_doneAt && age > 3.5f);
            m_alpha = Mathf.MoveTowards(m_alpha, end || pwd ? 0f : 1f, Time.unscaledDeltaTime * (end ? (m_failed ? 6f : 1.3f) : pwd ? 8f : 4f));
            m_group.alpha = m_alpha; m_group.blocksRaycasts = !end && !pwd;
            if (end && m_alpha <= 0f)
            {
                if (m_failed) CrowdPlugin.Log.LogInfo("Ladebildschirm: abgebrochen nach " + age.ToString("0") + " s");
                else CrowdPlugin.Log.LogInfo("Ladebildschirm: fertig nach " + age.ToString("0") + " s");
                Active = null; VastJoin.LoadingMusic = null; Destroy(gameObject);
            }
        }
    }

    // ======================================================================================== Harmony
    public static class VastJoinPatches
    {
        // !bug / !status direkt an den Server: Valheim schickt Chat nur an andere Spieler - wer allein ist, wuerde nie eine Antwort bekommen.
        // Die normale Chat-Zeile geht trotzdem raus; der Server schluckt die doppelte Zeile (gleicher Text binnen 3 s).
        [HarmonyPatch(typeof(Chat), "SendText"), HarmonyPrefix]
        static void ChatCmd(string text)
        {
            try
            {
                if (EventNet.Rpc == null || text == null || text.Length > 400) return;
                string t = text.TrimStart().ToLowerInvariant();
                if (t.Length < 4 || t[0] != '!') return;
                if (t.StartsWith("!bug") || t.StartsWith("!report") || t.StartsWith("!status") || t.StartsWith("!lag") || t.StartsWith("!ping") || t.StartsWith("!clan") || t.StartsWith("!raid") || t.StartsWith("!feud"))
                    EventNet.Rpc.Invoke("RustyChatCmd", text);
            }
            catch { }
        }

        // 11.12.: Raid-Tod ohne Verlust (nur fuer Raid-Teilnehmer, Server-Schalter "raid keep client"): kein Grabstein, alles bleibt
        [HarmonyPatch(typeof(Player), "CreateTombStone"), HarmonyPrefix]
        static bool RaidKeepGrave(Player __instance)
        {
            try { if (TeamDots.RaidKeep && __instance == Player.m_localPlayer) { CrowdPlugin.Log.LogInfo("Raid: Tod ohne Verlust - kein Grabstein, alles bleibt"); return false; } } catch { }
            return true;
        }

        // 11.12.: Grab nur mit Materialien - die behaltenen Sachen vor dem Umzug ins Grab herausnehmen, danach an ihren Platz zurueck
        private static readonly System.Reflection.FieldInfo s_invList = AccessTools.Field(typeof(Inventory), "m_inventory");
        private static readonly System.Reflection.MethodInfo s_invChanged = AccessTools.Method(typeof(Inventory), "Changed");
        [HarmonyPatch(typeof(Inventory), "MoveInventoryToGrave"), HarmonyPrefix]
        static void GravePre(Inventory original, ref List<ItemDrop.ItemData> __state)
        {
            __state = null;
            try
            {
                if (!EventCfg.GraveMats || original == null || s_invList == null) return;
                var list = s_invList.GetValue(original) as List<ItemDrop.ItemData>; if (list == null) return;
                __state = list.FindAll(TeamDots.GraveKeeps);
                if (__state.Count > 0) list.RemoveAll(TeamDots.GraveKeeps);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Grab: " + e.Message); __state = null; }
        }
        [HarmonyPatch(typeof(Inventory), "MoveInventoryToGrave"), HarmonyPostfix]
        static void GravePost(Inventory original, List<ItemDrop.ItemData> __state)
        {
            if (__state == null || __state.Count == 0) return;
            try
            {
                var list = s_invList.GetValue(original) as List<ItemDrop.ItemData>;
                list.AddRange(__state);
                var ps = s_invChanged.GetParameters(); var args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
                s_invChanged.Invoke(original, args);
                TeamDots.GraveKept += __state.Count;
                CrowdPlugin.Log.LogInfo("Grab: " + __state.Count + " Ausruestungs-Teile behalten, nur Materialien im Grab");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Grab zurueck: " + e.Message); }
        }

        // 11.12.: Plot-Status beim Ward (Ring, Clan, Schild)
        [HarmonyPatch(typeof(PrivateArea), "GetHoverText"), HarmonyPostfix]
        static void WardHover(PrivateArea __instance, ref string __result)
        {
            try { if (!string.IsNullOrEmpty(__result)) __result += RingView.PlotInfo(__instance); } catch { }
        }

        [HarmonyPatch(typeof(FejdStartup), "Start"), HarmonyPostfix]
        static void MenuStart(FejdStartup __instance)
        {
            try
            {
                if (__instance.GetComponent<VastMenu>() == null) __instance.gameObject.AddComponent<VastMenu>();
                if (__instance.GetComponent<VastCharScreen>() == null) __instance.gameObject.AddComponent<VastCharScreen>();
                if (VastJoin.Dev && VastDev.Instance == null) { var dg = new GameObject("VastheimDev"); UnityEngine.Object.DontDestroyOnLoad(dg); dg.AddComponent<VastDev>(); }
                if (VastJoin.Dev && Array.Exists(Environment.GetCommandLineArgs(), a => a == "-vastui_picker") && __instance.GetComponent<VastStylePicker>() == null) __instance.gameObject.AddComponent<VastStylePicker>();
                VastJoin.Mode = false;
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Join-Button: " + e.Message); }
        }

        [HarmonyPatch(typeof(FejdStartup), "ShowCharacterSelection"), HarmonyPostfix]
        static void CharSel(FejdStartup __instance)
        {
            VastJoin.OnCharacterScreen(__instance);
        }

        [HarmonyPatch(typeof(FejdStartup), "OnNewCharacterDone"), HarmonyPrefix]
        static void NewDonePre(FejdStartup __instance, out string __state)
        {
            __state = null;
            try { if (VastJoin.Mode) __state = __instance.m_csNewCharacterName.text.ToLower(); } catch { }
        }

        [HarmonyPatch(typeof(FejdStartup), "OnNewCharacterDone"), HarmonyPostfix]
        static void NewDonePost(FejdStartup __instance, string __state)
        {
            if (__state == null || !VastJoin.Mode) return;
            try
            {
                // nur wenn die Figur wirklich angelegt wurde (sonst steht noch das neue-Figur-Fenster mit Fehler da)
                // 11.12. (Test 1: "Charakter musste beim erneuten Joinen neu erstellt werden"): mit Steam-Cloud-Speicherstand taucht
                // die neue Figur manchmal nicht sofort in der Liste auf -> sie wurde nicht als Vastheim-Figur gemerkt, und beim naechsten
                // Join ging wieder "neue Figur" auf. Jetzt: angelegt ist angelegt (Auswahlseite wieder offen) -> merken und auswaehlen.
                if (!__instance.m_selectCharacterPanel.activeSelf) return;
                VastJoin.AddChar(__state); VastJoin.Fresh = true;
                if (VastJoin.SelectedFile(__instance) != __state) { try { VastJoin.Select(__instance, __state); } catch { } }
                if (VastJoin.SelectedFile(__instance) != __state) { CrowdPlugin.Log.LogInfo("Join-Button: neue Figur " + __state + " gemerkt, aber (noch) nicht in der Liste - bitte selbst waehlen"); return; }
                CrowdPlugin.Log.LogInfo("Join-Button: neuer Vastheim-Charakter " + __state + " -> los");
                __instance.StartCoroutine(StartSoon(__instance));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Join-Button neuer Charakter: " + e.Message); }
        }
        static IEnumerator StartSoon(FejdStartup fs)
        {
            yield return null; yield return null;
            if (VastJoin.Mode && fs.m_selectCharacterPanel.activeSelf) fs.OnCharacterStart();
        }

        [HarmonyPatch(typeof(FejdStartup), "OnCharacterStart"), HarmonyPrefix]
        static void CharStart(FejdStartup __instance)
        {
            try
            {
                if (!VastJoin.Mode) return;
                string f = VastJoin.SelectedFile(__instance);
                if (f != null && VastJoin.Chars().Contains(f)) VastJoin.Fresh = true;
                // 11.12.: wer mit einer Figur nach Vastheim geht, bekommt sie beim naechsten Mal wieder vorgeschlagen (auch eine alte;
                // eigene Liste, damit "fresh" weiter nur fuer ueber den Button erstellte Figuren gilt)
                if (f != null) VastJoin.AddUsed(f);
                VastLoading.Show();
            }
            catch { }
        }

        [HarmonyPatch(typeof(FejdStartup), "OnSelelectCharacterBack"), HarmonyPostfix]
        static void Back() { VastJoin.Leave(); }

        // Ladebildschirm: eigene Musik statt "respawn", solange er zu sehen ist (die Walkuere behaelt ihre)
        [HarmonyPatch(typeof(MusicMan), "UpdateCurrentMusic"), HarmonyPrefix]
        static bool Music()
        {
            try
            {
                if (VastLoading.Active == null || VastJoin.LoadingMusic == null || Game.instance == null) return true;
                if (Player.m_localPlayer != null && Player.m_localPlayer.InIntro()) return true;
                VastJoin.StartMusicNow(VastJoin.LoadingMusic);
                return false;
            }
            catch { return true; }
        }
    }

    // ======================================================================================== nur mit -vastui_dev: Befehle aus einer Datei (Tests)
    public class VastDev : MonoBehaviour
    {
        public static VastDev Instance;
        void Awake() { Instance = this; }
        float m_next; string Path0 => System.IO.Path.Combine(Paths.BepInExRootPath, "vastui_cmd.txt");
        void Update()
        {
            if (Time.unscaledTime < m_next) return; m_next = Time.unscaledTime + 0.5f;
            try
            {
                if (!File.Exists(Path0)) return;
                var lines = File.ReadAllLines(Path0); File.Delete(Path0);
                var fs = FejdStartup.instance;
                foreach (var raw in lines)
                {
                    string l = raw.Trim(); if (l.Length == 0) continue;
                    string a = l.Split(' ')[0].ToLowerInvariant(), rest = l.Length > a.Length ? l.Substring(a.Length).Trim() : "";
                    CrowdPlugin.Log.LogInfo("vastui_dev: " + l);
                    if (a == "shot") ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(Paths.BepInExRootPath, "vastui_" + rest + ".png"));
                    else if (a == "join") VastJoin.Click();
                    else if (a == "new" && fs != null) fs.OnCharacterNew();
                    else if (a == "name" && fs != null) fs.m_csNewCharacterName.text = rest;
                    else if (a == "done" && fs != null) fs.OnNewCharacterDone(false);
                    else if (a == "start" && fs != null) fs.OnCharacterStart();
                    else if (a == "back" && fs != null) fs.OnSelelectCharacterBack();
                    else if (a == "loading") VastLoading.Show(true);
                    else if (a == "status") VastStatus.Parse(rest);
                    else if (a == "music") VastJoin.PlayMusic(rest, false);
                    else if (a == "quit") Application.Quit();
                    else if (a == "say" && Chat.instance != null) { try { AccessTools.Method(typeof(Chat), "SendText").Invoke(Chat.instance, new object[] { Talker.Type.Normal, rest }); } catch (Exception e) { CrowdPlugin.Log.LogInfo("vastui_dev say: " + e.Message); } }
                    else if (a == "skip" && fs != null) { try { AccessTools.Method(typeof(FejdStartup), "OnCinematicsStop")?.Invoke(fs, null); } catch (Exception e) { CrowdPlugin.Log.LogInfo("vastui_dev skip: " + e.Message); } }
                    else if (a == "dumpui" && fs != null) VastDevDump.Ui(fs.m_mainMenu != null ? fs.m_mainMenu.transform.root : fs.transform, rest.Length > 0 ? int.Parse(rest) : 7);
                    else if (a == "dumpimg" && fs != null) VastDevDump.Images(fs.m_mainMenu.transform.root, rest);
                    else if (a == "dumpfont") { var sp = rest.Split('|'); VastDevDump.Font(sp[0].Trim(), sp.Length > 1 ? sp[1] : "VASTHEIMMOND1.0"); }
                }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("vastui_dev: " + e.Message); }
        }
    }
}
