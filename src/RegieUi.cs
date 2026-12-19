using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using HarmonyLib;

namespace RustyCrowd
{
    // 16.12. Regiepult-Oberflaeche (nur Admins im Kinomodus): Gruppenliste, Bauchbinde, Titelkarte beim Sprung, Suche, Karte.
    // Stil wie das Vastheim-Menue (VastUI: Gold, Norse/Averia).
    public class RegieUi : MonoBehaviour
    {
        public static RegieUi I;
        public static bool MapOpen, Typing;
        private static GameObject s_root;

        // ---- Bausteine
        private RectTransform m_side, m_lower, m_card, m_search, m_map;
        private TextMeshProUGUI m_sideHead, m_sideMode, m_sideFoot, m_sideTarget;
        private readonly Image[] m_rowBg = new Image[9];
        private readonly TextMeshProUGUI[] m_rowNum = new TextMeshProUGUI[9], m_rowLabel = new TextMeshProUGUI[9], m_rowInfo = new TextMeshProUGUI[9];
        private readonly Image[] m_rowFight = new Image[9];
        private CanvasGroup m_lowerCg, m_cardCg, m_sideCg;
        private TextMeshProUGUI m_lowerSmall, m_lowerTitle, m_cardTitle, m_cardSub;
        private TextMeshProUGUI m_searchLine; private readonly TextMeshProUGUI[] m_searchRes = new TextMeshProUGUI[7];
        private RawImage m_mapImg; private RectTransform m_mapArea, m_dots, m_bubbles;
        private TextMeshProUGUI m_mapTitle, m_mapTip, m_mapLegend;
        private readonly List<Image> m_dotPool = new List<Image>();
        private readonly List<RectTransform> m_bubPool = new List<RectTransform>();
        private readonly List<RectTransform> m_zonePool = new List<RectTransform>();
        private static Sprite s_ring;

        public static void Ensure()
        {
            if (s_root != null) return;
            try
            {
                s_root = VastUI.Canvas("VastheimRegie", 60);
                DontDestroyOnLoad(s_root);
                I = s_root.AddComponent<RegieUi>();
                I.Build();
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Regiepult-Oberflaeche: " + e); }
        }

        public static void CloseAll() { MapOpen = false; Typing = false; }
        public static void ToggleMap()
        {
            MapOpen = !MapOpen; Typing = false;
            if (MapOpen && I != null) I.OpenMap();
        }
        public static void OpenSearch() { Typing = true; MapOpen = false; if (I != null) { I.m_query = ""; I.m_sel = 0; } }

        static Sprite Ring()
        {
            if (s_ring != null) return s_ring;
            int n = 128; var t = new Texture2D(n, n, TextureFormat.RGBA32, false); var px = new Color[n * n]; float r = n / 2f;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    float a = Mathf.Clamp01(1f - Mathf.Abs(d - (r - 4f)) / 2.2f);
                    px[y * n + x] = new Color(1, 1, 1, a);
                }
            t.SetPixels(px); t.Apply(); t.wrapMode = TextureWrapMode.Clamp;
            return s_ring = Sprite.Create(t, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
        }

        static readonly Color Bg = new Color(0f, 0f, 0f, 0f);
        static readonly Color Red = new Color32(235, 92, 70, 255);
        static readonly Color Cyan = new Color32(110, 200, 236, 255);

        private void Build()
        {
            var root = s_root.transform;
            // ------------------------------------------------ Gruppenliste (oben links)
            m_side = VastUI.Rect(root, "Side", new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -22), new Vector2(440, 560));
            m_sideCg = m_side.gameObject.AddComponent<CanvasGroup>();
            VastUI.Img(m_side, VastUI.Panel, new Color(1, 1, 1, 0.94f));
            var dot = VastUI.Rect(m_side, "Live", new Vector2(0, 1), new Vector2(0, 1), new Vector2(18, -20), new Vector2(12, 12));
            VastUI.Img(dot, VastUI.Dot, Red, false);
            m_sideHead = VastUI.Label(m_side, "Head", new Vector2(0, 1), new Vector2(0, 1), new Vector2(38, -10), new Vector2(380, 34), "LIVE  REGIE", 24, VastUI.Gold, true, TextAlignmentOptions.Left);
            m_sideMode = VastUI.Label(m_side, "Mode", new Vector2(1, 1), new Vector2(1, 1), new Vector2(-18, -14), new Vector2(240, 28), "", 16, VastUI.Muted, false, TextAlignmentOptions.Right);
            for (int i = 0; i < 9; i++)
            {
                var row = VastUI.Rect(m_side, "Row" + i, new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -52 - i * 44), new Vector2(416, 40));
                m_rowBg[i] = VastUI.Img(row, VastUI.Pill, new Color(1, 1, 1, 0.55f));
                m_rowNum[i] = VastUI.Label(row, "Num", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(10, 0), new Vector2(28, 36), (i + 1).ToString(), 22, VastUI.Gold, true);
                m_rowLabel[i] = VastUI.Label(row, "Label", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(44, 0), new Vector2(250, 36), "", 18, VastUI.Text, false, TextAlignmentOptions.Left);
                m_rowLabel[i].enableWordWrapping = false; m_rowLabel[i].overflowMode = TextOverflowModes.Ellipsis;
                m_rowInfo[i] = VastUI.Label(row, "Info", new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(-12, 0), new Vector2(120, 36), "", 16, VastUI.Muted, false, TextAlignmentOptions.Right);
                var f = VastUI.Rect(row, "Fight", new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-142, 0), new Vector2(14, 14));
                m_rowFight[i] = VastUI.Img(f, VastUI.Dot, Red, false);
            }
            m_sideTarget = VastUI.Label(m_side, "Target", new Vector2(0, 0), new Vector2(0, 0), new Vector2(18, 70), new Vector2(404, 26), "", 17, VastUI.Text, false, TextAlignmentOptions.Left);
            m_sideFoot = VastUI.Label(m_side, "Foot", new Vector2(0, 0), new Vector2(0, 0), new Vector2(18, 10), new Vector2(404, 58),
                "<b>TAB</b> map  <b>1-9</b> group  <b><-  -></b> players  <b>F</b> follow  <b>O</b> orbit  <b>V</b> reveal  <b>B</b> drone  <b>C</b> free  <b>G</b> auto  <b>N</b> search  <b>R</b> raid  <b>H</b> clean  <b>F6</b> exit",
                13, VastUI.Muted, false, TextAlignmentOptions.Left);

