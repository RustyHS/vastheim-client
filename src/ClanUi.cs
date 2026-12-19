using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace RustyCrowd
{
    // 12.12. (Rusty: "Das muss alles UI sein, so dass es sich moeglichst Vanilla anfuehlt"): Clan- und Raid-Menues statt Chat-Befehlen.
    //  - Ward: Umschalt+E -> Clan (Mitglieder, Raids, Raid-Zeiten, Einladungen, Clan gruenden)
    //  - Kriegsbanner (Hammer, "Raid banner"): in den Plot stellen, den man raiden will, E -> Zeit waehlen, Raid ankuendigen
    // Das Fenster ist eine Kopie von Valheims eigenem Handwerks-Fenster (Holzrahmen, Liste links, Details rechts, Knoepfe),
    // gefuellt mit den Daten vom Server. Aktionen gehen als die bekannten !clan/!raid-Befehle an den Server (ein Weg, schon getestet).
    public class ClanUi : MonoBehaviour
    {
        public static ClanUi I;
        public static bool Visible => I != null && I.m_canvas != null && I.m_canvas.activeSelf;
        public static int Opened, Actions;
        public static string LastMsg = "", LastShown = "";

        private GameObject m_canvas, m_root;
        private TMP_Text m_title, m_sub, m_name, m_desc;
        private Image m_icon, m_bigIcon;
        private RectTransform m_list, m_detail;
        private GameObject m_rowPrefab;
        private Button m_main, m_tabA, m_tabB, m_tabC;
        private readonly List<Button> m_extra = new List<Button>();
        private readonly List<GameObject> m_rows = new List<GameObject>();
        private float m_space = 30f, m_baseSize = 300f;
        private bool m_built;

        // Zustand vom Server
        private enum Mode { Clan, Banner }
        private Mode m_mode;
        private int m_tab;                 // 0 Mitglieder / Clans, 1 Raids
        private int m_sel = -1;
        private string m_state = "", m_target = "";
        private Vector3 m_bannerPos;
        private float m_wait;

        public struct Row { public string Name, Info, Key; public bool Dim; public Sprite Icon; public Color IconColor; }
        private readonly List<Row> m_data = new List<Row>();

        // ------------------------------------------------------------------ oeffnen
        public static void OpenClan()
        {
            if (!Ensure()) return;
            I.m_mode = Mode.Clan; I.m_tab = 0; I.m_sel = -1; I.Show();
            I.m_wait = Time.time; EventNet.Send("RustyClanUi", "state");
        }
        public static void OpenBanner(Vector3 pos)
        {
            if (!Ensure()) return;
            I.m_mode = Mode.Banner; I.m_sel = -1; I.m_bannerPos = pos; I.m_target = ""; I.Show();
            I.m_wait = Time.time;
            EventNet.Send("RustyClanUi", "target " + pos.x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + pos.z.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            EventNet.Send("RustyClanUi", "state");
        }
        public static void Close() { if (Visible) I.m_canvas.SetActive(false); }

        private static bool Ensure()
        {
            if (EventNet.Rpc == null) { Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "clans only work on a Vastheim server"); return false; }
            if (I == null) { var go = new GameObject("VastheimClanUi"); DontDestroyOnLoad(go); I = go.AddComponent<ClanUi>(); }
            try { I.Build(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Clan-Menue bauen: " + e); return false; }
            return I.m_built;
        }

        private void Show()
        {
            m_canvas.SetActive(true); Opened++;
            Refresh();
        }

        // ------------------------------------------------------------------ Daten vom Server
        public static void OnState(string s) { if (I == null) return; I.m_state = s ?? ""; if (Visible) I.Refresh(); }
        public static void OnTarget(string s) { if (I == null) return; I.m_target = s ?? ""; if (Visible) I.Refresh(); }
        public static void OnMsg(string s)
        {
            LastMsg = s ?? "";
            if (string.IsNullOrEmpty(LastMsg)) return;
            Player.m_localPlayer?.Message(MessageHud.MessageType.Center, LastMsg.Split('\n')[0]);
            if (Visible && I.m_mode == Mode.Banner) EventNet.Send("RustyClanUi", "target " + I.m_bannerPos.x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + I.m_bannerPos.z.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        }
        private static List<string[]> All(string data, string key)
        {
            var l = new List<string[]>();
            foreach (var line in data.Split('\n'))
                if (line.StartsWith(key + "=")) l.Add(line.Substring(key.Length + 1).Split('|'));
            return l;
        }
        private static string One(string data, string key) { var l = All(data, key); return l.Count > 0 ? string.Join("|", l[0]) : null; }

        private static void Cmd(string text)
        {
            Actions++;
            EventNet.Send("RustyClanUi", "cmd " + text);
        }

        // ------------------------------------------------------------------ Fenster bauen (Kopie des Handwerks-Fensters)
        private static string PathOf(Transform root, Transform t)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Insert(0, x.name);
            return string.Join("/", parts.ToArray());
        }
        private T Same<T>(Transform orig, Component c) where T : Component
        {
            if (c == null) return null;
            var t = m_root.transform.Find(PathOf(orig, c.transform));
            return t != null ? t.GetComponent<T>() : null;
        }

        private void Build()
        {
            if (m_built && m_root != null) return;
            var inv = InventoryGui.instance; if (inv == null) return;
            m_canvas = VastUI.Canvas("VastheimClanCanvas", 40, transform);
            var scaler = m_canvas.GetComponent<CanvasScaler>(); if (scaler != null) { scaler.referenceResolution = new Vector2(1920, 1080); scaler.matchWidthOrHeight = 1f; }
            var orig = inv.m_crafting;
            m_root = Instantiate(orig.gameObject, m_canvas.transform, false);
            m_root.name = "ClanPanel";
            m_root.SetActive(true);
            var rt = (RectTransform)m_root.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f); rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = new Vector2(0f, 40f);
            // Verknuepfungen zum Handwerks-Code loesen
            foreach (var b in m_root.GetComponentsInChildren<Button>(true)) b.onClick = new Button.ButtonClickedEvent();
            foreach (var mb in m_root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue; string ns = mb.GetType().Namespace ?? "";
                if (ns.StartsWith("UnityEngine") || ns.StartsWith("TMPro")) continue;
                string tn = mb.GetType().Name;
                if (tn == "UITooltip" || tn == "GuiBar" || tn == "UIGamePad" || tn == "ButtonSfx" || tn == "ButtonTextColor") continue;
                Destroy(mb);
            }
            m_title = Same<TMP_Text>(orig, inv.m_craftingStationName);
            m_icon = Same<Image>(orig, inv.m_craftingStationIcon);
            m_sub = Same<TMP_Text>(orig, inv.m_craftingStationLevel);
            var lvlRoot = Same<RectTransform>(orig, inv.m_craftingStationLevelRoot); if (lvlRoot != null) lvlRoot.gameObject.SetActive(false);      // Stufen-Stern oben rechts: lief mit Text ueber, X sitzt dort
            m_list = Same<RectTransform>(orig, inv.m_recipeListRoot);
            m_name = Same<TMP_Text>(orig, inv.m_recipeName);
            m_desc = Same<TMP_Text>(orig, inv.m_recipeDecription);
            m_bigIcon = Same<Image>(orig, inv.m_recipeIcon);
            m_main = Same<Button>(orig, inv.m_craftButton);
            m_tabA = Same<Button>(orig, inv.m_tabCraft);
            m_tabB = Same<Button>(orig, inv.m_tabUpgrade);
            foreach (var r in inv.m_recipeRequirementList) { var c = Same<RectTransform>(orig, r.transform); if (c != null) c.gameObject.SetActive(false); }
            foreach (var hide in new Component[] { inv.m_variantButton, inv.m_craftCancelButton, inv.m_repairButton, inv.m_qualityPanel, inv.m_minStationLevelIcon, inv.m_itemCraftType, inv.m_minStationLevelText })
            { var c = hide != null ? Same<RectTransform>(orig, hide.transform) : null; if (c != null) c.gameObject.SetActive(false); }
            try { var rg = Same<Image>(orig, inv.m_repairButtonGlow); if (rg != null) rg.gameObject.SetActive(false); } catch { }
            // leeres dunkles Feld unten links (Reparieren-Feld, Fortschritt): weg
            foreach (var tr in new Transform[] { inv.m_repairPanel, inv.m_repairPanelSelection, inv.m_craftProgressPanel })
            { try { var c = tr != null ? Same<RectTransform>(orig, tr) : null; if (c != null) c.gameObject.SetActive(false); } catch { } }
            m_space = inv.m_recipeListSpace; m_baseSize = 300f;
            try { m_baseSize = (float)AccessTools.Field(typeof(InventoryGui), "m_recipeListBaseSize").GetValue(inv); } catch { }
            if (m_list != null) for (int i = m_list.childCount - 1; i >= 0; i--) Destroy(m_list.GetChild(i).gameObject);
            m_rowPrefab = inv.m_recipeElementPrefab;
            m_detail = m_name != null ? (RectTransform)m_name.transform.parent : rt;
            if (m_main != null)
            {
                // alle 6 Knoepfe sind Kopien des Handwerks-Knopfs; der Knopf selbst bleibt versteckt (er behielt sonst "Crafting" als Text)
                var orig0 = m_main; Button first = null;
                for (int i = 0; i <= 5; i++)
                {
                    var b = Instantiate(orig0.gameObject, orig0.transform.parent, false).GetComponent<Button>();
                    int k = i; b.onClick = new Button.ButtonClickedEvent(); b.onClick.AddListener(() => OnButton(k));
                    var brt = (RectTransform)b.transform; brt.anchoredPosition = ((RectTransform)orig0.transform).anchoredPosition + new Vector2(0f, i * (((RectTransform)orig0.transform).rect.height + 6f));
                    if (i == 0) first = b; else m_extra.Add(b);
                }
                orig0.gameObject.SetActive(false);
                m_main = first;
            }
            if (m_tabA != null) m_tabA.onClick.AddListener(() => { m_tab = 0; m_sel = -1; Refresh(); });
            if (m_tabB != null) m_tabB.onClick.AddListener(() => { m_tab = 1; m_sel = -1; Refresh(); });
            if (m_tabB != null)
            {
                // dritter Reiter "Odin" (Tribut), Kopie des zweiten, rechts daneben
                m_tabC = Instantiate(m_tabB.gameObject, m_tabB.transform.parent, false).GetComponent<Button>();
                m_tabC.onClick = new Button.ButtonClickedEvent(); m_tabC.onClick.AddListener(() => { m_tab = 2; m_sel = -1; Refresh(); });
                var ta = (RectTransform)m_tabA.transform; var tb = (RectTransform)m_tabB.transform; var tc = (RectTransform)m_tabC.transform;
                float step = tb.anchoredPosition.x - ta.anchoredPosition.x; if (Mathf.Abs(step) < 10f) step = tb.rect.width + 6f;
                tc.anchoredPosition = tb.anchoredPosition + new Vector2(step, 0f);
            }
            // Schliessen-Knopf oben rechts (wie beim Haendler: X)
            var close = Instantiate(m_main.gameObject, rt, false).GetComponent<Button>();
            close.onClick = new Button.ButtonClickedEvent(); close.onClick.AddListener(Close);
            var crt = (RectTransform)close.transform; crt.anchorMin = crt.anchorMax = new Vector2(1f, 1f); crt.pivot = new Vector2(1f, 1f); crt.sizeDelta = new Vector2(44f, 36f); crt.anchoredPosition = new Vector2(-12f, -10f);
            SetLabel(close, "X");
            m_canvas.SetActive(false);
            m_built = m_title != null && m_list != null && m_main != null;
            CrowdPlugin.Log.LogInfo("Clan-Menue gebaut: " + (m_built ? "ok" : "Teile fehlen (Titel " + (m_title != null) + ", Liste " + (m_list != null) + ", Knopf " + (m_main != null) + ")"));
        }

        private static void SetLabel(Button b, string text)
        {
            if (b == null) return;
            foreach (var t in b.GetComponentsInChildren<TMP_Text>(true))
            {
                string n = t.gameObject.name.ToLowerInvariant();
                if (n.Contains("hint") || n.Contains("key") || n.Contains("gamepad")) continue;
                t.text = text;
            }
        }
        private static void ShowButton(Button b, string text, bool on, bool interactable = true)
        {
            if (b == null) return;
            b.gameObject.SetActive(on);
            if (!on) return;
            SetLabel(b, text); b.interactable = interactable;
        }

        // ------------------------------------------------------------------ Inhalt
        private string[] m_btnCmd = new string[6];
        private string[] m_btnLabel = new string[6];

        private void SetButtons(params string[] labelCmd)
        {
            for (int i = 0; i < 6; i++) { m_btnLabel[i] = null; m_btnCmd[i] = null; }
            for (int i = 0; i + 1 < labelCmd.Length && i / 2 < 6; i += 2) { m_btnLabel[i / 2] = labelCmd[i]; m_btnCmd[i / 2] = labelCmd[i + 1]; }
            ShowButton(m_main, m_btnLabel[0], m_btnLabel[0] != null, m_btnCmd[0] != null);
            for (int i = 0; i < m_extra.Count; i++) ShowButton(m_extra[i], m_btnLabel[i + 1], m_btnLabel[i + 1] != null, m_btnCmd[i + 1] != null);
        }

        private void OnButton(int i)
        {
            string c = m_btnCmd[i]; if (string.IsNullOrEmpty(c)) return;
            if (c == "@create") { AskCreate(); return; }
            if (c == "@close") { Close(); return; }
            if (c.StartsWith("@odin:")) { int need = int.Parse(c.Substring(6)); var t = Pick(Valuables(), need, out int got); if (got >= need) Give(t); return; }
            if (c == "@use") { Actions++; EventNet.Send("RustyClanUi", "odin use"); return; }
            if (c.StartsWith("@war:")) { int need = int.Parse(c.Substring(5)); var t = Pick(Valuables(), need, out int got); if (got >= need) Give(t, true); return; }
            if (c.StartsWith("@give:")) { var g = c.Split(':'); Give(new Dictionary<string, int> { { g[1], int.Parse(g[2]) } }); return; }
            Cmd(c);
        }

        private void Refresh()
        {
            if (!m_built) return;
            LastShown = "";
            m_data.Clear();
            string s = m_state;
            bool on = One(s, "on") == "1";
            var clan = One(s, "clan"); string[] c = clan != null ? clan.Split('|') : null;
            char myRole = c != null && c.Length > 2 && c[2].Length > 0 ? c[2][0] : ' ';
            bool lead = myRole == 'j' || myRole == 'h';
            string detailName = "", detailText = "";
            SetButtons();
            if (m_mode == Mode.Banner) { RefreshBanner(c, myRole); return; }

            m_title.text = c != null ? c[1] + "  [" + c[0] + "]" : "Clans";
            if (m_sub != null) m_sub.text = c != null ? RoleName(myRole) : "";
            if (m_tabA != null) { m_tabA.gameObject.SetActive(c != null); SetLabel(m_tabA, "Members"); m_tabA.interactable = m_tab != 0; }
            if (m_tabB != null) { m_tabB.gameObject.SetActive(c != null); SetLabel(m_tabB, "Raids"); m_tabB.interactable = m_tab != 1; }
            if (m_tabC != null) { m_tabC.gameObject.SetActive(c != null && One(s, "odin") != null); SetLabel(m_tabC, "Odin"); m_tabC.interactable = m_tab != 2; }
            if (string.IsNullOrEmpty(s) && Time.time - m_wait < 5f) { Fill(); Detail("Clan", "loading ...", null); return; }
            if (!on) { Fill(); Detail("Clans", "clans are not open on this server yet", null); return; }

            if (c == null)
            {
                // kein Clan: Einladungen + gruenden
                foreach (var inv in All(s, "inv")) m_data.Add(new Row { Name = "Invite: [" + inv[0] + "] " + inv[1], Key = "inv:" + inv[0], Icon = VastUI.Dot, IconColor = VastUI.Amber });
                m_data.Add(new Row { Name = "Found a clan", Key = "create", Icon = VastUI.Dot, IconColor = VastUI.Green });
                if (m_sel < 0) m_sel = 0;
                Fill();
                var r = m_data[Mathf.Clamp(m_sel, 0, m_data.Count - 1)];
                string wait = One(s, "wait");
                if (r.Key == "create") Detail("Found a clan", "Pick a name and a tag (3-4 letters). You will be its jarl.\nClan members can build on all clan plots and fight together in raids." + (wait != null ? "\n\n" + wait : ""), VastUI.Dot, "Found a clan", "@create");
                else { string tag = r.Key.Substring(4); Detail(r.Name.Substring(8), "You are invited to join this clan.\nNewcomers can build on clan plots right away, but can't tear anything down or open clan chests for the first hours." + (wait != null ? "\n\n" + wait : ""), VastUI.Dot, "Join [" + tag + "]", "!clan join " + tag); }
                return;
            }

            if (m_tab == 0)
            {
                var near = All(s, "near");
                if (lead) m_data.Add(new Row { Name = "+ Invite a player", Key = "invite", Icon = VastUI.Dot, IconColor = VastUI.Amber });
                foreach (var m in All(s, "m"))
                {
                    if (m.Length < 4) continue;
                    m_data.Add(new Row { Name = m[0] + (m[3] == "1" ? " (you)" : ""), Info = m[1], Key = "m:" + m[0] + ":" + m[1] + ":" + m[3], Icon = VastUI.Dot, IconColor = m[2] == "1" ? VastUI.Green : VastUI.Gray, Dim = m[2] != "1" });
                }
                if (m_sel < 0 || m_sel >= m_data.Count) m_sel = lead ? 1 : 0;
                if (m_sel >= m_data.Count) m_sel = 0;
                Fill();
                var r = m_data[m_sel];
                if (r.Key == "invite")
                {
                    if (near.Count == 0) Detail("Invite", "Stand next to the player you want to invite (40 m), then open this again.", VastUI.Dot);
                    else
                    {
                        var bl = new List<string>(); for (int i = 0; i < near.Count && i < 6; i++) { bl.Add("Invite " + near[i][0]); bl.Add("!clan invite " + near[i][0]); }
                        Detail("Invite", "Players near you. They get 15 minutes to accept.", VastUI.Dot, bl.ToArray());
                    }
                    return;
                }
                var p = r.Key.Split(':'); string who = p[1]; char role = p[2].Length > 0 ? p[2][0] : 'k'; bool me = p[3] == "1";
                string txt = RoleName(role) + (r.Dim ? " - offline" : " - online") + "\n\n" + RoleHelp(role);
                var b = new List<string>();
                if (me)
                {
                    if (myRole == 'j') { b.Add("Disband the clan"); b.Add("!clan disband"); }
                    else { b.Add("Leave the clan"); b.Add("!clan leave"); }
                }
                else if (lead)
                {
                    if (myRole == 'j' && role == 'h') { b.Add("Make jarl"); b.Add("!clan jarl " + who); }
                    if (role == 'n' || role == 'k') { b.Add("Promote"); b.Add("!clan promote " + who); }
                    if (role == 'h' && myRole == 'j') { b.Add("Demote"); b.Add("!clan demote " + who); }
                    if (RoleRank(role) > RoleRank(myRole)) { b.Add("Kick"); b.Add("!clan kick " + who); }
                }
                Detail(who, txt, VastUI.Dot, b.ToArray());
                return;
            }

            if (m_tab == 2) { RefreshOdin(s, myRole); return; }

            // Raids
            var raids = All(s, "raid");
            for (int ri = 0; ri < raids.Count; ri++)
            {
                var r0 = raids[ri];
                if (r0.Length < 9) continue;
                bool att = r0[4] == "a";
                // Schluessel nur mit Index: die Felder enthalten Uhrzeiten mit ":" (frueher zerfiel die Zeile beim Aufteilen)
                m_data.Add(new Row { Name = "[" + r0[1] + "] vs [" + r0[2] + "]", Info = r0[3], Key = "raid:" + ri, Icon = VastUI.Dot, IconColor = att ? VastUI.Amber : new Color(0.85f, 0.3f, 0.25f) });
            }
            m_data.Add(new Row { Name = "Raid times", Key = "windows", Icon = VastUI.Dot, IconColor = VastUI.Gray });
            if (m_sel < 0 || m_sel >= m_data.Count) m_sel = 0;
            Fill();
            var rr = m_data[m_sel];
            string shield = One(s, "shield"), wins = One(s, "windows") ?? "?";
            if (rr.Key == "windows")
            {
                string t = "Your plots can only be raided in these hours: " + wins + "\nRaids are announced at least 12 hours ahead." + (shield != null ? "\n\nShield on your plots until " + shield : "");
                if (myRole == 'j') Detail("Raid times", t + "\n\nOnly the jarl can change them.", VastUI.Dot, "17-20", "!clan windows 17-20", "19-22", "!clan windows 19-22", "21-24", "!clan windows 21-24", "13-16 + 19-22", "!clan windows 13-16 19-22", "19-22 + 22-01", "!clan windows 19-22 22-1");
                else Detail("Raid times", t + "\n\nOnly the jarl can change them.", VastUI.Dot);
                return;
            }
            var g = raids[int.Parse(rr.Key.Substring(5))];      // id|att|def|when|side|signed|me|state|where
            bool attk = g[4] == "a", signed = g[6] == "1", running = g[7] == "r";
            string d = (attk ? "Your clan attacks [" + g[2] + "]" : "[" + g[1] + "] attacks your clan") + "\n" + (running ? "RUNNING NOW" : g[3]) + "\nPlot " + (g.Length > 8 ? g[8] : "") + "\n" + g[5] + (g[5] == "1" ? " attacker" : " attackers") + " signed up" + (signed ? " - you too" : "");
            if (!attk) d += "\n\nBe there: as long as your ward stands, you respawn at it.";
            var bb = new List<string>();
            if (attk && !running) { if (signed) { bb.Add("Leave the raid"); bb.Add("!raid leave"); } else { bb.Add("Join the raid"); bb.Add("!raid join"); } }
            if (attk && !running && lead) { bb.Add("Call it off"); bb.Add("!raid cancel"); }
            Detail(rr.Name, d, VastUI.Dot, bb.ToArray());
        }

        private void RefreshBanner(string[] c, char myRole)
        {
            string t = m_target;
            m_title.text = "Raid banner";
            { var df = One(t, "def"); if (df != null) m_title.text = "Raid on [" + df.Split('|')[0] + "]"; }
            if (m_tabA != null) m_tabA.gameObject.SetActive(false);
            if (m_tabB != null) m_tabB.gameObject.SetActive(false);
            if (m_tabC != null) m_tabC.gameObject.SetActive(false);
            if (string.IsNullOrEmpty(t)) { if (m_sub != null) m_sub.text = ""; Fill(); Detail("Raid banner", "asking Hugin ...", VastUI.Dot); return; }
            var def = One(t, "def"); string[] d = def != null ? def.Split('|') : null;
            if (m_sub != null) m_sub.text = d != null ? "[" + d[0] + "] " + d[1] : "";
            var errs = All(t, "err"); string err = errs.Count > 0 ? string.Join("\n", errs.ConvertAll(x => string.Join("|", x)).ToArray()) : null;
            var mine = One(t, "mine");
            var plot = One(t, "plot"); string[] pl = plot != null ? plot.Split('|') : null;
            string info = (d != null ? "Target: [" + d[0] + "] " + d[1] + "\n" : "") + (pl != null && pl.Length > 2 ? "Plot " + pl[0] + " of " + pl[1] + ", " + pl[2] + "\n" : "") + (One(t, "windows") != null ? "Raid times: " + One(t, "windows") + "\n" : "") + (One(t, "shield") != null ? "Shield until " + One(t, "shield") + "\n" : "");
            if (mine != null)
            {
                var m = mine.Split('|');      // id|defTag|when|signed|me|state
                m_data.Add(new Row { Name = "Raid on [" + m[1] + "]", Info = m[2], Key = "mine", Icon = VastUI.Dot, IconColor = VastUI.Amber });
            }
            foreach (var sl in All(t, "slot"))
            {
                if (sl.Length < 2) continue;
                // "sat 08:30 CET (in 1 h 39 min)" -> Zeile "Sat 08:30", grau dahinter "in 1 h 39 min"
                string nm = sl[1], inf = ""; int k = nm.IndexOf(" ("); if (k > 0) { inf = nm.Substring(k + 2).TrimEnd(')'); nm = nm.Substring(0, k); }
                nm = nm.Replace(" CET", "").Replace(" CEST", ""); if (nm.Length > 0) nm = char.ToUpperInvariant(nm[0]) + nm.Substring(1);
                m_data.Add(new Row { Name = nm, Info = inf, Key = "slot:" + sl[0] + ":" + sl[1].Replace(":", "."), Icon = VastUI.Dot, IconColor = VastUI.Gray });
            }
            if (m_sel < 0 || m_sel >= m_data.Count) m_sel = 0;
            Fill();
            if (m_data.Count == 0) { Detail("Raid banner", info + "\n" + (err ?? "no free time to raid this plot right now"), VastUI.Dot); return; }
            var r = m_data[m_sel];
            if (r.Key == "mine")
            {
                var m = mine.Split('|'); bool me = m[4] == "1", run = m[5] == "r";
                var b = new List<string>();
                if (!run) { if (me) { b.Add("Leave the raid"); b.Add("!raid leave"); } else { b.Add("Join the raid"); b.Add("!raid join"); } }
                if (!run && (myRole == 'j' || myRole == 'h')) { b.Add("Call it off"); b.Add("!raid cancel"); }
                Detail("Raid on [" + m[1] + "]", (run ? "RUNNING NOW" : m[2]) + "\n" + m[3] + " attackers signed up" + (me ? " - you too" : ""), VastUI.Dot, b.ToArray());
                return;
            }
            long when = long.Parse(r.Key.Split(':')[1]);
            bool can = err == null && One(t, "ok") == "1";
            string plotArg = One(t, "plotarg") ?? "";
            string cmd = "!raid declare " + (d != null ? d[0] : "?") + (plotArg.Length > 0 ? " " + plotArg : "") + " @" + when;
            Detail("Raid at " + r.Name + (string.IsNullOrEmpty(r.Info) ? "" : " (" + r.Info + ")"), info + "\nHugin tells everyone right away, and the defenders get a warning 1 hour and 10 minutes before.\nYour clan signs up here or in the clan menu (Shift+E at a ward)." + (err != null ? "\n\n" + err : ""), VastUI.Dot, can ? "Declare the raid" : null, can ? cmd : null);
        }

        // ------------------------------------------------------------------ Odin (Tribut)
        // odin=state|text|price|bank|plots|members|outposts|block|startneed|maxneed
        private static readonly Dictionary<string, int> s_trophy = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            {"TrophyBoar",1},{"TrophyDeer",1},{"TrophyNeck",1},
            {"TrophyGreydwarf",2},{"TrophyGreydwarfBrute",2},{"TrophyGreydwarfShaman",2},{"TrophySkeleton",2},{"TrophySkeletonPoison",2},{"TrophyFrostTroll",3},{"TrophyGhost",2},{"TrophyBjorn",2},
            {"TrophyDraugr",4},{"TrophyDraugrElite",4},{"TrophyBlob",4},{"TrophyLeech",4},{"TrophySurtling",4},{"TrophyWraith",4},{"TrophyAbomination",5},{"TrophyKvastur",4},
            {"TrophyWolf",6},{"TrophyFenring",6},{"TrophyHatchling",6},{"TrophySGolem",7},{"TrophyCultist",6},{"TrophyUlv",6},{"TrophyBjornUndead",6},
            {"TrophyLox",8},{"TrophyDeathsquito",8},{"TrophyGoblin",8},{"TrophyGoblinBrute",8},{"TrophyGoblinShaman",8},{"TrophyGrowth",8},{"TrophySerpent",8},
            {"TrophySeeker",10},{"TrophySeekerBrute",10},{"TrophyTick",10},{"TrophyGjall",10},{"TrophyDvergr",10},{"TrophyHare",10},
            {"TrophyCharredArcher",12},{"TrophyCharredMage",12},{"TrophyCharredMelee",12},{"TrophyAsksvin",12},{"TrophyVolture",12},{"TrophyMorgen",12},{"TrophyFallenValkyrie",12},{"TrophyBonemawSerpent",12},
            {"TrophyEikthyr",10},{"TrophyTheElder",20},{"TrophyBonemass",30},{"TrophyDragonQueen",40},{"TrophyGoblinKing",50},{"TrophySeekerQueen",60},{"TrophyFader",70},
        };
        public static string PrefabOf(ItemDrop.ItemData it) => it?.m_dropPrefab != null ? it.m_dropPrefab.name : null;
        public static int OdinValue(ItemDrop.ItemData it)
        {
            string n = PrefabOf(it); if (n == null) return 0;
            if (n == "Coins") return 1;
            if (it.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Trophy) return s_trophy.TryGetValue(n, out int v) ? v : 2;
            return it.m_shared.m_value > 0 ? it.m_shared.m_value : 0;
        }
        private class Offer { public string Prefab, Name; public int Value, Count; public Sprite Icon; }
        private static List<Offer> Valuables()
        {
            var l = new List<Offer>(); var p = Player.m_localPlayer; if (p == null) return l;
            foreach (var it in p.GetInventory().GetAllItems())
            {
                if (it == null || it.m_equipped) continue;
                int v = OdinValue(it); if (v <= 0) continue;
                string pf = PrefabOf(it); var o = l.Find(x => x.Prefab == pf);
                if (o == null) { o = new Offer { Prefab = pf, Name = Localization.instance != null ? Localization.instance.Localize(it.m_shared.m_name) : pf, Value = v, Icon = it.GetIcon() }; l.Add(o); }
                o.Count += it.m_stack;
            }
            l.Sort((a, b) => b.Value.CompareTo(a.Value));
            return l;
        }
        // waehlt Opfergaben fuer mindestens 'need' Gunst: groesste zuerst, solange sie nicht ueberschiessen, dann mit dem kleinsten Stueck auffuellen
        private static Dictionary<string, int> Pick(List<Offer> have, int need, out int got)
        {
            var take = new Dictionary<string, int>(); got = 0;
            foreach (var o in have)      // absteigend nach Wert
            {
                if (got >= need) break;
                int n = Mathf.Min(o.Count, (need - got) / o.Value);
                if (n > 0) { take[o.Prefab] = n; got += n * o.Value; }
            }
            if (got < need)
            {
                for (int i = have.Count - 1; i >= 0 && got < need; i--)      // kleinstes Stueck, das noch da ist
                {
                    var o = have[i]; int used = take.TryGetValue(o.Prefab, out int u) ? u : 0;
                    while (used < o.Count && got < need) { used++; got += o.Value; }
                    take[o.Prefab] = used;
                }
            }
            return take;
        }
        private static Dictionary<string, int> s_pending;
        private static void Give(Dictionary<string, int> take, bool war = false)
        {
            var p = Player.m_localPlayer; if (p == null || take.Count == 0) return;
            var inv = p.GetInventory(); var sb = new System.Text.StringBuilder(); var done = new Dictionary<string, int>();
            foreach (var kv in take)
            {
                int left = kv.Value;
                foreach (var it in new List<ItemDrop.ItemData>(inv.GetAllItems()))
                {
                    if (left <= 0) break;
                    if (it == null || it.m_equipped || PrefabOf(it) != kv.Key) continue;
                    int n = Mathf.Min(left, it.m_stack); inv.RemoveItem(it, n); left -= n;
                    done[kv.Key] = (done.TryGetValue(kv.Key, out int d) ? d : 0) + n;
                }
            }
            foreach (var kv in done) { if (sb.Length > 0) sb.Append(','); sb.Append(kv.Key).Append(':').Append(kv.Value); }
            if (sb.Length == 0) return;
            s_pending = done; Actions++;
            EventNet.Send("RustyClanUi", "odin " + (war ? "war " : "") + sb);
            CrowdPlugin.Log.LogInfo("Odin: geopfert " + sb);
        }
        public static void OnOdinBack(string list)
        {
            // Server hat abgelehnt: die Sachen zurueck ins Inventar (was der Client selbst genommen hat)
            var p = Player.m_localPlayer; var back = s_pending; s_pending = null;
            if (p == null || back == null || ObjectDB.instance == null) return;
            int n = 0;
            foreach (var kv in back) { var go = ObjectDB.instance.GetItemPrefab(kv.Key); if (go != null && p.GetInventory().AddItem(go, kv.Value)) n += kv.Value; else if (go != null) { for (int i = 0; i < kv.Value; i++) UnityEngine.Object.Instantiate(go, p.transform.position + Vector3.up, Quaternion.identity); n += kv.Value; } }
            CrowdPlugin.Log.LogInfo("Odin: abgelehnt, " + n + " Teile zurueck");
        }
        private void RefreshOdin(string s, char myRole)
        {
            var o = One(s, "odin"); var f = o != null ? o.Split('|') : null;
            if (f == null || f.Length < 10) { Fill(); Detail("Odin", "Odin's protection is not available here", VastUI.Dot); return; }
            string st = f[0]; int price = int.Parse(f[2]), bank = int.Parse(f[3]), startNeed = int.Parse(f[8]), maxNeed = int.Parse(f[9]); string block = f[7];
            var have = Valuables(); int total = 0; foreach (var v in have) total += v.Value * v.Count;
            Color gold = new Color(0.95f, 0.78f, 0.3f);
            m_data.Add(new Row { Name = st == "on" ? "Under Odin's protection" : st == "grace" ? "Odin's favour fades" : "Odin's protection", Key = "odin", Icon = VastUI.Dot, IconColor = st == "on" ? gold : st == "grace" ? VastUI.Amber : VastUI.Gray });
            foreach (var v in have) m_data.Add(new Row { Name = v.Name + " x" + v.Count, Info = (v.Value * v.Count) + " favour", Key = "item:" + v.Prefab, Icon = v.Icon, IconColor = Color.white });
            if (m_sel < 0 || m_sel >= m_data.Count) m_sel = 0;
            Fill();
            var r = m_data[m_sel];
            string why = "Odin protects your clan's plots in the middle ring from raids. While protected, you can't declare raids yourself.";
            string cost = "Price: " + price + " favour/day (" + f[4] + (f[4] == "1" ? " plot, " : " plots, ") + f[5] + (f[5] == "1" ? " member" : " members") + (f[6] != "0" ? ", " + f[6] + " outposts" : "") + ")";
            string val = "Coins count 1, valuables their value (amber 5, amber pearl 10, ruby 20, silver necklace 30), trophies by biome (meadows 1 ... ashlands 12).";
            int warCost = f.Length > 10 ? int.Parse(f[10]) : 0;
            if (r.Key == "odin")
            {
                string t = f[1] + "\n\n" + cost + "\nYour valuables: " + total + " favour" + (bank > 0 ? "\nFavour with Odin: " + bank : "") + "\n\n" + why + (warCost > 0 ? "\nA raid declaration costs " + warCost + " favour (war offering) - the defenders get it if the raid fails." : "");
                var b = new List<string>();
                // Kriegsopfer: nur ohne Schutz (wer geschuetzt ist, kann sowieso keine Raids ankuendigen)
                if (warCost > 0 && st == "none") { b.Add(total >= warCost ? "War offering (" + warCost + ")" : "War offering needs " + warCost); b.Add(total >= warCost ? "@war:" + warCost : null); }
                if (!string.IsNullOrEmpty(block)) { Detail("Odin", t + "\n\n" + block, VastUI.Dot, b.ToArray()); return; }
                int need3 = st == "none" ? Mathf.Max(startNeed, 1) : Mathf.Max(0, Mathf.CeilToInt(3f * price) - bank);
                int need7 = Mathf.Max(0, Mathf.CeilToInt(7f * price) - bank);
                if (st != "none") { need7 = Mathf.Min(need7, maxNeed); need3 = Mathf.Min(need3, maxNeed); }
                if (st == "none" && startNeed == 0 && bank > 0) { b.Add("Use favour: " + Mathf.Min(14, bank / Mathf.Max(1, price)) + " days"); b.Add("@use"); }      // Gunst liegt schon bei Odin
                string verb = st == "none" ? "Offer for " : "Add ";      // schon geschuetzt: verlaengern
                b.Add(total >= need3 ? verb + "3 days (" + need3 + ")" : "3 days need " + need3 + " favour"); b.Add(total >= need3 ? "@odin:" + need3 : null);
                if (need7 > need3) { b.Add(total >= need7 ? verb + "7 days (" + need7 + ")" : "7 days need " + need7); b.Add(total >= need7 ? "@odin:" + need7 : null); }
                if (maxNeed > need7) { b.Add(total >= maxNeed ? (st == "none" ? "Offer for 14 days (" : "Fill up to 14 days (") + maxNeed + ")" : "14 days need " + maxNeed); b.Add(total >= maxNeed ? "@odin:" + maxNeed : null); }
                Detail(st == "on" ? "Under Odin's protection" : "Odin", t, VastUI.Dot, b.ToArray());
                return;
            }
            var it = have.Find(x => "item:" + x.Prefab == r.Key);
            if (it == null) { Detail("Odin", "", VastUI.Dot); return; }
            string t2 = it.Name + ": " + it.Value + " favour each, you have " + it.Count + " (" + (it.Value * it.Count) + " favour)\n\n" + cost + "\n\n" + val;
            if (!string.IsNullOrEmpty(block)) { Detail(it.Name, t2 + "\n\n" + block, VastUI.Dot); return; }
            Detail(it.Name, t2, VastUI.Dot, "Offer all " + it.Count, "@give:" + it.Prefab + ":" + it.Count, it.Count > 1 ? "Offer 1" : null, it.Count > 1 ? "@give:" + it.Prefab + ":1" : null);
        }

        private void Detail(string name, string text, Sprite icon, params string[] buttons)
        {
            if (m_name != null) m_name.text = name ?? "";
            if (m_desc != null) m_desc.text = text ?? "";
            if (m_bigIcon != null) { m_bigIcon.gameObject.SetActive(false); }
            // Paare (Beschriftung, Befehl): ohne Beschriftung weg; ohne Befehl = grau (nicht klickbar)
            var bl = new List<string>(); for (int i = 0; i + 1 < buttons.Length + 1; i += 2) { string lb = buttons[i], cm = i + 1 < buttons.Length ? buttons[i + 1] : null; if (lb == null) continue; bl.Add(lb); bl.Add(cm); }
            SetButtons(bl.ToArray());
            LastShown = (name ?? "") + " | " + (text ?? "").Replace("\n", " / ") + " | Knoepfe: " + string.Join(", ", Array.FindAll(m_btnLabel, x => x != null));
        }

        private void Fill()
        {
            foreach (var r in m_rows) if (r != null) Destroy(r);
            m_rows.Clear();
            for (int i = 0; i < m_data.Count; i++)
            {
                var d = m_data[i];
                var e = Instantiate(m_rowPrefab, m_list); e.SetActive(true);
                ((RectTransform)e.transform).anchoredPosition = new Vector2(0f, -i * m_space);
                var ic = e.transform.Find("icon")?.GetComponent<Image>(); if (ic != null) { ic.sprite = d.Icon; ic.color = d.IconColor.a > 0 ? d.IconColor : Color.white; ic.preserveAspect = true; ic.rectTransform.localScale = Vector3.one * 0.55f; }
                var nm = e.transform.Find("name")?.GetComponent<TMP_Text>(); if (nm != null) { nm.text = d.Name + (string.IsNullOrEmpty(d.Info) ? "" : "  <color=#a89f8a><size=85%>" + Info(d.Info) + "</size></color>"); nm.color = d.Dim ? new Color(0.66f, 0.66f, 0.66f) : Color.white; }
                var du = e.transform.Find("Durability"); if (du != null) du.gameObject.SetActive(false);
                var ql = e.transform.Find("QualityLevel"); if (ql != null) ql.gameObject.SetActive(false);
                var sel = e.transform.Find("selected"); if (sel != null) sel.gameObject.SetActive(i == m_sel);
                var btn = e.GetComponent<Button>(); int k = i;
                if (btn != null) { btn.onClick = new Button.ButtonClickedEvent(); btn.onClick.AddListener(() => { m_sel = k; Refresh(); }); }
                m_rows.Add(e);
            }
            m_list.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(m_baseSize, m_data.Count * m_space));
        }

        private static string Info(string role) => role == "j" ? "Jarl" : role == "h" ? "Hersir" : role == "k" ? "Karl" : role == "n" ? "Newcomer" : role;
        private static string RoleName(char r) => r == 'j' ? "Jarl" : r == 'h' ? "Hersir" : r == 'k' ? "Karl" : r == 'n' ? "Newcomer" : "";
        private static int RoleRank(char r) => r == 'j' ? 0 : r == 'h' ? 1 : r == 'k' ? 2 : 3;
        private static string RoleHelp(char r) => r == 'j' ? "Leads the clan: invites, promotes, declares raids, sets the raid times." : r == 'h' ? "Can invite, kick karls and newcomers and declare raids." : r == 'k' ? "Builds on all clan plots, opens clan chests, fights in raids." : "New in the clan: can build on clan plots, but not tear anything down or open clan chests yet.";

        // Clan gruenden: Name, dann Tag (Valheims eigenes Texteingabe-Fenster)
        private class Ask : TextReceiver
        {
            public Action<string> Done; public string Text = "";
            public string GetText() => Text;
            public void SetText(string text) { Done?.Invoke(text); }
        }
        private void AskCreate()
        {
            if (TextInput.instance == null) return;
            TextInput.instance.RequestText(new Ask
            {
                Done = name =>
                {
                    name = (name ?? "").Trim(); if (name.Length < 3) { Player.m_localPlayer?.Message(MessageHud.MessageType.Center, "the clan name needs at least 3 characters"); return; }
                    TextInput.instance.RequestText(new Ask { Done = tag => { tag = (tag ?? "").Trim().ToUpperInvariant(); Cmd("!clan create " + name + " " + tag); } }, "Clan tag (3-4 letters)", 4);
                }
            }, "Clan name", 24);
        }

        // ------------------------------------------------------------------ Laufzeit
        private void Update()
        {
            if (!Visible) return;
            var p = Player.m_localPlayer;
            if (p == null || p.IsDead() || (TextInput.instance == null || !TextInput.IsVisible()) && (Input.GetKeyDown(KeyCode.Escape) || ZInput.GetButtonDown("JoyButtonB"))) { Close(); return; }
            if (m_mode == Mode.Banner && (p.transform.position - m_bannerPos).sqrMagnitude > 12f * 12f) { Close(); return; }
        }
        private void LateUpdate()
        {
            if (!Visible) return;
            Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
        }

        // ------------------------------------------------------------------ Test (Director "clanui")
        public static string TestInfo() => "offen " + Visible + ", Modus " + (I != null ? I.m_mode.ToString() : "-") + ", Reiter " + (I != null ? I.m_tab : -1) + ", Zeilen " + (I != null ? I.m_data.Count : 0) + " [" + (I != null ? string.Join("; ", I.m_data.ConvertAll(x => x.Name).ToArray()) : "") + "], Auswahl " + (I != null ? I.m_sel : -1) + ", zeigt: " + LastShown + ", letzte Antwort: " + LastMsg.Replace("\n", " / ");
        public static void TestSelect(int i) { if (Visible) { I.m_sel = i; I.Refresh(); } }
        public static void TestTab(int t) { if (Visible) { I.m_tab = t; I.m_sel = -1; I.Refresh(); } }
        public static bool TestPress(string label)
        {
            if (!Visible) return false;
            for (int i = 0; i < 6; i++) if (I.m_btnLabel[i] != null && I.m_btnLabel[i].StartsWith(label, StringComparison.OrdinalIgnoreCase)) { I.OnButton(i); return true; }
            return false;
        }
        public static void TestCreate(string name, string tag) { Cmd("!clan create " + name + " " + tag); }
    }

    // ---------------------------------------------------------------------- Kriegsbanner
    public class RaidBanner : MonoBehaviour, Hoverable, Interactable
    {
        public string GetHoverName() => "Raid banner";
        public float GetHoverOffset() => 0f;
        public string GetHoverText()
        {
            return "Raid banner\n[<color=yellow><b>$KEY_Use</b></color>] Raid this plot";
        }
        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold || user != Player.m_localPlayer) return false;
            ClanUi.OpenBanner(transform.position);
            return true;
        }
        public bool UseItem(Humanoid user, ItemDrop.ItemData item) => false;
    }

    public static class ClanUiPatches
    {
        public const string BannerName = "vh_raidbanner";
        private static GameObject s_holder;
        public static int Registered;

        private static GameObject Holder()
        {
            if (s_holder == null) { s_holder = new GameObject("VastheimPrefabs"); s_holder.SetActive(false); UnityEngine.Object.DontDestroyOnLoad(s_holder); }
            return s_holder;
        }

        public const string OutpostName = "vh_outpost";
        public const float OutpostRadius = 12f;
        private static readonly string[] s_ours = { BannerName, OutpostName };

        // Eigene Bauteile = Kopien von Valheims Teilen (gleiches Aussehen, gleicher Bauplan):
        //  vh_raidbanner = Banner + Kriegsbanner-Verhalten, vh_outpost = Ward mit 12 m ("Outpost stone")
        [HarmonyPatch(typeof(ZNetScene), "Awake"), HarmonyPostfix]
        private static void Scene(ZNetScene __instance)
        {
            Register(__instance, "piece_banner01", BannerName, go =>
            {
                var pc = go.GetComponent<Piece>();
                if (pc != null) { pc.m_name = "Raid banner"; pc.m_description = "Put it up inside a clan's plot to declare a raid on it."; }
                if (go.GetComponent<RaidBanner>() == null) go.AddComponent<RaidBanner>();
            });
            Register(__instance, "guard_stone", OutpostName, go =>
            {
                var pc = go.GetComponent<Piece>();
                if (pc != null) { pc.m_name = "Outpost stone"; pc.m_description = "A small ward (" + OutpostRadius.ToString("0") + " m) for your portals, mines and camps out in the world. Doesn't count as your plot. Connect a portal in it to your clan's plot and it belongs to the clan."; }
                var pa = go.GetComponent<PrivateArea>(); if (pa != null) { pa.m_radius = OutpostRadius; pa.m_name = "Outpost stone"; }
            });
        }
        private static void Register(ZNetScene scene, string from, string name, Action<GameObject> setup)
        {
            try
            {
                int h = name.GetStableHashCode();
                var named = (Dictionary<int, GameObject>)AccessTools.Field(typeof(ZNetScene), "m_namedPrefabs").GetValue(scene);
                if (named.ContainsKey(h)) return;
                var src = scene.GetPrefab(from); if (src == null) { CrowdPlugin.Log.LogWarning("Vastheim-Bauteil " + name + ": Vorlage " + from + " fehlt"); return; }
                var go = UnityEngine.Object.Instantiate(src, Holder().transform, false); go.name = name;
                setup(go);
                scene.m_prefabs.Add(go); named[h] = go; Registered++;
                CrowdPlugin.Log.LogInfo("Vastheim-Bauteil bereit: " + name);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Bauteil " + name + ": " + e.Message); }
        }

        // ins Hammer-Menue
        [HarmonyPatch(typeof(Player), "OnSpawned"), HarmonyPostfix]
        private static void Spawned() { ApplyPieces(); }
        // Kriegsbanner und Aussenposten-Stein nur im Hammer, wenn der Server Clans an hat (Inseltest: nicht)
        public static void ApplyPieces()
        {
            try
            {
                var scene = ZNetScene.instance; var db = ObjectDB.instance; if (scene == null || db == null) return;
                var hammer = db.GetItemPrefab("Hammer"); var tbl = hammer != null ? hammer.GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces : null;
                if (tbl == null) return;
                bool want = EventCfg.ClansOn;
                foreach (var n in s_ours)
                {
                    var go = scene.GetPrefab(n); if (go == null) continue;
                    bool has = tbl.m_pieces.Contains(go);
                    if (want && !has) { tbl.m_pieces.Add(go); CrowdPlugin.Log.LogInfo("Vastheim-Bauteil im Hammer-Menue: " + n); }
                    else if (!want && has) { tbl.m_pieces.Remove(go); CrowdPlugin.Log.LogInfo("Vastheim-Bauteil aus dem Hammer-Menue: " + n + " (Clans aus)"); }
                }
                try { if (Player.m_localPlayer != null) AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList").Invoke(Player.m_localPlayer, null); } catch { }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Vastheim-Bauteile (Hammer): " + e.Message); }
        }

        // in fremden Plots aufstellen erlauben (genau dafuer ist es da)
        private static bool s_placingBanner;
        private static readonly AccessTools.FieldRef<Player, GameObject> f_ghost = AccessTools.FieldRefAccess<Player, GameObject>("m_placementGhost");
        [HarmonyPatch(typeof(Player), "UpdatePlacementGhost"), HarmonyPrefix]
        private static void GhostPre(Player __instance)
        {
            try { var g = f_ghost(__instance); s_placingBanner = g != null && g.name.StartsWith(BannerName); } catch { s_placingBanner = false; }
        }
        [HarmonyPatch(typeof(Player), "UpdatePlacementGhost"), HarmonyPostfix]
        private static void GhostPost() { s_placingBanner = false; }
        [HarmonyPatch(typeof(PrivateArea), "CheckAccess"), HarmonyPrefix]
        private static bool Access(ref bool __result)
        {
            if (!s_placingBanner) return true;
            __result = true; return false;
        }

        // Ward: Umschalt+E -> Clan-Menue
        [HarmonyPatch(typeof(PrivateArea), "Interact"), HarmonyPrefix]
        private static bool WardInteract(Humanoid human, bool hold, bool alt, ref bool __result)
        {
            if (!alt || hold || human != Player.m_localPlayer || EventNet.Rpc == null || !EventCfg.ClansOn) return true;
            ClanUi.OpenClan(); __result = true; return false;
        }
        private static readonly int s_odin = "vh_odin".GetStableHashCode(), s_odinG = "vh_odin_g".GetStableHashCode();
        private static string Left(long s) => s >= 86400 ? (s / 86400) + " d " + (s % 86400 / 3600) + " h" : (s / 3600) + " h " + (s % 3600 / 60) + " min";
        [HarmonyPatch(typeof(PrivateArea), "GetHoverText"), HarmonyPostfix]
        private static void WardHover(PrivateArea __instance, ref string __result)
        {
            if (string.IsNullOrEmpty(__result) || EventNet.Rpc == null || !EventCfg.ClansOn) return;
            try
            {
                var nv = __instance.GetComponent<ZNetView>(); var zd = nv != null ? nv.GetZDO() : null;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                long until = zd != null ? zd.GetLong(s_odin, 0L) : 0L, grace = zd != null ? zd.GetLong(s_odinG, 0L) : 0L;
                if (until > now) __result += "\n<color=#f2c64d>Under Odin's protection - " + Left(until - now) + "</color>";
                else if (grace > now) __result += "\n<color=#d9a441>Odin's favour fades - protection ends in " + Left(grace - now) + "</color>";
            }
            catch { }
            __result += "\n[<color=yellow><b>$KEY_AltPlace + $KEY_Use</b></color>] Clan";
        }

        // Menue offen: Spieler und Kamera reagieren nicht (wie beim Haendler)
        [HarmonyPatch(typeof(StoreGui), "IsVisible"), HarmonyPostfix]
        private static void Store(ref bool __result) { if (ClanUi.Visible) __result = true; }
    }
}

