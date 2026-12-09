using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RustyCrowd
{
    // Vastheim im Look des Spiels: eigenes Logo statt "Valheim", Join-Knopf als Teil des Menues (Varianten zum Durchklicken)
    public static class VastMenuStyle
    {
        public static ConfigEntry<int> CfgLogo, CfgJoin;
        public const int Logos = 5, Joins = 3;
        public static readonly string[] LogoNames = { "VALHEIM (original)", "VASTHEIM", "VASTHEIM + MMO", "VASTHEIM + MMO + DEEP NORTH", "VASTHEIM / MMO" };
        public static readonly string[] JoinNames = { "card on the right", "first entry in the menu", "big button above the menu" };

        static Image s_logo; static Sprite s_logoOrig; static bool s_logoOrigAspect; static Vector2 s_logoSize0;
        static readonly Sprite[] s_sprites = new Sprite[Logos];
        static RectTransform s_list; static Vector2 s_listPos0, s_listSize0; static bool s_listSaved;
        static GameObject s_entry, s_big, s_statusGo; static TextMeshProUGUI s_status; static Image s_bigGlow; static RectTransform s_bigBody;
        public static int AppliedJoin = -1;

        public static void Init(ConfigFile cfg)
        {
            CfgLogo = cfg.Bind("Vastheim", "MenuLogo", 4, "Main menu logo: 0 = original Valheim logo, 4 = VASTHEIM / MMO (1-3 only in dev builds)");
            CfgJoin = cfg.Bind("Vastheim", "JoinStyle", 2, "Join Vastheim in the main menu: 0 = card on the right, 1 = first entry in the menu list, 2 = big button above the menu list");
        }

        public static void Apply(FejdStartup fs)
        {
            if (fs == null || fs.m_mainMenu == null) return;
            try { ApplyLogo(fs, Mathf.Clamp(CfgLogo.Value, 0, Logos - 1)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Logo: " + e.Message); }
            try { ApplyJoin(fs, Mathf.Clamp(CfgJoin.Value, 0, Joins - 1)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Knopf: " + e.Message); }
        }

        // ------------------------------------------------------------------ Logo
        static void ApplyLogo(FejdStartup fs, int v)
        {
            if (s_logo == null)
            {
                foreach (var im in fs.m_mainMenu.GetComponentsInChildren<Image>(true))
                    if (im.sprite != null && im.sprite.name.IndexOf("DeepNorth_Logo", StringComparison.OrdinalIgnoreCase) >= 0) { s_logo = im; break; }
                if (s_logo == null) { CrowdPlugin.Log.LogInfo("Vastheim-Logo: Valheim-Logo nicht gefunden"); return; }
                s_logoOrig = s_logo.sprite; s_logoOrigAspect = s_logo.preserveAspect; s_logoSize0 = s_logo.rectTransform.sizeDelta;
            }
            if (v == 0) { s_logo.sprite = s_logoOrig; s_logo.preserveAspect = s_logoOrigAspect; s_logo.rectTransform.sizeDelta = s_logoSize0; return; }
            var sp = LogoSprite(v);
            if (sp == null) { s_logo.sprite = s_logoOrig; return; }
            s_logo.sprite = sp; s_logo.preserveAspect = true;
            s_logo.rectTransform.sizeDelta = s_logoSize0;
        }

        public static Sprite LogoSprite(int v)
        {
            if (s_sprites[v] != null) return s_sprites[v];
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Vastheim.logo_v" + v + ".png"))
                using (var ms = new MemoryStream())
                {
                    if (s == null) return null;
                    s.CopyTo(ms);
                    var t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    t.LoadImage(ms.ToArray(), true);
                    t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Trilinear; t.anisoLevel = 2;
                    t.name = "Vastheim_logo_v" + v;
                    var sp = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                    sp.name = t.name;
                    return s_sprites[v] = sp;
                }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Logo laden: " + e.Message); return null; }
        }

        // ------------------------------------------------------------------ Join im Menue
        static void ApplyJoin(FejdStartup fs, int v)
        {
            if (s_list == null)
            {
                foreach (var rt in fs.m_mainMenu.GetComponentsInChildren<RectTransform>(true))
                    if (rt.name == "MenuList") { s_list = rt; break; }
                if (s_list == null) { CrowdPlugin.Log.LogInfo("Vastheim-Knopf: Menue-Liste nicht gefunden"); return; }
            }
            if (!s_listSaved) { s_listPos0 = s_list.anchoredPosition; s_listSize0 = s_list.sizeDelta; s_listSaved = true; }
            if (s_statusGo == null) BuildStatus(fs);
            // Menue-Eintrag
            if (v == 1 && s_entry == null) BuildEntry();
            if (s_entry != null) s_entry.SetActive(v == 1);
            s_list.anchoredPosition = s_listPos0 + (v == 1 ? new Vector2(0, 34f) : Vector2.zero);
            s_list.sizeDelta = s_listSize0 + (v == 1 ? new Vector2(0, 46f) : Vector2.zero);
            // grosser Knopf
            if (v == 2 && s_big == null) BuildBig(fs);
            if (s_big != null) s_big.SetActive(v == 2);
            // Status-Zeile ueber der Liste (bei 1 und 2)
            if (s_statusGo != null)
            {
                s_statusGo.SetActive(v != 0);
                var rt = (RectTransform)s_statusGo.transform;
                rt.anchoredPosition = new Vector2(0f, s_list.anchoredPosition.y + (v == 2 ? 10f : 6f));
            }
            AppliedJoin = v;
        }

        static void BuildEntry()
        {
            Transform entries = s_list.Find("MenuEntries"); if (entries == null) return;
            Transform start = null;
            for (int i = 0; i < entries.childCount; i++)
            {
                var c = entries.GetChild(i);
                if (c.gameObject.activeSelf && c.GetComponent<Button>() != null) { start = c; break; }
            }
            if (start == null) return;
            s_entry = UnityEngine.Object.Instantiate(start.gameObject, entries);
            s_entry.name = "VastheimJoin";
            s_entry.transform.SetSiblingIndex(start.GetSiblingIndex());
            var b = s_entry.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent(); b.onClick.AddListener(VastJoin.Click);
            var tmp = s_entry.GetComponentInChildren<TextMeshProUGUI>(true);
            if (tmp != null) tmp.text = "<color=#FFC24D>Join Vastheim</color>";
            s_entry.AddComponent<VastEntryGlow>();
        }

        static void BuildStatus(FejdStartup fs)
        {
            s_statusGo = new GameObject("VastheimRealm", typeof(RectTransform));
            s_statusGo.transform.SetParent(s_list.parent, false);
            var rt = (RectTransform)s_statusGo.transform;
            rt.anchorMin = rt.anchorMax = s_list.anchorMin; rt.pivot = new Vector2(0.5f, 0f); rt.sizeDelta = new Vector2(700f, 30f);
            s_status = s_statusGo.AddComponent<TextMeshProUGUI>();
            s_status.raycastTarget = false; s_status.alignment = TextAlignmentOptions.Bottom; s_status.fontSize = 20f; s_status.enableWordWrapping = false;
            var src = fs.m_csStartButton != null ? fs.m_csStartButton.GetComponentInChildren<TextMeshProUGUI>(true) : null;
            if (src != null) { s_status.font = src.font; s_status.fontSharedMaterial = src.fontSharedMaterial; }
            s_status.color = Color.white;
            s_statusGo.SetActive(false);
        }

        static void BuildBig(FejdStartup fs)
        {
            if (fs.m_csStartButton == null) return;
            s_big = new GameObject("VastheimBig", typeof(RectTransform));
            s_big.transform.SetParent(s_list.parent, false);
            var rt = (RectTransform)s_big.transform;
            rt.anchorMin = rt.anchorMax = s_list.anchorMin; rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(380f, 70f); rt.anchoredPosition = new Vector2(0f, s_listPos0.y + 44f);
            var glow = VastUI.Rect(rt, "Glow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(620f, 210f));
            s_bigGlow = VastUI.Img(glow, VastUI.Glow, new Color(1f, 0.55f, 0.15f, 0.2f), false);
            var b = UnityEngine.Object.Instantiate(fs.m_csStartButton.gameObject, rt);
            b.name = "Button"; b.SetActive(true);
            var brt = (RectTransform)b.transform;
            brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 0.5f); brt.pivot = new Vector2(0.5f, 0.5f); brt.anchoredPosition = Vector2.zero; brt.sizeDelta = new Vector2(380f, 70f);
            foreach (var t in b.GetComponentsInChildren<Transform>(true)) if (t.name == "gamepad_hint") t.gameObject.SetActive(false);
            foreach (var c in b.GetComponents<MonoBehaviour>()) if (c != null && c.GetType().Name == "UIGamePad") c.enabled = false;
            var btn = b.GetComponent<Button>();
            btn.onClick = new Button.ButtonClickedEvent(); btn.onClick.AddListener(VastJoin.Click);
            foreach (var tmp in b.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                if (tmp.transform.parent != b.transform) continue;
                tmp.text = "Join Vastheim"; tmp.fontSize = 30f; tmp.enableAutoSizing = false; tmp.characterSpacing = 2f;
            }
            s_bigBody = brt;
            var pulse = s_big.AddComponent<VastButton>(); pulse.Glow = s_bigGlow; pulse.Body = brt;
            s_big.SetActive(false);
        }

        // Status-Zeile und Puls (aus VastMenu.Update)
        public static void Refresh(string statusText, bool open)
        {
            if (s_status != null && s_statusGo.activeSelf) s_status.text = statusText;
            if (s_big != null) { var vb = s_big.GetComponent<VastButton>(); if (vb != null) vb.Pulse = open; }
            if (s_entry != null) { var g = s_entry.GetComponent<VastEntryGlow>(); if (g != null) g.Pulse = open; }
        }

        // Vastheim-Logo als Bild (Charakter- und Ladebildschirm), oben links angeheftet
        public static RectTransform LogoImage(Transform parent, Vector2 pos, float height)
        {
            var sp = LogoSprite(4); if (sp == null) return null;
            float w = height * sp.rect.width / sp.rect.height;
            var r = VastUI.Rect(parent, "VastheimLogo", new Vector2(0f, 1f), new Vector2(0f, 1f), pos, new Vector2(w, height));
            var im = r.gameObject.AddComponent<Image>(); im.sprite = sp; im.preserveAspect = true; im.raycastTarget = false;
            return r;
        }

        public static void Reset() { s_logo = null; s_list = null; s_listSaved = false; s_entry = s_big = s_statusGo = null; s_status = null; AppliedJoin = -1; }
    }

    // leichtes Glimmen des Menue-Eintrags, wenn der Realm offen ist
    public class VastEntryGlow : MonoBehaviour
    {
        public bool Pulse; TextMeshProUGUI m_t; float m_base = -1f;
        void Update()
        {
            if (m_t == null) { m_t = GetComponentInChildren<TextMeshProUGUI>(true); if (m_t == null) return; }
            float p = Pulse ? 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 2.6f) : 0f;
            if (m_base < 0f) m_base = m_t.outlineWidth;
            m_t.transform.localScale = Vector3.one * (1f + 0.025f * p);
        }
    }

    // nur mit -vastui_dev: Varianten oben rechts durchklicken (wird in der Config gespeichert)
    public class VastStylePicker : MonoBehaviour
    {
        GameObject m_root; TextMeshProUGUI m_logo, m_join;
        void Start()
        {
            m_root = VastUI.Canvas("VastheimPicker", 60);
            var panel = VastUI.Rect(m_root.transform, "Panel", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -24f), new Vector2(560f, 116f));
            VastUI.Img(panel, VastUI.Panel, new Color(1, 1, 1, 0.92f));
            m_logo = Row(panel, -14f, "LOGO", d => Step(VastMenuStyle.CfgLogo, VastMenuStyle.Logos, d));
            m_join = Row(panel, -62f, "JOIN", d => Step(VastMenuStyle.CfgJoin, VastMenuStyle.Joins, d));
        }
        void OnDestroy() { if (m_root != null) Destroy(m_root); }

        TextMeshProUGUI Row(RectTransform panel, float y, string head, Action<int> step)
        {
            VastUI.Label(panel, head, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, y), new Vector2(80f, 40f), head, 22f, VastUI.Gold, true, TextAlignmentOptions.MidlineLeft);
            Arrow(panel, new Vector2(96f, y), "<", () => step(-1));
            var t = VastUI.Label(panel, head + "Val", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(140f, y), new Vector2(360f, 40f), "", 18f, VastUI.Text, false, TextAlignmentOptions.Midline);
            Arrow(panel, new Vector2(506f, y), ">", () => step(1));
            return t;
        }

        void Arrow(RectTransform panel, Vector2 pos, string s, Action a)
        {
            var r = VastUI.Rect(panel, "Arrow" + s, new Vector2(0f, 1f), new Vector2(0f, 1f), pos, new Vector2(40f, 40f));
            var img = VastUI.Img(r, VastUI.Pill, Color.white); img.raycastTarget = true;
            VastUI.Label(r, "T", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(40f, 40f), s, 26f, VastUI.Gold, true);
            var b = r.gameObject.AddComponent<Button>(); b.targetGraphic = img; b.onClick.AddListener(() => a());
        }

        void Step(ConfigEntry<int> e, int n, int d)
        {
            e.Value = ((e.Value + d) % n + n) % n;
            VastSound.Click();
            VastMenuStyle.Apply(FejdStartup.instance);
            CrowdPlugin.Log.LogInfo("vastui_dev: Logo " + VastMenuStyle.CfgLogo.Value + ", Knopf " + VastMenuStyle.CfgJoin.Value);
        }

        void Update()
        {
            if (m_root == null) return;
            var fs = FejdStartup.instance;
            bool show = fs != null && fs.m_mainMenu != null && fs.m_mainMenu.activeInHierarchy;
            m_root.SetActive(show);
            if (!show) return;
            int l = VastMenuStyle.CfgLogo.Value, j = VastMenuStyle.CfgJoin.Value;
            m_logo.text = (l + 1) + " / " + VastMenuStyle.Logos + "   " + VastMenuStyle.LogoNames[Mathf.Clamp(l, 0, VastMenuStyle.Logos - 1)];
            m_join.text = (j + 1) + " / " + VastMenuStyle.Joins + "   " + VastMenuStyle.JoinNames[Mathf.Clamp(j, 0, VastMenuStyle.Joins - 1)];
        }
    }
}
