using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RustyCrowd
{
    // 17.12. EISENLAUF (Client): Abgabe an der Schmiede, Punktestand oben, Karren + Schmiede auf der Karte.
    //   x|iron|on|fx,fy,fz|radius|meinTeam|sekunden     x|iron|score|sek|idx:name:eisen:spieler;...     x|iron|carts|x,z,team,ladung;...
    //   x|iron|got|team|menge|wer|karren                 x|iron|end                                      x|iron|off
    // Abgeben: im Kreis um die Schmiede wird alles Eisen aus dem Inventar genommen und gemeldet; zieht man einen Karren hinein, auch das Eisen
    // aus dem Karren (wer zieht, besitzt den Karren und darf ihn leeren). Der Server prueft Ort und Menge und zaehlt fuers eigene Team.
    public static class IronRunUi
    {
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        public static bool Active, Running; private static bool s_over; public static int MyTeam = -1, Errors; public static long Sent, SentCart;
        private static Vector3 s_forge; private static float s_r = 14f, s_end, s_nextCheck, s_lastGot, s_inZone = -1f;
        private class T { public int Idx; public string Name = ""; public int Score, Players; }
        private static readonly List<T> s_teams = new List<T>();
        private static readonly Color[] Cols = { new Color(0.86f, 0.3f, 0.26f), new Color(0.3f, 0.52f, 0.9f), new Color(0.4f, 0.75f, 0.35f), new Color(0.92f, 0.78f, 0.3f),
                                                  new Color(0.66f, 0.42f, 0.8f), new Color(0.95f, 0.56f, 0.2f), new Color(0.35f, 0.8f, 0.82f), new Color(0.88f, 0.86f, 0.8f) };
        public static Color TeamColor(int i) => Cols[((i % Cols.Length) + Cols.Length) % Cols.Length];
        private static float Fl(string s) => float.TryParse(s, NumberStyles.Float, CI, out float v) ? v : 0f;

        public static void Handle(string[] f)
        {
            try
            {
                switch (f.Length > 2 ? f[2] : "")
                {
                    case "on":
                        {
                            var v = (f.Length > 3 ? f[3] : "").Split(',');
                            if (v.Length >= 3) s_forge = new Vector3(Fl(v[0]), Fl(v[1]), Fl(v[2]));
                            s_r = f.Length > 4 ? Mathf.Max(4f, Fl(f[4])) : 14f; MyTeam = f.Length > 5 ? (int)Fl(f[5]) : -1;
                            float secs = f.Length > 6 ? Fl(f[6]) : -1f; Running = secs >= 0f; if (Running) s_end = Time.time + secs;
                            s_pinLabel = f.Length > 7 && f[7].Length > 0 ? f[7] : "THE FORGE";      // 19.12.: Konvoi = "YOUR BASE", Angreifer = "HIDEOUT"
                            Active = true; if (Running) s_over = false; ForgePin();
                            CrowdPlugin.Log.LogInfo("Eisenlauf: an, Schmiede " + s_forge.ToString("0") + ", mein Team " + MyTeam + (Running ? ", laeuft noch " + secs.ToString("0") + " s" : ""));
                            return;
                        }
                    case "score":
                        {
                            float secs = Fl(f.Length > 3 ? f[3] : "0"); if (secs > 0f) { s_end = Time.time + secs; Running = true; }
                            s_teams.Clear();
                            foreach (var e in (f.Length > 4 ? f[4] : "").Split(';'))
                            {
                                var p = e.Split(':'); if (p.Length < 4) continue;
                                s_teams.Add(new T { Idx = (int)Fl(p[0]), Name = p[1], Score = (int)Fl(p[2]), Players = (int)Fl(p[3]) });
                            }
                            Active = true; return;
                        }
                    case "carts": CartPins(f.Length > 3 ? f[3] : ""); return;
                    case "got":
                        {
                            int team = (int)Fl(f[3]), n = (int)Fl(f[4]); string who = f.Length > 5 ? f[5] : ""; bool cart = f.Length > 6 && f[6] == "1";
                            string tn = TeamName(team);
                            Feed((team == MyTeam ? "<color=#8fe08f>" : "<color=#e8c474>") + tn + "</color> +" + n + " iron" + (cart ? " (cart x2)" : "") + "  <color=#a69e8e>" + who + "</color>");
                            if (Time.time - s_lastGot > 0.5f) { s_lastGot = Time.time; SpectacleFx.PlayFxPublic("sfx_coins_pile_placed", s_forge, 1f); }
                            return;
                        }
                    case "refund":
                        {
                            int n = (int)Fl(f.Length > 3 ? f[3] : "0"); var me = Player.m_localPlayer; if (me == null || n <= 0) return;
                            var pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("Iron") : null; if (pf == null) return;
                            me.GetInventory().AddItem(pf, n);
                            try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, "NOT AT THE FORGE YET\nyour iron is back in your bag"); } catch { }
                            return;
                        }
                    case "end": Running = false; s_over = true; return;
                    case "off": Active = Running = false; s_over = false; ClearPins(); s_teams.Clear(); if (s_root != null) s_root.SetActive(false); return;
                }
            }
            catch (Exception e) { if (Errors++ < 5) CrowdPlugin.Log.LogWarning("Eisenlauf: " + e.Message); }
        }
        private static string TeamName(int idx) { foreach (var t in s_teams) if (t.Idx == idx) return t.Name; return "Team " + (idx + 1); }

        // ------------------------------------------------------------------------------------------ Abgabe
        public static void Tick()
        {
            if (!Active) { if (s_root != null && s_root.activeSelf) s_root.SetActive(false); return; }
            try { Ui(); } catch (Exception e) { if (Errors++ < 5) CrowdPlugin.Log.LogWarning("Eisenlauf-Anzeige: " + e.Message); }
            if (!Running || Time.time < s_nextCheck) return;
            s_nextCheck = Time.time + 0.25f;
            var me = Player.m_localPlayer; if (me == null || me.IsDead() || MyTeam < 0) return;
            var d = me.transform.position - s_forge; d.y = 0f; if (d.magnitude > s_r) { s_inZone = -1f; return; }
            if (s_inZone < 0f) { s_inZone = Time.time; return; }
            if (Time.time - s_inZone < 1.2f) return;        // erst kurz drin sein, damit der Server die neue Position schon kennt
            var rpc = ZNet.instance != null ? ZNet.instance.GetServerRPC() : null; if (rpc == null) return;
            // 1) aus dem Inventar
            var inv = me.GetInventory(); int n = inv != null ? inv.CountItems("$item_iron") : 0;
            if (n > 0) { inv.RemoveItem("$item_iron", n); rpc.Invoke("RustyIronDeliver", n, 0); Sent += n; Got(n, false); }
            // 2) aus dem Karren, den ich ziehe
            foreach (var v in UnityEngine.Object.FindObjectsOfType<Vagon>())
            {
                if (v == null || !v.IsAttached(me) || v.m_container == null) continue;
                var nv = v.GetComponent<ZNetView>(); if (nv == null || !nv.IsValid()) continue;
                if (!nv.IsOwner()) nv.ClaimOwnership();
                var ci = v.m_container.GetInventory(); int k = ci != null ? ci.CountItems("$item_iron") : 0;
                if (k <= 0) continue;
                ci.RemoveItem("$item_iron", k); rpc.Invoke("RustyIronDeliver", k, 1); SentCart += k; Got(k, true);
            }
        }
        private static void Got(int n, bool cart)
        {
            try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, (cart ? "+" + (n * 2) + " IRON\na whole cart - it counts double" : "+" + n + " IRON\ndelivered to the forge")); } catch { }
            SpectacleFx.PlayFxPublic("fx_forge_hammer", s_forge + Vector3.up * 1.2f, 2f);
            SpectacleFx.PlayFxPublic("sfx_gui_craftitem_forge_end", Vector3.zero, 1f);
            SpectacleFx.PlayFxPublic("sfx_metalbars_hit", Vector3.zero, 1f);
            CrowdPlugin.Log.LogInfo("Eisenlauf: " + n + " Eisen abgegeben" + (cart ? " (Karren)" : ""));
        }

        // ------------------------------------------------------------------------------------------ Karte
        private static readonly List<Minimap.PinData> s_pins = new List<Minimap.PinData>(); private static Minimap.PinData s_forgePin; private static string s_pinLabel = "THE FORGE";
        private static void ForgePin()
        {
            if (Minimap.instance == null) return;
            if (s_forgePin != null) try { Minimap.instance.RemovePin(s_forgePin); } catch { }
            s_forgePin = Minimap.instance.AddPin(s_forge, Minimap.PinType.Icon4, s_pinLabel, false, false);
        }
        private static void CartPins(string list)
        {
            if (Minimap.instance == null) return;
            foreach (var p in s_pins) try { Minimap.instance.RemovePin(p); } catch { }
            s_pins.Clear();
            foreach (var e in list.Split(';'))
            {
                var v = e.Split(','); if (v.Length < 4) continue;
                int load = (int)Fl(v[3]); if (load <= 0) continue;
                var pos = new Vector3(Fl(v[0]), 0f, Fl(v[1])); int team = (int)Fl(v[2]);
                s_pins.Add(Minimap.instance.AddPin(pos, Minimap.PinType.Icon2, TeamName(team) + " cart " + load, false, false));
            }
        }
        private static void ClearPins()
        {
            if (Minimap.instance == null) return;
            foreach (var p in s_pins) try { Minimap.instance.RemovePin(p); } catch { }
            s_pins.Clear(); if (s_forgePin != null) try { Minimap.instance.RemovePin(s_forgePin); } catch { }
            s_forgePin = null;
        }

        // ------------------------------------------------------------------------------------------ Anzeige oben
        private static GameObject s_root; private static TextMeshProUGUI s_title, s_feed; private static readonly List<RectTransform> s_rows = new List<RectTransform>();
        private static readonly List<string> s_feedLines = new List<string>(); private static float s_feedAt;
        private static void Feed(string line) { s_feedLines.Add(line); while (s_feedLines.Count > 4) s_feedLines.RemoveAt(0); s_feedAt = Time.time; }
        private static void Ui()
        {
            if (s_root == null)
            {
                s_root = VastUI.Canvas("VastheimIronRun", 55); UnityEngine.Object.DontDestroyOnLoad(s_root);
                var panel = VastUI.Rect(s_root.transform, "Panel", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -96f), new Vector2(560f, 46f));
                VastUI.Img(panel, VastUI.Panel, new Color(1f, 1f, 1f, 0.92f));
                s_title = VastUI.Label(panel, "Title", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(540f, 40f), "", 24f, VastUI.Gold, true);
                s_feed = VastUI.Label(s_root.transform, "Feed", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -330f), new Vector2(620f, 120f), "", 18f, VastUI.Text, false, TextAlignmentOptions.Top);
                VastUI.Outline(s_feed, 0.2f, Color.black);
            }
            if (!s_root.activeSelf) s_root.SetActive(true);
            float left = Running ? Mathf.Max(0f, s_end - Time.time) : 0f;
            s_title.text = "THE IRON RUN   " + (Running ? ((int)left / 60) + ":" + ((int)left % 60).ToString("00") : s_over ? "OVER" : "GET READY");
            // Zeilen: Teams nach Eisen sortiert
            var sorted = new List<T>(s_teams); sorted.Sort((a, b) => b.Score.CompareTo(a.Score));
            int max = 1; foreach (var t in sorted) max = Mathf.Max(max, t.Score);
            while (s_rows.Count < sorted.Count)
            {
                int i = s_rows.Count;
                var r = VastUI.Rect(s_root.transform, "Row" + i, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -146f - i * 26f), new Vector2(520f, 24f));
                VastUI.Img(r, VastUI.Pill, new Color(1f, 1f, 1f, 0.85f));
                var fill = VastUI.Rect(r, "Fill", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(3f, 0f), new Vector2(10f, 18f)); VastUI.Img(fill, VastUI.White, Color.white, false);
                VastUI.Label(r, "Name", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(380f, 22f), "", 17f, VastUI.Text, false, TextAlignmentOptions.Left);
                VastUI.Label(r, "Score", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-12f, 0f), new Vector2(120f, 22f), "", 18f, VastUI.Gold, true, TextAlignmentOptions.Right);
                s_rows.Add(r);
            }
            for (int i = 0; i < s_rows.Count; i++)
            {
                var r = s_rows[i]; bool on = i < sorted.Count; if (r.gameObject.activeSelf != on) r.gameObject.SetActive(on); if (!on) continue;
                var t = sorted[i]; bool mine = t.Idx == MyTeam; var col = TeamColor(t.Idx);
                var fill = (RectTransform)r.Find("Fill"); fill.sizeDelta = new Vector2(Mathf.Max(6f, 514f * t.Score / max), 18f); fill.GetComponent<Image>().color = new Color(col.r, col.g, col.b, mine ? 0.75f : 0.45f);
                r.Find("Name").GetComponent<TextMeshProUGUI>().text = (mine ? "<b>" : "") + t.Name + (mine ? "  (you)</b>" : "") + "  <size=13><color=#c8c0ae>" + t.Players + " vikings</color></size>";
                r.Find("Score").GetComponent<TextMeshProUGUI>().text = t.Score + " iron";
            }
            s_feed.text = Time.time - s_feedAt < 8f ? string.Join("\n", s_feedLines.ToArray()) : "";
        }
    }
}
