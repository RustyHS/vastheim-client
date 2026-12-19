using System;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // 16.12. abends: "Odin sagt" muss viel schneller werden - mit /emote tippen geht das nicht. Waehrend Odin sagt laeuft, zeigt jeder
    // Client unten eine Emote-Leiste mit den Tasten 1-8 (gleiche Reihenfolge fuer alle). Taste = Emote sofort. Die Schnellleiste
    // (Gegenstaende 1-8) ist solange aus, damit niemand aus Versehen seine Axt zieht. Tippen (/wave) geht weiter.
    //   o|on|wave,cheer,...   Leiste an (Reihenfolge = Tasten)
    //   o|r|<emote>|<0/1 Falle>|<sekunden>   neue Runde (fuer die Anzeige "jetzt!")
    //   o|off                 Leiste aus
    public class OdinBar : MonoBehaviour
    {
        public static OdinBar I;
        public static bool Active;
        public static string[] Emos = new string[0];
        private static string s_target = ""; private static bool s_trick; private static float s_roundAt, s_roundLen;
        private static int s_last = -1; private static float s_lastAt;
        public static int Presses;
        public static void Init(GameObject go) { if (I == null) I = go.AddComponent<OdinBar>(); }

        public static bool Handle(string[] f)
        {
            if (f.Length < 2) return true;
            if (f[1] == "on") { Emos = f.Length > 2 ? f[2].Split(',') : new string[0]; Active = Emos.Length > 0; s_target = ""; CrowdPlugin.Log.LogInfo("Odin sagt: Emote-Leiste an (" + string.Join(",", Emos) + ")"); }
            else if (f[1] == "off") { Active = false; s_target = ""; }
            else if (f[1] == "r" && f.Length > 4)
            {
                s_target = f[2]; s_trick = f[3] == "1"; s_roundAt = Time.time;
                float.TryParse(f[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out s_roundLen);
            }
            return true;
        }

        private static bool Typing()
        {
            try { return (Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible() || InventoryGui.IsVisible() || Minimap.InTextInput(); } catch { return false; }
        }

        private void Update()
        {
            if (!Active || Emos.Length == 0 || Typing()) return;
            for (int i = 0; i < Emos.Length && i < 9; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i) || Input.GetKeyDown(KeyCode.Keypad1 + i)) { Do(i); break; }
        }

        private static void Do(int i)
        {
            var p = Player.m_localPlayer; if (p == null) return;
            string e = Emos[i];
            try { var em = (Emotes)Enum.Parse(typeof(Emotes), e, true); Emote.DoEmote(em); }
            catch { try { p.StartEmote(e, e != "sit"); } catch { } }
            s_last = i; s_lastAt = Time.time; Presses++;
        }

        private static GUIStyle s_box, s_key, s_name, s_head;
        private static Texture2D s_bg, s_bgHot, s_bgSel;
        private static Texture2D Tex(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }
        private void OnGUI()
        {
            if (!Active || Emos.Length == 0) return;
            try { if (Hud.IsUserHidden()) return; } catch { }
            if (s_box == null)
            {
                s_bg = Tex(new Color(0.06f, 0.05f, 0.04f, 0.82f)); s_bgHot = Tex(new Color(0.55f, 0.42f, 0.12f, 0.92f)); s_bgSel = Tex(new Color(0.2f, 0.45f, 0.2f, 0.92f));
                s_box = new GUIStyle(GUI.skin.box) { normal = { background = s_bg } };
                s_key = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter, normal = { textColor = new Color(1f, 0.84f, 0.45f) } };
                s_name = new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.LowerCenter, normal = { textColor = new Color(0.93f, 0.9f, 0.82f) } };
                s_head = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(1f, 0.84f, 0.45f) } };
            }
            float sc = Mathf.Clamp(Screen.height / 1080f, 0.7f, 2f);
            float w = 104f * sc, h = 70f * sc, gap = 8f * sc;
            int n = Mathf.Min(Emos.Length, 9);
            float tot = n * w + (n - 1) * gap, x0 = (Screen.width - tot) * 0.5f, y0 = Screen.height - 230f * sc;
            s_key.fontSize = Mathf.RoundToInt(22 * sc); s_name.fontSize = Mathf.RoundToInt(15 * sc); s_head.fontSize = Mathf.RoundToInt(16 * sc);
            GUI.Label(new Rect(x0, y0 - 28f * sc, tot, 24f * sc), "ODIN SAYS  -  press 1-" + n + " (only when odin says!)", s_head);
            for (int i = 0; i < n; i++)
            {
                var r = new Rect(x0 + i * (w + gap), y0, w, h);
                bool pressed = i == s_last && Time.time - s_lastAt < 0.6f;
                s_box.normal.background = pressed ? s_bgSel : s_bg;
                GUI.Box(r, GUIContent.none, s_box);
                GUI.Label(new Rect(r.x, r.y + 4f * sc, r.width, r.height * 0.55f), (i + 1).ToString(), s_key);
                GUI.Label(new Rect(r.x, r.y, r.width, r.height - 6f * sc), Say(Emos[i]), s_name);
            }
        }
        private static string Say(string e) => e == "thumbsup" ? "THUMBS UP" : e == "nonono" ? "NO NO NO" : e.ToUpperInvariant();
    }

    // Schnellleiste aus, solange die Odin-Leiste da ist (Tasten 1-8 = Emotes)
    [HarmonyPatch(typeof(Player), "UseHotbarItem")]
    internal static class OdinHotbarPatch
    {
        private static bool Prefix() => !OdinBar.Active;
    }
}
