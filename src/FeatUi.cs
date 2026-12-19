using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RustyCrowd
{
    // 16.12. Kill-Feed (rechts), Ansager-Einblendungen (First Blood, Serien, Kopfgeld), eigene Punkte, Kopfgeld-Lichtsaeule.
    // Daten vom Server: "RustyFeat" (siehe Feats.cs auf dem Server).
    public class FeatUi : MonoBehaviour
    {
        public static FeatUi I;
        private static GameObject s_root;
        public static int Feeds, Calls, Points;
        public static string LastCall = "", LastFeed = "";
        public static long BountyUid; public static string BountyName = ""; public static int BountyStreak; public static Vector3 BountyPos; public static bool BountyPosKnown;
        private static CultureInfo CI => CultureInfo.InvariantCulture;

        public static void Ensure()
        {
            if (s_root != null) return;
            try
            {
                s_root = VastUI.Canvas("VastheimFeats", 55);
                DontDestroyOnLoad(s_root);
                I = s_root.AddComponent<FeatUi>();
                I.Build();
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Kill-Feed: " + e); }
        }

        // ------------------------------------------------------------------------------------ vom Server
        public static void OnFeat(string s)
        {
            Ensure(); if (I == null || string.IsNullOrEmpty(s)) return;
            var f = s.Split('|');
            try
            {
                switch (f[0])
                {
                    case "k": Feeds++; LastFeed = s; I.AddKill(f[1], f[2], f[3], f[4], Int(f, 5), Int(f, 6), Long(f, 7), Long(f, 8)); break;
                    case "d": Feeds++; LastFeed = s; I.AddDeath(f[1], f[2], f.Length > 3 ? f[3] : "", Long(f, 4)); break;
                    case "c": Calls++; LastCall = f[1]; I.Call(f[1], f.Length > 2 ? f[2] : "", f.Length > 3 ? f[3] : "", f.Length > 4 && f[4] == "big"); break;
                    case "b": I.SetBounty(Long(f, 1), f.Length > 2 ? f[2] : "", Int(f, 3), f.Length > 5 ? new Vector3(Flt(f, 4), 0f, Flt(f, 5)) : (Vector3?)null); break;
                    case "p": Points++; I.AddPoints(Int(f, 1), f.Length > 2 ? f[2] : ""); break;
                    case "h": I.ShowBoard(f); break;
                    default: ShowFx.Handle(f); break;
                }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Kill-Feed: " + e.Message + " (" + s + ")"); }
        }
        public static void Disconnected() { if (I != null) { I.SetBounty(0L, "", 0, null); I.ClearAll(); } try { ShowFx.Clear(); } catch { } }
        static int Int(string[] f, int i) => f.Length > i && int.TryParse(f[i], NumberStyles.Integer, CI, out int v) ? v : 0;
        static long Long(string[] f, int i) => f.Length > i && long.TryParse(f[i], NumberStyles.Integer, CI, out long v) ? v : 0L;
        static float Flt(string[] f, int i) => f.Length > i && float.TryParse(f[i], NumberStyles.Float, CI, out float v) ? v : 0f;
        static string L(string s) { try { return Localization.instance != null && s.IndexOf('$') >= 0 ? Localization.instance.Localize(s) : s; } catch { return s; } }
        static long MyUid => ZDOMan.GetSessionID();

        // ------------------------------------------------------------------------------------ Aufbau
        private RectTransform m_feed, m_call, m_pts, m_bounty;
        private CanvasGroup m_callCg, m_bountyCg;
        private TextMeshProUGUI m_callTitle, m_callSub, m_bountyText;
        private Image m_callGlow, m_callLine;
        private static readonly Color Red = new Color32(235, 92, 70, 255);
        private static readonly Color Ink = new Color32(18, 16, 14, 230);

        private void Build()
        {
            var root = s_root.transform;
            m_feed = VastUI.Rect(root, "Feed", new Vector2(1, 1), new Vector2(1, 1), new Vector2(-22, -292), new Vector2(620, 300));
            // Ansage (oben Mitte)
            m_call = VastUI.Rect(root, "Call", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 250), new Vector2(1400, 170));
            m_callCg = m_call.gameObject.AddComponent<CanvasGroup>(); m_callCg.alpha = 0f;
            var g = VastUI.Rect(m_call, "Glow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 0), new Vector2(1300, 300));
            m_callGlow = VastUI.Img(g, VastUI.Glow, new Color(0, 0, 0, 0.8f), false);
            m_callTitle = VastUI.Label(m_call, "Title", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 26), new Vector2(1400, 100), "", 76, VastUI.Gold, true);
            m_callTitle.enableWordWrapping = false; VastUI.Outline(m_callTitle, 0.16f, new Color(0.08f, 0.05f, 0.02f, 0.95f));
            m_callTitle.enableVertexGradient = true;
            m_callTitle.colorGradient = new VertexGradient(new Color32(255, 240, 196, 255), new Color32(255, 240, 196, 255), new Color32(222, 160, 70, 255), new Color32(222, 160, 70, 255));
            var ln = VastUI.Rect(m_call, "Line", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -24), new Vector2(360, 3));
            m_callLine = VastUI.Img(ln, VastUI.Bar, Color.white);
            m_callSub = VastUI.Label(m_call, "Sub", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -54), new Vector2(1300, 40), "", 27, new Color(0.96f, 0.93f, 0.87f), false);
            VastUI.Outline(m_callSub, 0.28f, new Color(0, 0, 0, 0.95f));
            // eigene Punkte (unter dem Fadenkreuz)
            m_pts = VastUI.Rect(root, "Points", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -110), new Vector2(600, 200));
            // Kopfgeld-Leiste (oben Mitte)
            m_bounty = VastUI.Rect(root, "Bounty", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -96), new Vector2(560, 40));
            m_bountyCg = m_bounty.gameObject.AddComponent<CanvasGroup>(); m_bountyCg.alpha = 0f;
            VastUI.Img(m_bounty, VastUI.PanelSel, new Color(1, 1, 1, 0.92f));
            m_bountyText = VastUI.Label(m_bounty, "T", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(540, 36), "", 20, VastUI.Gold, false);
            m_bountyText.enableWordWrapping = false;
        }

        // ------------------------------------------------------------------------------------ Feed
        private class Row { public RectTransform R; public CanvasGroup Cg; public float Born; public float Y; }
        private readonly List<Row> m_rows = new List<Row>();
        private const int MaxRows = 6; private const float RowH = 42f, RowLife = 7.5f;

        static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);
        static string Who(string name, string tag)
        {
            var c = RegieUi.ClanColor(tag);
            return "<color=#" + Hex(c) + ">" + (tag.Length > 0 ? "<size=15>[" + tag + "]</size> " : "") + Esc(name) + "</color>";
        }
        static string Esc(string s) => (s ?? "").Replace("<", "‹").Replace(">", "›");

        private void AddKill(string killer, string kTag, string victim, string vTag, int skill, int streak, long kUid, long vUid)
        {
            bool mine = kUid == MyUid, me = vUid == MyUid;
            var row = NewRow(mine ? VastUI.PanelSel : VastUI.Pill, me ? new Color(1f, 0.55f, 0.5f, 0.95f) : new Color(1, 1, 1, mine ? 0.95f : 0.82f));
            var k = Part(row.R, Who(killer, kTag) + (streak >= 3 ? " <size=14><color=#E8C474>x" + streak + "</color></size>" : ""));
            var icon = SkillIcon(skill);
            Image ic = null;
            if (icon != null) { var ir = VastUI.Rect(row.R, "Icon", new Vector2(1, 0.5f), new Vector2(1, 0.5f), Vector2.zero, new Vector2(27, 27)); ic = VastUI.Img(ir, icon, new Color(0.95f, 0.9f, 0.8f), false); ic.preserveAspect = true; }
            var arrow = ic == null ? Part(row.R, "<color=#A69E8E>›</color>") : null;
            var v = Part(row.R, Who(victim, vTag));
            Lay(row, k, ic, arrow, v);
        }
        private void AddDeath(string victim, string vTag, string cause, long vUid)
        {
            bool me = vUid == MyUid;
            var row = NewRow(VastUI.Pill, me ? new Color(1f, 0.55f, 0.5f, 0.95f) : new Color(1, 1, 1, 0.7f));
            string c = cause.Length > 0 ? "<color=#A69E8E>slain by</color> " + Esc(L(cause)) : "<color=#A69E8E>fell</color>";
            var v = Part(row.R, Who(victim, vTag));
            var t = Part(row.R, c);
            Lay(row, v, null, null, t);
        }
        private Row NewRow(Sprite bg, Color c)
        {
            var r = VastUI.Rect(m_feed, "Row", new Vector2(1, 1), new Vector2(1, 1), new Vector2(40, 0), new Vector2(300, RowH - 4));
            VastUI.Img(r, bg, c);
            var row = new Row { R = r, Cg = r.gameObject.AddComponent<CanvasGroup>(), Born = Time.unscaledTime };
            row.Cg.alpha = 0f;
            m_rows.Insert(0, row);
            while (m_rows.Count > MaxRows) { var old = m_rows[m_rows.Count - 1]; m_rows.RemoveAt(m_rows.Count - 1); Destroy(old.R.gameObject); }
            for (int i = 0; i < m_rows.Count; i++) m_rows[i].Y = -i * RowH;
            row.R.anchoredPosition = new Vector2(40f, 0f);
            return row;
        }
        private TextMeshProUGUI Part(RectTransform parent, string text)
        {
            var t = VastUI.Label(parent, "T", new Vector2(1, 0.5f), new Vector2(1, 0.5f), Vector2.zero, new Vector2(400, 32), text, 21, Color.white, false, TextAlignmentOptions.Right);
            t.enableWordWrapping = false; t.overflowMode = TextOverflowModes.Overflow;
            return t;
        }
        private void Lay(Row row, TextMeshProUGUI left, Image icon, TextMeshProUGUI mid, TextMeshProUGUI right)
        {
            float pad = 16f, gap = 9f, x = -pad;
            float wr = right.GetPreferredValues().x; right.rectTransform.sizeDelta = new Vector2(wr + 2f, 30f); right.rectTransform.anchoredPosition = new Vector2(x, 0f); x -= wr + gap;
            if (icon != null) { icon.rectTransform.anchoredPosition = new Vector2(x, 0f); x -= 27f + gap; }
            if (mid != null) { float wm = mid.GetPreferredValues().x; mid.rectTransform.sizeDelta = new Vector2(wm + 2f, 30f); mid.rectTransform.anchoredPosition = new Vector2(x, 0f); x -= wm + gap; }
            float wl = left.GetPreferredValues().x; left.rectTransform.sizeDelta = new Vector2(wl + 2f, 30f); left.rectTransform.anchoredPosition = new Vector2(x, 0f); x -= wl + pad;
            row.R.sizeDelta = new Vector2(Mathf.Min(-x, 620f), RowH - 4f);
        }
        private static Dictionary<int, Sprite> s_icons;
        private static Sprite SkillIcon(int skill)
        {
            if (skill <= 0) return null;
            if (s_icons == null)
            {
                s_icons = new Dictionary<int, Sprite>();
                try
                {
                    var sk = Player.m_localPlayer != null ? Player.m_localPlayer.GetSkills() : null;
                    if (sk != null) foreach (var d in sk.m_skills) if (d != null && d.m_icon != null) s_icons[(int)d.m_skill] = d.m_icon;
                }
                catch { }
                if (s_icons.Count == 0) { s_icons = null; return null; }
            }
            return s_icons.TryGetValue(skill, out var s) ? s : null;
        }
        private void ClearAll() { foreach (var r in m_rows) if (r.R != null) Destroy(r.R.gameObject); m_rows.Clear(); m_queue.Clear(); m_callUntil = 0f; m_callCg.alpha = 0f; }

        // ------------------------------------------------------------------------------------ Ansagen
        private struct Callout { public string Title, Sub, Voice; public bool Big; }
        private readonly Queue<Callout> m_queue = new Queue<Callout>();
        private float m_callStart = -99f, m_callUntil, m_callLen;
        private bool m_callBig;
        private void Call(string title, string sub, string voice, bool big)
        {
            if (m_queue.Count > 3) return;      // Flut: lieber auslassen als ewig hinterherhinken
            m_queue.Enqueue(new Callout { Title = L(title), Sub = L(sub), Voice = voice, Big = big });
        }
        private void NextCall()
        {
            var c = m_queue.Dequeue();
            m_callTitle.text = Esc(c.Title); m_callSub.text = Esc(c.Sub);
            m_callBig = c.Big;
            m_callTitle.fontSize = c.Big ? 80f : 54f;
            m_callSub.fontSize = c.Big ? 27f : 23f;
            m_callStart = Time.unscaledTime;
            m_callLen = c.Big ? 3.4f : 2.2f;
            m_callUntil = m_callStart + m_callLen;
            bool voiced = !string.IsNullOrEmpty(c.Voice) && EventMedia.PlayCallout("c_" + c.Voice);
            if (!voiced) Announcer.PlayChime(c.Big ? 0.5f : 0.35f);
            CrowdPlugin.Log.LogInfo("Ansage: " + c.Title + " - " + c.Sub + (voiced ? " (Stimme " + c.Voice + ")" : ""));
        }

        // ------------------------------------------------------------------------------------ Punkte
        private class Pop { public RectTransform R; public CanvasGroup Cg; public float Born; }
        private readonly List<Pop> m_pops = new List<Pop>();
        public static int Total;
        private void AddPoints(int pts, string why)
        {
            Total += pts;
            var r = VastUI.Rect(m_pts, "Pop", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(600, 40));
            var t = VastUI.Txt(r, "<color=#F6D27C>+" + pts + "</color>  <size=18><color=#E9E3D6>" + Esc(L(why)) + "</color></size>", 30, Color.white, true);
            t.enableWordWrapping = false; VastUI.Outline(t, 0.22f, new Color(0, 0, 0, 0.9f));
            var p = new Pop { R = r, Cg = r.gameObject.AddComponent<CanvasGroup>(), Born = Time.unscaledTime };
            m_pops.Add(p);
            try { VastSound.Click(); } catch { }
        }

        // ------------------------------------------------------------------------------------ Kopfgeld
        private void SetBounty(long uid, string name, int streak, Vector3? pos)
        {
            bool changed = uid != BountyUid;
            BountyUid = uid; BountyName = name; BountyStreak = streak;
            if (pos.HasValue) { BountyPos = pos.Value; BountyPosKnown = true; }
            if (changed) { BountyPosKnown = pos.HasValue; BountyMark.Retarget(); }
            if (uid == 0L) BountyMark.Clear();
        }

        // ------------------------------------------------------------------------------------ jedes Bild
        private void Update()
        {
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            bool hide = (Cinema.Active && Cinema.CleanFeed) || CrowdDirector.Clean;
            bool hudHidden = false; try { hudHidden = Hud.instance != null && Hud.IsUserHidden(); } catch { }
            float vis = hide || (hudHidden && !Cinema.Active) ? 0f : 1f;
            // Feed
            for (int i = m_rows.Count - 1; i >= 0; i--)
            {
                var r = m_rows[i]; if (r.R == null) { m_rows.RemoveAt(i); continue; }
                float age = now - r.Born;
                if (age > RowLife) { Destroy(r.R.gameObject); m_rows.RemoveAt(i); continue; }
                float a = Mathf.Clamp01(age / 0.18f) * Mathf.Clamp01((RowLife - age) / 0.6f);
                r.Cg.alpha = a * vis;
                var p = r.R.anchoredPosition;
                p.x = Mathf.Lerp(p.x, 0f, 1f - Mathf.Exp(-dt * 16f));
                p.y = Mathf.Lerp(p.y, r.Y, 1f - Mathf.Exp(-dt * 12f));
                r.R.anchoredPosition = p;
            }
            // Ansage
            if (now >= m_callUntil && m_queue.Count > 0) NextCall();
            float ct = now - m_callStart;
            if (ct >= 0f && ct < m_callLen + 0.6f)
            {
                float a = Mathf.Clamp01(ct / 0.12f) * Mathf.Clamp01((m_callLen - ct) / 0.45f + 1f) * (ct > m_callLen ? Mathf.Clamp01(1f - (ct - m_callLen) / 0.45f) : 1f);
                m_callCg.alpha = a * vis;
                float punch = ct < 0.22f ? Mathf.Lerp(m_callBig ? 1.45f : 1.25f, 1f, EaseOut(ct / 0.22f)) : 1f + 0.015f * (ct - 0.22f);
                m_callTitle.rectTransform.localScale = Vector3.one * punch;
                m_callLine.rectTransform.sizeDelta = new Vector2(Mathf.Lerp(40f, m_callBig ? 420f : 260f, EaseOut(Mathf.Clamp01(ct / 0.5f))), 3f);
                m_callGlow.color = new Color(0, 0, 0, 0.8f);
            }
            else m_callCg.alpha = 0f;
            // Punkte
            for (int i = m_pops.Count - 1; i >= 0; i--)
            {
                var p = m_pops[i]; float age = now - p.Born;
                if (age > 2.2f) { Destroy(p.R.gameObject); m_pops.RemoveAt(i); continue; }
                p.R.anchoredPosition = new Vector2(0f, 20f + age * 34f + (m_pops.Count - 1 - i) * 34f);
                p.Cg.alpha = Mathf.Clamp01(age / 0.1f) * Mathf.Clamp01((2.2f - age) / 0.6f) * vis;
                p.R.localScale = Vector3.one * (age < 0.15f ? Mathf.Lerp(1.4f, 1f, age / 0.15f) : 1f);
            }
            // Kopfgeld-Leiste
            bool b = BountyUid != 0L;
            m_bountyCg.alpha = Mathf.MoveTowards(m_bountyCg.alpha, b ? vis : 0f, dt * 3f);
            if (b)
            {
                if (BountyUid == MyUid) m_bountyText.text = "<color=#FF7A5C>THERE IS A BOUNTY ON YOUR HEAD</color>  <size=16><color=#C8C0AE>" + BountyStreak + " in a row - everyone sees your light</color></size>";
                else
                {
                    string dist = "";
                    var me = Player.m_localPlayer;
                    if (me != null && BountyMark.Where(out Vector3 bp)) { float d = Vector2.Distance(new Vector2(me.transform.position.x, me.transform.position.z), new Vector2(bp.x, bp.z)); dist = "  <size=16><color=#C8C0AE>" + (d < 1000f ? d.ToString("0") + " m" : (d / 1000f).ToString("0.0", CI) + " km") + "</color></size>"; }
                    m_bountyText.text = "BOUNTY  <color=#FFFFFF>" + Esc(BountyName) + "</color>  <size=16><color=#C8C0AE>" + BountyStreak + " in a row</color></size>" + dist;
                }
                m_bountyText.ForceMeshUpdate();
                m_bounty.sizeDelta = new Vector2(Mathf.Max(300f, m_bountyText.GetPreferredValues().x + 44f), 40f);
            }
            BountyMark.Tick();
            try { ShowFx.Tick(vis > 0f); } catch (Exception e) { if (s_fxErr++ < 3) CrowdPlugin.Log.LogWarning("Wegweiser: " + e.Message); }
            UpdateBoard(now, vis);
        }
        private static int s_fxErr;
        // ------------------------------------------------------------------------------------ Bestenliste (Hall of Fame)
        // h|sekunden|Titel|Unterzeile|Zeilen ('\n' getrennt, Felder '\t': Platz, Name, Tag, Punkte, Nebeninfo)
        private RectTransform m_board; private CanvasGroup m_boardCg; private TextMeshProUGUI m_boardTitle, m_boardSub;
        private readonly List<RectTransform> m_boardRows = new List<RectTransform>();
        private float m_boardStart = -99f, m_boardUntil;
        public static string LastBoard = "";
        private void ShowBoard(string[] f)
        {
            if (f.Length < 5) return;
            float secs = Mathf.Clamp(float.TryParse(f[1], NumberStyles.Float, CI, out float s) ? s : 20f, 5f, 120f);
            if (m_board == null)
            {
                m_board = VastUI.Rect(s_root.transform, "Board", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 20), new Vector2(920, 660));
                m_boardCg = m_board.gameObject.AddComponent<CanvasGroup>();
                var sh = VastUI.Rect(m_board, "Shade", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1500, 1100));
                VastUI.Img(sh, VastUI.Glow, new Color(0, 0, 0, 0.75f), false);
                VastUI.Img(m_board, VastUI.Panel, Color.white);
                var gl = VastUI.Rect(m_board, "Glow", new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), new Vector2(0, -10), new Vector2(900, 200));
                VastUI.Img(gl, VastUI.Glow, new Color(0.9f, 0.65f, 0.25f, 0.22f), false);
                m_boardTitle = VastUI.Label(m_board, "Title", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -22), new Vector2(880, 70), "", 58, VastUI.Gold, true);
                m_boardTitle.enableWordWrapping = false; VastUI.Outline(m_boardTitle, 0.12f, new Color(0, 0, 0, 0.8f));
                m_boardTitle.enableVertexGradient = true;
                m_boardTitle.colorGradient = new VertexGradient(new Color32(255, 240, 196, 255), new Color32(255, 240, 196, 255), new Color32(222, 160, 70, 255), new Color32(222, 160, 70, 255));
                m_boardSub = VastUI.Label(m_board, "Sub", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -92), new Vector2(860, 30), "", 20, VastUI.Muted, false);
                m_boardSub.characterSpacing = 6f;
            }
            foreach (var r in m_boardRows) Destroy(r.gameObject); m_boardRows.Clear();
            m_boardTitle.text = Esc(L(f[2])).ToUpperInvariant(); m_boardSub.text = Esc(L(f[3])).ToUpperInvariant();
            var rows = f[4].Split('\n');
            int n = Math.Min(10, rows.Length);
            for (int i = 0; i < n; i++)
            {
                var c = rows[i].Split('\t'); if (c.Length < 4) continue;
                int rank = int.TryParse(c[0], out int rk) ? rk : i + 1;
                var r = VastUI.Rect(m_board, "Row" + i, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -136 - i * 50), new Vector2(840, 46));
                VastUI.Img(r, rank == 1 ? VastUI.PanelSel : VastUI.Pill, new Color(1, 1, 1, rank == 1 ? 1f : 0.7f));
                Color medal = rank == 1 ? new Color32(255, 214, 110, 255) : rank == 2 ? new Color32(214, 222, 232, 255) : rank == 3 ? new Color32(214, 150, 92, 255) : new Color32(166, 158, 142, 255);
                var t0 = VastUI.Label(r, "Rank", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(14, 0), new Vector2(60, 44), rank.ToString(), rank <= 3 ? 30 : 24, medal, true);
                var t1 = VastUI.Label(r, "Name", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(84, 0), new Vector2(470, 44), Who(c[1], c[2]), rank == 1 ? 26 : 22, Color.white, rank == 1, TextAlignmentOptions.Left);
                t1.enableWordWrapping = false; t1.overflowMode = TextOverflowModes.Ellipsis;
                VastUI.Label(r, "Info", new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(-150, 0), new Vector2(220, 44), c.Length > 4 ? "<color=#A69E8E>" + Esc(c[4]) + "</color>" : "", 16, Color.white, false, TextAlignmentOptions.Right);
                VastUI.Label(r, "Pts", new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(-16, 0), new Vector2(130, 44), c[3] + " <size=14>PTS</size>", rank == 1 ? 28 : 24, rank == 1 ? VastUI.Gold : Color.white, true, TextAlignmentOptions.Right);
                r.gameObject.AddComponent<CanvasGroup>().alpha = 0f;
                m_boardRows.Add(r);
            }
            m_board.sizeDelta = new Vector2(920, 160 + n * 50);
            m_boardStart = Time.unscaledTime; m_boardUntil = m_boardStart + secs;
            LastBoard = f[2] + " (" + n + ")";
            Announcer.PlayChime(0.5f);
            CrowdPlugin.Log.LogInfo("Bestenliste: " + f[2] + " - " + n + " Zeilen");
        }
        private void UpdateBoard(float now, float vis)
        {
            if (m_board == null) return;
            float t = now - m_boardStart;
            bool on = t >= 0f && now < m_boardUntil;
            m_board.gameObject.SetActive(on || m_boardCg.alpha > 0.01f);
            m_boardCg.alpha = Mathf.MoveTowards(m_boardCg.alpha, on ? vis : 0f, Time.unscaledDeltaTime * 2.5f);
            // Zeilen von unten nach oben aufdecken, Platz 1 zuletzt (mit Pause)
            int n = m_boardRows.Count;
            for (int i = 0; i < n; i++)
            {
                int order = n - 1 - i;
                float at = 0.8f + order * 0.45f + (i == 0 ? 0.9f : 0f);
                float u = Mathf.Clamp01((t - at) / 0.35f);
                var cg = m_boardRows[i].GetComponent<CanvasGroup>(); cg.alpha = u;
                float k = EaseOut(u);
                m_boardRows[i].anchoredPosition = new Vector2((1f - k) * 60f, -136 - i * 50);
                m_boardRows[i].localScale = Vector3.one * (i == 0 && u > 0f ? Mathf.Lerp(1.12f, 1f, k) : 1f);
                if (i == 0 && u > 0f && !m_boardFanfare) { m_boardFanfare = true; Announcer.PlayChime(0.7f); }
            }
            if (t < 0.5f) m_boardFanfare = false;
        }
        private bool m_boardFanfare;

        static float EaseOut(float x) { x = Mathf.Clamp01(x); return 1f - (1f - x) * (1f - x) * (1f - x); }
    }

    // ---------------------------------------------------------------------------------------- Lichtsaeule + Krone ueber dem Kopfgeld
    public static class BountyMark
    {
        private static GameObject s_go; private static LineRenderer s_beam; private static Transform s_crown; private static Light s_light;
        private static Player s_target; private static float s_findAt;
        private static Material s_mat;
        public static void Clear() { if (s_go != null) s_go.SetActive(false); s_target = null; }
        public static void Retarget() { s_target = null; s_findAt = 0f; }
        public static bool Where(out Vector3 pos)
        {
            if (s_target != null) { pos = s_target.transform.position; return true; }
            pos = FeatUi.BountyPos; return FeatUi.BountyPosKnown;
        }
        private static void Make()
        {
            s_go = new GameObject("VastheimBounty"); UnityEngine.Object.DontDestroyOnLoad(s_go);
            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Legacy Shaders/Particles/Additive");
            s_mat = new Material(sh);
            var bg = new GameObject("Beam"); bg.transform.SetParent(s_go.transform, false);
            s_beam = bg.AddComponent<LineRenderer>();
            s_beam.material = s_mat; s_beam.positionCount = 2; s_beam.useWorldSpace = true;
            s_beam.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; s_beam.receiveShadows = false;
            var grad = new Gradient();
            grad.SetKeys(new[] { new GradientColorKey(new Color(1f, 0.86f, 0.45f), 0f), new GradientColorKey(new Color(1f, 0.75f, 0.3f), 1f) },
                         new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0.55f, 0.25f), new GradientAlphaKey(0f, 1f) });
            s_beam.colorGradient = grad;
            var cg = new GameObject("Crown"); cg.transform.SetParent(s_go.transform, false);
            var sr = cg.AddComponent<SpriteRenderer>(); sr.sprite = CrownSprite(); sr.material = s_mat; sr.color = new Color(1f, 0.86f, 0.42f, 1f);
            s_crown = cg.transform;
            var lg = new GameObject("Light"); lg.transform.SetParent(cg.transform, false);
            s_light = lg.AddComponent<Light>(); s_light.type = LightType.Point; s_light.color = new Color(1f, 0.8f, 0.4f); s_light.range = 9f; s_light.intensity = 2.2f; s_light.shadows = LightShadows.None;
        }
        public static void Tick()
        {
            if (FeatUi.BountyUid == 0L || ZNet.instance == null) { if (s_go != null && s_go.activeSelf) s_go.SetActive(false); return; }
            if (s_go == null) Make();
            if (s_target == null && Time.unscaledTime >= s_findAt)
            {
                s_findAt = Time.unscaledTime + 0.5f;
                foreach (var p in Player.GetAllPlayers())
                {
                    var nv = p != null ? p.GetComponent<ZNetView>() : null;
                    if (nv != null && nv.IsValid() && nv.GetZDO().GetOwner() == FeatUi.BountyUid) { s_target = p; break; }
                }
            }
            if (s_target != null && (s_target.IsDead() || !s_target.gameObject.activeInHierarchy)) s_target = null;
            if (!Where(out Vector3 pos)) { s_go.SetActive(false); return; }
            var cam = GameCamera.instance != null ? GameCamera.instance.transform : (Camera.main != null ? Camera.main.transform : null);
            if (cam == null) { s_go.SetActive(false); return; }
            bool self = FeatUi.BountyUid == ZDOMan.GetSessionID();
            s_go.SetActive(true);
            float y0;
            if (s_target != null) y0 = s_target.transform.position.y;
            else { y0 = 30f; try { if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(pos, out float gh)) y0 = gh; } catch { } }
            Vector3 foot = new Vector3(pos.x, y0, pos.z);
            float dist = Vector3.Distance(cam.position, foot);
            // Saeule: von weitem sichtbar, nah duenn und blass (stoert den Kampf nicht)
            float w = Mathf.Max(0.6f, dist * 0.0045f);
            float near = Mathf.Clamp01((dist - 12f) / 40f);
            s_beam.enabled = !self || dist > 25f;
            s_beam.startWidth = w; s_beam.endWidth = w * 0.6f;
            s_beam.SetPosition(0, foot + Vector3.up * 2.6f);
            s_beam.SetPosition(1, foot + Vector3.up * (260f + dist * 0.15f));
            var gc = s_beam.colorGradient;
            float pulse = 0.85f + 0.15f * Mathf.Sin(Time.time * 2.4f);
            s_beam.startColor = new Color(1f, 0.86f, 0.45f, (0.25f + 0.6f * near) * pulse); s_beam.endColor = new Color(1f, 0.75f, 0.3f, 0f);
            // Krone: nur, wenn die Figur da ist
            bool crown = s_target != null && !self;
            s_crown.gameObject.SetActive(crown || (self && s_target != null));
            if (s_target != null)
            {
                s_crown.position = s_target.transform.position + Vector3.up * (2.45f + 0.08f * Mathf.Sin(Time.time * 3f));
                s_crown.rotation = Quaternion.LookRotation(s_crown.position - cam.position);
                s_crown.localScale = Vector3.one * Mathf.Clamp(dist * 0.035f, 0.5f, 3.5f);
                s_light.enabled = dist < 60f;
            }
        }
        private static Sprite s_crownSprite;
        internal static Sprite CrownSprite()
        {
            if (s_crownSprite != null) return s_crownSprite;
            int W = 128, H = 96; var t = new Texture2D(W, H, TextureFormat.RGBA32, false); var px = new Color[W * H];
            // einfache Krone: Band + drei Zacken mit Kugeln, weicher Rand
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float u = x / (float)W, v = y / (float)H, a = 0f;
                    if (v > 0.12f && v < 0.36f && u > 0.12f && u < 0.88f) a = 1f;                       // Band
                    float[] cx = { 0.18f, 0.5f, 0.82f }; float[] ch = { 0.7f, 0.82f, 0.7f };
                    for (int k = 0; k < 3; k++)
                    {
                        float half = 0.16f * (1f - (v - 0.3f) / (ch[k] - 0.3f));
                        if (v >= 0.3f && v <= ch[k] && Mathf.Abs(u - cx[k]) < half) a = 1f;              // Zacke
                        float d = Vector2.Distance(new Vector2(u * 1.33f, v), new Vector2(cx[k] * 1.33f, ch[k] + 0.06f));
                        if (d < 0.075f) a = 1f;                                                           // Kugel
                    }
                    if (v > 0.33f && v < 0.36f && u > 0.12f && u < 0.88f) a = 0.55f;                     // Kerbe
                    px[y * W + x] = new Color(1f, 1f, 1f, a);
                }
            // Kanten weich
            var soft = new Color[W * H];
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { float s = 0f; int n = 0; for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) { int xx = Mathf.Clamp(x + dx, 0, W - 1), yy = Mathf.Clamp(y + dy, 0, H - 1); s += px[yy * W + xx].a; n++; } soft[y * W + x] = new Color(1f, 1f, 1f, s / n); }
            t.SetPixels(soft); t.Apply();
            return s_crownSprite = Sprite.Create(t, new Rect(0, 0, W, H), new Vector2(0.5f, 0.5f), 128f);
        }
    }
}