namespace RustyCrowd
{
    // 12.12.: Clan-Tag am Namensschild ([TAG] Name, eigener Clan gruen) und eigene/Clan-Plots als Haus-Symbol auf der Karte
    public static class ClanMap
    {
        private static readonly Dictionary<long, KeyValuePair<string, int>> s_tags = new Dictionary<long, KeyValuePair<string, int>>();
        private static readonly List<Minimap.PinData> s_pins = new List<Minimap.PinData>();
        private static readonly List<KeyValuePair<Vector3, string>> s_pending = new List<KeyValuePair<Vector3, string>>();
        private static bool s_dirty;
        public static int Tags => s_tags.Count; public static int Pins => s_pins.Count;

        public static void OnTags(ZPackage pkg)
        {
            try
            {
                int n = pkg.ReadInt(); var inner = pkg.ReadPackage();
                s_tags.Clear();
                for (int i = 0; i < n; i++) { long pid = inner.ReadLong(); string tag = inner.ReadString(); int id = inner.ReadInt(); s_tags[pid] = new KeyValuePair<string, int>(tag, id); }
                CrowdPlugin.Log.LogInfo("Clan-Tags: " + n + " Spieler");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Clan-Tags: " + e.Message); }
        }
        public static string TagOf(long pid, out bool mine)
        {
            mine = false;
            if (pid == 0L || !s_tags.TryGetValue(pid, out var t)) return null;
            long me = Player.m_localPlayer != null ? Player.m_localPlayer.GetPlayerID() : 0L;
            mine = me != 0L && s_tags.TryGetValue(me, out var mt) && mt.Value == t.Value;
            return t.Key;
        }

        public static void OnPlots(ZPackage pkg)
        {
            try
            {
                int n = pkg.ReadInt(); var inner = pkg.ReadPackage();
                s_pending.Clear();
                for (int i = 0; i < n; i++) { var pos = inner.ReadVector3(); s_pending.Add(new KeyValuePair<Vector3, string>(pos, inner.ReadString())); }
                s_dirty = true; Apply();
                CrowdPlugin.Log.LogInfo("Clan-Karte: " + n + " Plots");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Clan-Karte: " + e.Message); }
        }
        public static void Apply()
        {
            if (!s_dirty || Minimap.instance == null) return;
            s_dirty = false;
            try { foreach (var p in s_pins) Minimap.instance.RemovePin(p); } catch { }
            s_pins.Clear();
            foreach (var kv in s_pending) s_pins.Add(Minimap.instance.AddPin(kv.Key, kv.Value.IndexOf("outpost", StringComparison.OrdinalIgnoreCase) >= 0 ? Minimap.PinType.Icon2 : Minimap.PinType.Icon1, kv.Value, false, false, 0L));
        }
        public static string TestInfo()
        {
            var sb = new System.Text.StringBuilder("Tags " + s_tags.Count + ", Plots auf der Karte " + s_pins.Count + (s_pins.Count > 0 ? " (" + s_pins[0].m_name + ")" : ""));
            foreach (var p in Player.GetAllPlayers()) if (p != null) sb.Append(", ").Append(p.GetHoverName());
            return sb.ToString();
        }

        [HarmonyPatch(typeof(Player), "GetHoverName"), HarmonyPostfix]
        private static void Name(Player __instance, ref string __result)
        {
            try
            {
                if (s_tags.Count == 0 || string.IsNullOrEmpty(__result)) return;
                string tag = TagOf(__instance.GetPlayerID(), out bool mine); if (tag == null) return;
                __result = (mine ? "<color=#76d678>[" : "<color=#e8c070>[") + tag + "]</color> " + __result;
            }
            catch { }
        }
        [HarmonyPatch(typeof(Minimap), "Update"), HarmonyPostfix]
        private static void MapLate() { if (s_dirty) Apply(); }
    }
}