            // ------------------------------------------------ Bauchbinde (unten links)
            m_lower = VastUI.Rect(root, "Lower", new Vector2(0, 0), new Vector2(0, 0), new Vector2(64, 84), new Vector2(1100, 130));
            m_lowerCg = m_lower.gameObject.AddComponent<CanvasGroup>(); m_lowerCg.alpha = 0f;
            var shade = VastUI.Rect(m_lower, "Shade", new Vector2(0, 0), new Vector2(0, 0), new Vector2(-64, -84), new Vector2(1300, 300));
            VastUI.Img(shade, VastUI.Glow, new Color(0, 0, 0, 0.55f), false);
            m_lowerSmall = VastUI.Label(m_lower, "Small", new Vector2(0, 0), new Vector2(0, 0), new Vector2(2, 78), new Vector2(1000, 30), "", 19, VastUI.Muted, false, TextAlignmentOptions.Left);
            m_lowerSmall.characterSpacing = 9f;
            m_lowerTitle = VastUI.Label(m_lower, "Title", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 10), new Vector2(1100, 70), "", 58, VastUI.Gold, true, TextAlignmentOptions.Left);
            m_lowerTitle.enableWordWrapping = false;
            VastUI.Outline(m_lowerTitle, 0.12f, new Color(0, 0, 0, 0.8f));
            var bar = VastUI.Rect(m_lower, "Bar", new Vector2(0, 0), new Vector2(0, 0), new Vector2(2, 4), new Vector2(160, 4));
            VastUI.Img(bar, VastUI.Bar, Color.white);

            // ------------------------------------------------ Titelkarte beim Sprung
            m_card = VastUI.Stretch(root, "Card");
            m_cardCg = m_card.gameObject.AddComponent<CanvasGroup>(); m_cardCg.alpha = 0f;
            VastUI.Img(m_card, VastUI.White, new Color32(6, 5, 4, 255), false);
            var vig = VastUI.Stretch(m_card, "Vig"); VastUI.Img(vig, VastUI.VignetteSprite, Color.white, false);
            var glow = VastUI.Rect(m_card, "Glow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 10), new Vector2(1400, 520));
            VastUI.Img(glow, VastUI.Glow, new Color(0.85f, 0.62f, 0.25f, 0.18f), false);
            m_cardTitle = VastUI.Label(m_card, "Title", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 26), new Vector2(1700, 120), "", 92, VastUI.Gold, true);
            m_cardTitle.enableWordWrapping = false;
            m_cardSub = VastUI.Label(m_card, "Sub", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -52), new Vector2(1600, 40), "", 24, VastUI.Muted, false);
            m_cardSub.characterSpacing = 12f;
            var line = VastUI.Rect(m_card, "Line", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -20), new Vector2(220, 3));
            VastUI.Img(line, VastUI.Bar, Color.white);

            // ------------------------------------------------ Suche
            m_search = VastUI.Rect(root, "Search", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -120), new Vector2(700, 430));
            VastUI.Img(m_search, VastUI.Panel, Color.white);
            VastUI.Label(m_search, "Head", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -14), new Vector2(660, 34), "FIND PLAYER", 26, VastUI.Gold, true);
            var inp = VastUI.Rect(m_search, "Input", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -58), new Vector2(640, 48));
            VastUI.Img(inp, VastUI.Pill, Color.white);
            m_searchLine = VastUI.Label(inp, "Text", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(18, 0), new Vector2(600, 44), "", 24, VastUI.Text, false, TextAlignmentOptions.Left);
            for (int i = 0; i < 7; i++)
                m_searchRes[i] = VastUI.Label(m_search, "Res" + i, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -122 - i * 40), new Vector2(640, 36), "", 20, VastUI.Text, false, TextAlignmentOptions.Left);
            VastUI.Label(m_search, "Hint", new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 10), new Vector2(640, 26), "type a name   up/down select   ENTER follow   ESC close", 15, VastUI.Muted, false);

            // ------------------------------------------------ Karte
            m_map = VastUI.Stretch(root, "Map");
            VastUI.Img(m_map, VastUI.White, new Color(0.02f, 0.018f, 0.015f, 0.86f), false);
            var frame = VastUI.Rect(m_map, "Frame", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -8), new Vector2(1712, 948));
            VastUI.Img(frame, VastUI.Panel, Color.white);
            m_mapArea = VastUI.Rect(frame, "Area", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1680, 916));
            m_mapArea.gameObject.AddComponent<RectMask2D>();
            var mi = VastUI.Stretch(m_mapArea, "Img");
            m_mapImg = mi.gameObject.AddComponent<RawImage>(); m_mapImg.raycastTarget = false;
            var zones = VastUI.Stretch(m_mapArea, "Zones"); m_zoneRoot = zones;
            m_bubbles = VastUI.Stretch(m_mapArea, "Groups");
            m_dots = VastUI.Stretch(m_mapArea, "Dots");
            m_mapTitle = VastUI.Label(m_map, "Title", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -6), new Vector2(1600, 40), "", 26, VastUI.Gold, true);
            m_mapLegend = VastUI.Label(m_map, "Legend", new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 4), new Vector2(1700, 28),
                "click a group or player to cut there   -   drag to move   -   wheel to zoom   -   TAB close", 16, VastUI.Muted, false);
            m_mapTip = VastUI.Label(m_map, "Tip", new Vector2(0, 0), new Vector2(0, 0), Vector2.zero, new Vector2(520, 30), "", 19, VastUI.Text, false, TextAlignmentOptions.Left);
            VastUI.Outline(m_mapTip, 0.2f, Color.black);
            m_map.gameObject.SetActive(false);
            m_search.gameObject.SetActive(false);
        }
        private RectTransform m_zoneRoot;
        private readonly List<Rect> m_placed = new List<Rect>();

        // ---------------------------------------------------------------------------- Farben je Clan
        static readonly Color[] s_pal = { new Color32(242, 201, 76, 255), new Color32(86, 204, 242, 255), new Color32(255, 107, 74, 255), new Color32(111, 207, 151, 255),
                                          new Color32(187, 134, 252, 255), new Color32(255, 150, 60, 255), new Color32(240, 120, 190, 255), new Color32(150, 220, 90, 255) };
        public static Color ClanColor(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return new Color32(225, 222, 214, 255);
            int h = 17; foreach (char ch in tag.ToUpperInvariant()) h = h * 31 + ch;
            return s_pal[(h & 0x7fffffff) % s_pal.Length];
        }

        // ---------------------------------------------------------------------------- jedes Bild
        private float m_lowerShowUntil, m_lastCut = -1f; private string m_lowerKey = "";
        private void Update()
        {
            bool on = Cinema.Active;
            if (!on) { if (m_side.gameObject.activeSelf) { m_side.gameObject.SetActive(false); m_lower.gameObject.SetActive(false); m_card.gameObject.SetActive(false); m_map.gameObject.SetActive(false); m_search.gameObject.SetActive(false); } return; }
            float dt = Time.unscaledDeltaTime;
            bool clean = Cinema.CleanFeed;
            // Liste
            bool side = Cinema.Panel && !clean && !MapOpen;
            m_side.gameObject.SetActive(side);
            if (side) UpdateSide();
            // Bauchbinde: nach jedem Schnitt 6,5 s
            if (Cinema.CutAt != m_lastCut) { m_lastCut = Cinema.CutAt; m_lowerShowUntil = Time.unscaledTime + 6.5f + (Cinema.Fade > 0.1f ? 1.2f : 0f); m_lowerKey = ""; }
            bool lower = !clean && !MapOpen && Time.unscaledTime < m_lowerShowUntil && Cinema.Fade < 0.5f;
            m_lower.gameObject.SetActive(true);
            m_lowerCg.alpha = Mathf.MoveTowards(m_lowerCg.alpha, lower ? 1f : 0f, dt * (lower ? 2.5f : 1.6f));
            if (m_lowerKey != Cinema.CutTitle + "|" + Cinema.CutSub)
            {
                m_lowerKey = Cinema.CutTitle + "|" + Cinema.CutSub;
                m_lowerTitle.text = (Cinema.CutTitle ?? "").ToUpperInvariant();
                m_lowerSmall.text = "LIVE  -  " + (Cinema.CutSub ?? "").ToUpperInvariant();
            }
            // Titelkarte
            m_card.gameObject.SetActive(Cinema.Fade > 0.003f);
            m_cardCg.alpha = Cinema.Fade;
            if (Cinema.Fade > 0.003f) { m_cardTitle.text = (Cinema.CardTitle ?? "").ToUpperInvariant(); m_cardSub.text = (Cinema.CardSub ?? "").ToUpperInvariant(); m_cardTitle.transform.localScale = Vector3.one * (1f + (1f - Cinema.Fade) * 0.04f); }
            // Suche / Karte
            m_search.gameObject.SetActive(Typing);
            if (Typing) UpdateSearch();
            m_map.gameObject.SetActive(MapOpen);
            if (MapOpen) UpdateMap(dt);
            if (Typing || MapOpen) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
        }

        private void LateUpdate() { if (Cinema.Active && (Typing || MapOpen)) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } }

        private void UpdateSide()
        {
            int pc = Cinema.Players.Count;
            bool stale = Time.unscaledTime - Cinema.FeedAt > 5f;
            m_sideHead.text = "LIVE  REGIE   <size=17><color=#A69E8E>" + pc + " players" + (stale ? "  -  no data" : "") + "</color></size>";
            string shot = Cinema.Kind == Cinema.Shot.Free ? "FREE CAMERA" : Cinema.Kind.ToString().ToUpperInvariant();
            m_sideMode.text = (Cinema.Auto ? "<color=#E8C474>AUTO</color>  " : "") + shot;
            for (int i = 0; i < 9; i++)
            {
                var s = Cinema.Slots[i];
                bool used = s != null && s.Used;
                m_rowBg[i].gameObject.SetActive(true);
                if (!used) { m_rowLabel[i].text = "<color=#5E584E>-</color>"; m_rowInfo[i].text = ""; m_rowFight[i].enabled = false; m_rowBg[i].color = new Color(1, 1, 1, 0.18f); m_rowNum[i].color = new Color(0.45f, 0.42f, 0.36f); continue; }
                bool cur = i == Cinema.Cur;
                m_rowBg[i].sprite = cur ? VastUI.PanelSel : VastUI.Pill;
                m_rowBg[i].color = new Color(1, 1, 1, cur ? 0.95f : 0.55f);
                m_rowNum[i].color = cur ? Color.white : VastUI.Gold;
                m_rowLabel[i].text = s.Label;
                if (s.G != null)
                {
                    float d = new Vector2(s.G.Pos.x - Cinema.CamPos.x, s.G.Pos.z - Cinema.CamPos.z).magnitude;
                    m_rowInfo[i].text = s.G.Count + "  <size=13>" + (d < 1000f ? d.ToString("0") + " m" : (d / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km") + "</size>";
                    bool fight = s.G.Hits >= 3f;
                    m_rowFight[i].enabled = fight;
                    if (fight) { float k = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 6f); m_rowFight[i].color = new Color(Red.r, Red.g, Red.b, k); }
                }
                else { m_rowInfo[i].text = "<size=13>lost</size>"; m_rowFight[i].enabled = false; }
            }
            m_sideTarget.text = Cinema.Target != 0 && Cinema.TargetName.Length > 0 ? "<color=#A69E8E>following</color>  " + Cinema.TargetName : (Cinema.Cur >= 0 && Cinema.Slots[Cinema.Cur] != null ? "<color=#A69E8E>on</color>  " + Cinema.Slots[Cinema.Cur].Label : "");
        }

        // Tests (Regie-Datei)
        public static void TestQuery(string q) { if (I != null) { I.m_query = q ?? ""; I.m_sel = 0; } }
        public static void TestPickFirst() { if (I == null) return; I.UpdateSearch(); if (I.m_hits.Count > 0) { Typing = false; Cinema.MapPickPlayer(I.m_hits[0]); } }

        // ---------------------------------------------------------------------------- Suche
        private string m_query = ""; private int m_sel; private readonly List<Cinema.PInfo> m_hits = new List<Cinema.PInfo>();
        private void UpdateSearch()
        {
            foreach (char ch in Input.inputString)
            {
                if (ch == '\b') { if (m_query.Length > 0) m_query = m_query.Substring(0, m_query.Length - 1); }
                else if (ch == '\n' || ch == '\r') { }
                else if (!char.IsControl(ch) && m_query.Length < 32) { m_query += ch; m_sel = 0; }
            }
            m_hits.Clear();
            string q = m_query.Trim();
            foreach (var p in Cinema.Players)
            {
                string disp = Cinema.Display(p);
                if (q.Length == 0 || disp.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) m_hits.Add(p);
            }
            m_hits.Sort((a, b) =>
            {
                bool sa = q.Length > 0 && (a.Name ?? "").StartsWith(q, StringComparison.OrdinalIgnoreCase), sb = q.Length > 0 && (b.Name ?? "").StartsWith(q, StringComparison.OrdinalIgnoreCase);
                if (sa != sb) return sa ? -1 : 1;
                return string.Compare(a.Name ?? "", b.Name ?? "", StringComparison.OrdinalIgnoreCase);
            });
            if (Input.GetKeyDown(KeyCode.DownArrow)) m_sel = Mathf.Min(m_sel + 1, Mathf.Min(6, m_hits.Count - 1));
            if (Input.GetKeyDown(KeyCode.UpArrow)) m_sel = Mathf.Max(0, m_sel - 1);
            m_sel = Mathf.Clamp(m_sel, 0, Mathf.Max(0, Mathf.Min(6, m_hits.Count - 1)));
            bool caret = ((int)(Time.unscaledTime * 2f)) % 2 == 0;
            m_searchLine.text = m_query + (caret ? "<color=#E8C474>|</color>" : " ");
            for (int i = 0; i < 7; i++)
            {
                if (i >= m_hits.Count) { m_searchRes[i].text = i == 0 ? "<color=#A69E8E>nobody found</color>" : ""; continue; }
                var p = m_hits[i];
                string grp = "";
                for (int s = 0; s < 9; s++) if (Cinema.Slots[s] != null && Cinema.Slots[s].Used && Cinema.Slots[s].G != null && Cinema.Slots[s].G.Uids.Contains(p.Uid)) { grp = (s + 1) + " " + Cinema.Slots[s].Label; break; }
                m_searchRes[i].text = (i == m_sel ? "<color=#E8C474>> </color>" : "   ") + Cinema.Display(p) + (grp.Length > 0 ? "   <size=15><color=#A69E8E>" + grp + "</color></size>" : "");
            }
            if (Input.GetKeyDown(KeyCode.Escape)) { Typing = false; return; }
            if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && m_hits.Count > 0)
            {
                var pick = m_hits[Mathf.Clamp(m_sel, 0, m_hits.Count - 1)];
                Typing = false;
                Cinema.MapPickPlayer(pick);
            }
        }

        // ---------------------------------------------------------------------------- Karte
        private static Texture2D s_mapTex; private static float s_world = 20480f; private static bool s_mapTried;
        private float m_cx, m_cz, m_scale = 0.1f;   // Pixel je Meter (Karten-Pixel bei 1920x1080)
        private Vector2 m_dragFrom; private bool m_dragging, m_down; private float m_dragCx, m_dragCz;

        private void OpenMap()
        {
            if (!s_mapTried) { s_mapTried = true; try { BuildMapTexture(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Regiepult-Karte: " + e.Message); } }
            if (s_mapTex != null) m_mapImg.texture = s_mapTex; else m_mapImg.color = new Color(0.08f, 0.1f, 0.12f, 1f);
            // passend fuer alle Spieler + Zonen
            float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            void Add(Vector3 p, float r) { x0 = Mathf.Min(x0, p.x - r); x1 = Mathf.Max(x1, p.x + r); z0 = Mathf.Min(z0, p.z - r); z1 = Mathf.Max(z1, p.z + r); }
            foreach (var p in Cinema.Players) Add(p.Pos, 40f);
            foreach (var z in Cinema.Zones) Add(z.Pos, z.R);
            Add(Cinema.CamPos, 60f);
            m_cx = (x0 + x1) * 0.5f; m_cz = (z0 + z1) * 0.5f;
            float w = Mathf.Max(400f, (x1 - x0) * 1.15f), h = Mathf.Max(225f, (z1 - z0) * 1.15f);
            m_scale = Mathf.Min(1680f / w, 916f / h);
            m_scale = Mathf.Clamp(m_scale, 1680f / s_world, 6f);
        }

        private static void BuildMapTexture()
        {
            var mm = Minimap.instance;
            if (mm == null || mm.m_mapTexture == null) return;
            var src = mm.m_mapTexture; int n = src.width;
            s_world = mm.m_textureSize * mm.m_pixelSize;
            var col = src.GetPixels32();
            float[] hts = null;
            try
            {
                var ht = AccessTools.Field(typeof(Minimap), "m_heightTexture").GetValue(mm) as Texture2D;
                if (ht != null && ht.width == n)
                {
                    var raw = ht.GetPixelData<ushort>(0);
                    hts = new float[raw.Length];
                    for (int i = 0; i < raw.Length; i++) hts[i] = Mathf.HalfToFloat(raw[i]);
                }
            }
            catch { hts = null; }
            int m = Mathf.Min(2048, n); int step = Mathf.Max(1, n / m);
            var outPx = new Color32[m * m];
            for (int y = 0; y < m; y++)
                for (int x = 0; x < m; x++)
                {
                    int sx = x * step, sy = y * step, si = sy * n + sx;
                    Color32 c = col[si];
                    float h = hts != null ? hts[si] : 40f;
                    Color o;
                    if (h < 29.5f)
                    {
                        float deep = Mathf.Clamp01((29.5f - h) / 40f);
                        o = Color.Lerp(new Color(0.09f, 0.16f, 0.22f), new Color(0.03f, 0.06f, 0.1f), deep);
                    }
                    else
                    {
                        o = Biome(c, h);
                        if (hts != null)
                        {
                            int sx2 = Mathf.Min(n - 1, sx + step), sy2 = Mathf.Min(n - 1, sy + step);
                            float dx = hts[sy * n + sx2] - h, dz = hts[sy2 * n + sx] - h;
                            float shade = Mathf.Clamp(1f + (-dx * 0.7f + dz * 0.7f) * 0.06f, 0.6f, 1.35f);
                            o *= shade;
                        }
                        if (h < 31f) o = Color.Lerp(o, new Color(0.62f, 0.58f, 0.44f), 0.45f);      // Strand
                    }
                    o *= 0.82f; o.a = 1f;
                    outPx[y * m + x] = o;
                }
            var t = new Texture2D(m, m, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            t.SetPixels32(outPx); t.Apply();
            s_mapTex = t;
            CrowdPlugin.Log.LogInfo("Regiepult-Karte gebaut: " + m + " px, Welt " + s_world.ToString("0") + " m, Hoehen " + (hts != null));
        }

        // Biom-Farben der Valheim-Karte -> ruhigere Kartenfarben
        private static Color Biome(Color32 c, float h)
        {
            float r = c.r / 255f, g = c.g / 255f, b = c.b / 255f;
            if (r > 0.9f && g > 0.9f && b > 0.9f) return h > 120f ? new Color(0.78f, 0.8f, 0.84f) : new Color(0.62f, 0.66f, 0.7f);  // Berge / Norden
            if (r > 0.9f && g < 0.35f) return new Color(0.46f, 0.2f, 0.15f);                    // Aschlande
            if (r > 0.9f && g > 0.9f && b < 0.4f) return new Color(0.62f, 0.56f, 0.3f);          // Ebenen
            if (r < 0.1f && g > 0.6f) return new Color(0.18f, 0.32f, 0.17f);                     // Schwarzwald
            if (r > 0.4f && g > 0.9f) return new Color(0.36f, 0.5f, 0.25f);                      // Wiesen
            if (r > 0.5f && g > 0.45f && b > 0.45f && r < 0.7f) return new Color(0.38f, 0.33f, 0.27f);  // Sumpf
            if (r < 0.3f && g < 0.3f && b < 0.3f) return new Color(0.27f, 0.25f, 0.32f);         // Nebellande
            return new Color(r * 0.6f, g * 0.6f, b * 0.6f);
        }

        private Vector2 W2M(Vector3 p) => new Vector2((p.x - m_cx) * m_scale, (p.z - m_cz) * m_scale);
        private Vector3 M2W(Vector2 m) => new Vector3(m_cx + m.x / m_scale, 0f, m_cz + m.y / m_scale);

        private void UpdateMap(float dt)
        {
            // Maus in Karten-Koordinaten (Mitte = 0)
            RectTransformUtility.ScreenPointToLocalPointInRectangle(m_mapArea, Input.mousePosition, null, out Vector2 mouse);
            bool inside = Mathf.Abs(mouse.x) <= 840f && Mathf.Abs(mouse.y) <= 458f;
            float wheel = Input.mouseScrollDelta.y;
            if (inside && Mathf.Abs(wheel) > 0.01f)
            {
                Vector3 before = M2W(mouse);
                m_scale = Mathf.Clamp(m_scale * (wheel > 0 ? 1.22f : 1f / 1.22f), 1680f / s_world, 8f);
                Vector3 after = M2W(mouse);
                m_cx += before.x - after.x; m_cz += before.z - after.z;
            }
            if (Input.GetMouseButtonDown(0) && inside) { m_down = true; m_dragging = false; m_dragFrom = mouse; m_dragCx = m_cx; m_dragCz = m_cz; }
            if (m_down && Input.GetMouseButton(0))
            {
                Vector2 d = mouse - m_dragFrom;
                if (d.magnitude > 5f) m_dragging = true;
                if (m_dragging) { m_cx = m_dragCx - d.x / m_scale; m_cz = m_dragCz - d.y / m_scale; }
            }
            // Bild-Ausschnitt
            float half = s_world * 0.5f;
            float uw = 1680f / m_scale / s_world, vh = 916f / m_scale / s_world;
            m_mapImg.uvRect = new Rect((m_cx + half) / s_world - uw * 0.5f, (m_cz + half) / s_world - vh * 0.5f, uw, vh);
            // Zonen
            int zi = 0;
            foreach (var z in Cinema.Zones)
            {
                var r = Pool(m_zonePool, m_zoneRoot, zi++, true);
                r.anchoredPosition = W2M(z.Pos); float sz = Mathf.Max(18f, z.R * 2f * m_scale); r.sizeDelta = new Vector2(sz, sz);
                var img = r.GetComponent<Image>(); img.color = z.Kind == 1 ? new Color(0.95f, 0.78f, 0.3f, 0.9f) : z.Kind == 2 ? new Color(0.45f, 0.82f, 0.95f, 0.9f) : z.Kind == 4 ? new Color(0.92f, 0.36f, 0.27f, 0.9f) : new Color(0.9f, 0.9f, 0.85f, 0.8f);
                var t = r.GetComponentInChildren<TextMeshProUGUI>(); t.text = z.Label; t.rectTransform.anchoredPosition = new Vector2(0, sz * 0.5f + 14f);
            }
            foreach (var rz in Cinema.Raids)
            {
                var r = Pool(m_zonePool, m_zoneRoot, zi++, true);
                r.anchoredPosition = W2M(rz.Pos); float sz = Mathf.Max(22f, 60f * m_scale); r.sizeDelta = new Vector2(sz, sz);
                r.GetComponent<Image>().color = rz.Running ? new Color(0.92f, 0.3f, 0.25f, 0.95f) : new Color(0.6f, 0.5f, 0.45f, 0.7f);
                var t = r.GetComponentInChildren<TextMeshProUGUI>(); t.text = "RAID " + rz.Label; t.rectTransform.anchoredPosition = new Vector2(0, sz * 0.5f + 14f);
            }
            for (int i = zi; i < m_zonePool.Count; i++) m_zonePool[i].gameObject.SetActive(false);
            // Gruppen (Nummer = Taste)
            string tip = ""; float tipD = 30f; Cinema.PInfo tipP = default; bool tipIsP = false; int tipSlot = -1;
            int bi = 0; m_placed.Clear();
            for (int s = 0; s < 9; s++)
            {
                var sl = Cinema.Slots[s]; if (sl == null || !sl.Used || sl.G == null) continue;
                var r = Pool(m_bubPool, m_bubbles, bi++, false);
                Vector2 mp = W2M(sl.G.Pos); r.anchoredPosition = mp;
                float sz = Mathf.Clamp(28f + Mathf.Sqrt(sl.G.Count) * 9f, 30f, 110f);
                bool fight = sl.G.Hits >= 3f;
                float pulse = fight ? 1f + 0.12f * Mathf.Sin(Time.unscaledTime * 7f) : 1f;
                r.sizeDelta = new Vector2(sz, sz) * pulse;
                var imgs = r.GetComponentsInChildren<Image>(true);
                imgs[0].color = fight ? new Color(0.95f, 0.35f, 0.25f, 0.42f) : new Color(0.95f, 0.78f, 0.35f, s == Cinema.Cur ? 0.45f : 0.26f);
                imgs[1].color = fight ? new Color(1f, 0.45f, 0.35f, 0.95f) : new Color(0.98f, 0.85f, 0.5f, s == Cinema.Cur ? 1f : 0.7f);
                var ts = r.GetComponentsInChildren<TextMeshProUGUI>(true);
                ts[0].text = "<b>" + (s + 1) + "</b>"; ts[1].text = sl.Label + "  <color=#C8C0AE><size=15>" + sl.G.Count + "</size></color>";
                ts[1].rectTransform.anchoredPosition = new Vector2(0, sz * 0.5f + 16f);
                // Namen nicht uebereinander: wer zuerst kommt (aktuelle Gruppe zuerst), behaelt ihn
                float lw = ts[1].GetPreferredValues().x + 10f;
                var lr = new Rect(mp.x - lw * 0.5f, mp.y + sz * 0.5f + 4f, lw, 24f);
                bool free = true; foreach (var q in m_placed) if (q.Overlaps(lr)) { free = false; break; }
                ts[1].enabled = free || s == Cinema.Cur;
                if (ts[1].enabled) m_placed.Add(lr);
                float dm = (mp - mouse).magnitude;
                if (dm < sz * 0.5f + 6f && dm < tipD) { tipD = dm; tipSlot = s; tip = (s + 1) + "  " + sl.Label + "  -  " + sl.G.Count + " players" + (fight ? "  -  FIGHT" : ""); }
            }
            for (int i = bi; i < m_bubPool.Count; i++) m_bubPool[i].gameObject.SetActive(false);
            // Spieler-Punkte
            int di = 0; long myUid = ZDOMan.GetSessionID();
            foreach (var p in Cinema.Players)
            {
                if (p.Uid == myUid) continue;
                Image d;
                if (di < m_dotPool.Count) d = m_dotPool[di];
                else { var rr = VastUI.Rect(m_dots, "D", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(10, 10)); d = VastUI.Img(rr, VastUI.Dot, Color.white, false); m_dotPool.Add(d); }
                di++;
                d.gameObject.SetActive(true);
                Vector2 mp = W2M(p.Pos);
                d.rectTransform.anchoredPosition = mp;
                bool tgt = p.Uid == Cinema.Target;
                float sz = tgt ? 18f : Mathf.Clamp(7f + m_scale * 2f, 8f, 14f);
                d.rectTransform.sizeDelta = new Vector2(sz, sz);
                d.color = tgt ? Color.white : ClanColor(p.Tag);
                float dm = (mp - mouse).magnitude;
                if (dm < 9f && dm < tipD) { tipD = dm; tipIsP = true; tipP = p; tip = Cinema.Display(p); }
            }
            for (int i = di; i < m_dotPool.Count; i++) m_dotPool[i].gameObject.SetActive(false);
            // eigene Kamera
            m_mapTitle.text = "WORLD MAP  -  " + Cinema.Players.Count + " PLAYERS  -  " + Cinema.UsedSlots() + " GROUPS";
            m_mapTip.text = inside ? tip : "";
            ((RectTransform)m_mapTip.transform).anchoredPosition = (Vector2)Input.mousePosition / Mathf.Max(0.01f, s_root.GetComponent<Canvas>().scaleFactor) + new Vector2(18f, -6f);
            // Klick (ohne Ziehen) = hin
            if (m_down && Input.GetMouseButtonUp(0))
            {
                m_down = false;
                if (!m_dragging && inside)
                {
                    MapOpen = false;
                    if (tipIsP) Cinema.MapPickPlayer(tipP);
                    else if (tipSlot >= 0) Cinema.SelectSlot(tipSlot, true);
                    else Cinema.MapPickPoint(M2W(mouse));
                }
                m_dragging = false;
            }
            if (Input.GetKeyDown(KeyCode.Escape)) MapOpen = false;
        }

        // Pool: Ring (Zonen) oder Blase (Gruppe: Schein + Ring + Nummer + Name)
        private RectTransform Pool(List<RectTransform> pool, RectTransform parent, int i, bool zone)
        {
            while (pool.Count <= i)
            {
                var r = VastUI.Rect(parent, zone ? "Z" : "G", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(40, 40));
                if (zone)
                {
                    VastUI.Img(r, Ring(), Color.white, false);
                    var t = VastUI.Label(r, "L", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(400, 26), "", 16, VastUI.Text, false);
                    t.enableWordWrapping = false; VastUI.Outline(t, 0.2f, Color.black);
                }
                else
                {
                    var g = VastUI.Stretch(r, "Glow"); VastUI.Img(g, VastUI.Glow, Color.white, false);
                    var ring = VastUI.Stretch(r, "Ring"); VastUI.Img(ring, Ring(), Color.white, false);
                    var num = VastUI.Label(r, "N", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(60, 40), "", 24, Color.white, true);
                    VastUI.Outline(num, 0.25f, Color.black);
                    var lab = VastUI.Label(r, "L", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(520, 28), "", 18, VastUI.Gold, true);
                    lab.enableWordWrapping = false; VastUI.Outline(lab, 0.25f, Color.black);
                }
                pool.Add(r);
            }
            var o = pool[i]; o.gameObject.SetActive(true); return o;
        }
    }
}
