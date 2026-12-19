using System.Collections.Generic;
using UnityEngine;

namespace RustyCrowd
{
    // 11.12.: farbiger Punkt ueber Mitspielern (Raid-Teams, spaeter Clans): gruen = eigenes Team, rot = Gegner, grau = ohne Team.
    // Der Server schickt die Team-Liste (Steam/Peer-ID -> Team) nur an Clients, die "RustyTeamsHello" gesagt haben.
    // Spieler-Figur -> Peer: die ZDOID einer Figur traegt die Sitzungs-ID ihres Clients (UserID).
    public class TeamDots : MonoBehaviour
    {
        private static readonly Dictionary<long, char> s_team = new Dictionary<long, char>();
        public static bool On = true;
        private static int s_force = -1;   // Test: -crowd_dotstest 1 zeigt Punkte auch ohne Teams (fuer FPS-Messung im Gedraenge)
        private static bool Force { get { if (s_force < 0) s_force = CrowdBench.Arg("-crowd_dotstest", "0") == "1" ? 1 : 0; return s_force == 1; } }
        public static float MaxDist = 80f;
        public static int Version;
        private static Texture2D s_tex;
        private struct Dot { public Vector3 Pos; public Color Col; public float Dist; }
        private static readonly List<Dot> s_draw = new List<Dot>();
        private static readonly Color Green = new Color(0.35f, 0.9f, 0.45f), Red = new Color(0.95f, 0.25f, 0.2f), Grey = new Color(0.72f, 0.72f, 0.72f), Gold = new Color(1f, 0.78f, 0.25f);

        public static void OnTeams(ZPackage pkg)
        {
            try
            {
                s_team.Clear();
                int n = pkg.ReadInt();
                for (int i = 0; i < n; i++) { long uid = pkg.ReadLong(); char c = (char)pkg.ReadInt(); s_team[uid] = c; }
                Version++;
                if (Version <= 3 || Version % 50 == 0) CrowdPlugin.Log.LogInfo("Team-Punkte: " + n + " Spieler mit Team");
            }
            catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Team-Punkte: " + e.Message); }
        }
        public static void Clear() { s_team.Clear(); s_draw.Clear(); s_charSent = false; RaidKeep = false; }
        // 11.12.: im Raid behalten Teilnehmer beim Tod alles (Server schickt den Schalter nur an Raid-Spieler)
        public static bool RaidKeep;
        public static void OnRaidKeep(bool on) { RaidKeep = on; CrowdPlugin.Log.LogInfo("Raid: Tod ohne Verlust " + (on ? "AN" : "aus")); }

        // 11.12.: frische Charaktere (Konzept 10.1) - nach dem Spawn einmal melden, was der Charakter mitbringt. Der Server schreibt es mit
        // und kann alte Charaktere (volles Inventar, hohe Skills, Boss-Kraft) abweisen ("ev rules fresh kick").
        private static bool s_charSent; private static float s_charAt;
        public static void ResendCharInfo() { s_charSent = false; s_charAt = 0f; }
        private static void CharInfoTick()
        {
            if (!EventNet.Connected) return;
            var me = Player.m_localPlayer; if (me == null) { if (!s_charSent) s_charAt = 0f; return; }
            if (s_charAt == 0f) { s_charAt = Time.unscaledTime + 5f; return; }
            if (Time.unscaledTime < s_charAt) return;
            s_charSent = true; s_charAt = Time.unscaledTime + 300f;      // danach alle 5 min (Server prueft Spruenge)
            try
            {
                string file = Game.instance != null && Game.instance.GetPlayerProfile() != null ? Game.instance.GetPlayerProfile().GetFilename() : "";
                bool vast = file.Length > 0 && VastJoin.Chars().Contains(file);
                int stacks = 0, parts = 0; var worn = new List<string>();
                foreach (var it in me.GetInventory().GetAllItems())
                {
                    if (it == null) continue; stacks++; parts += it.m_stack;
                    if (it.m_equipped && it.m_dropPrefab != null) worn.Add(it.m_dropPrefab.name);
                }
                float maxSkill = 0f; try { foreach (var sk in me.GetSkills().GetSkillList()) if (sk.m_level > maxSkill) maxSkill = sk.m_level; } catch { }
                string power = ""; try { power = me.GetGuardianPowerName() ?? ""; } catch { }
                string info = "vast=" + (vast ? 1 : 0) + ",fresh=" + (VastJoin.Fresh ? 1 : 0) + ",stacks=" + stacks + ",items=" + parts + ",maxskill=" + maxSkill.ToString("0") + ",power=" + power + ",worn=" + string.Join("+", worn.ToArray());
                EventNet.Send("RustyCharInfo", info);
                CrowdPlugin.Log.LogInfo("Charakter gemeldet: " + info);
            }
            catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Charakter-Info: " + e.Message); }
        }

        // 11.12.: Grab nur mit Materialien (Server-Schalter "gravemats", Regel "Ausruestung bleibt immer beim Spieler").
        // Vanilla legt alles Nicht-Angelegte ins Grab. Hier bleibt alles, was kein Material/Trophae/Fisch ist, im Inventar.
        public static long GraveKept;
        public static bool GraveKeeps(ItemDrop.ItemData it)
        {
            if (it == null || it.m_equipped || it.m_shared.m_questItem) return false;
            var t = it.m_shared.m_itemType;
            return t != ItemDrop.ItemData.ItemType.Material && t != ItemDrop.ItemData.ItemType.Trophy && t != ItemDrop.ItemData.ItemType.Fish;
        }

        // 11.12.: Ward gefallen - Verteidiger in der Zone geben <pct> % ihrer Materialien/Trophaeen ab (Ausruestung bleibt).
        // Das Inventar liegt beim Client; die Liste geht an den Server, der sie in die Beutekisten legt.
        public static void OnRaidLoot(float pct)
        {
            var me = Player.m_localPlayer;
            var list = new List<ItemDrop.ItemData>(); var take = new List<int>();
            int parts = 0;
            if (me != null && !me.IsDead() && pct > 0f)
            {
                var inv = me.GetInventory();
                foreach (var it in new List<ItemDrop.ItemData>(inv.GetAllItems()))
                {
                    if (it == null || it.m_equipped || it.m_dropPrefab == null) continue;
                    var t = it.m_shared.m_itemType;
                    if (t != ItemDrop.ItemData.ItemType.Material && t != ItemDrop.ItemData.ItemType.Trophy) continue;
                    int n = it.m_stack > 1 ? Mathf.FloorToInt(it.m_stack * pct / 100f) : (UnityEngine.Random.value < pct / 100f ? 1 : 0);
                    if (n <= 0) continue;
                    list.Add(it); take.Add(n);
                    if (list.Count >= 64) break;
                }
                var pkg = new ZPackage(); pkg.Write(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    var it = list[i]; int n = Mathf.Min(take[i], it.m_stack);
                    pkg.Write(it.m_dropPrefab.name); pkg.Write(n); pkg.Write(it.m_quality);
                    if (n >= it.m_stack) inv.RemoveItem(it); else inv.RemoveItem(it, n);
                    parts += n;
                }
                EventNet.Send("RustyRaidLootItems", pkg);
            }
            else { var pkg = new ZPackage(); pkg.Write(0); EventNet.Send("RustyRaidLootItems", pkg); }
            CrowdPlugin.Log.LogInfo("Raid-Beute: " + list.Count + " Stapel (" + parts + " Teile) aus dem Inventar abgegeben (" + pct.ToString("0") + " %)");
            if (parts > 0) try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, "THE WARD HAS FALLEN\nthe attackers took " + pct.ToString("0") + " % of the materials you carried"); } catch { }
        }
        public static int Count => s_team.Count;

        private static Texture2D Tex()
        {
            if (s_tex != null) return s_tex;
            const int S = 32; s_tex = new Texture2D(S, S, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[S * S]; float c = (S - 1) / 2f;
            for (int y = 0; y < S; y++) for (int x = 0; x < S; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                byte a = (byte)(Mathf.Clamp01((1f - d) * 6f) * 255f);
                px[y * S + x] = new Color32(255, 255, 255, a);
            }
            s_tex.SetPixels32(px); s_tex.Apply();
            return s_tex;
        }

        private void LateUpdate()
        {
            try { CharInfoTick(); } catch { }
            s_draw.Clear();
            if (!On || (s_team.Count == 0 && !Force)) return;
            var me = Player.m_localPlayer; var cam = Utils.GetMainCamera();
            if (me == null || cam == null || ZNet.instance == null) return;
            if (Hud.IsUserHidden()) return;
            long myUid = ZDOMan.GetSessionID();
            s_team.TryGetValue(myUid, out char mine);
            Vector3 cp = cam.transform.position; float max2 = MaxDist * MaxDist;
            foreach (var p in Player.GetAllPlayers())
            {
                if (p == null || p == me || p.IsDead()) continue;
                Vector3 head = p.GetHeadPoint() + Vector3.up * 1.05f;      // ueber dem Namensschild (das jetzt den Clan-Tag zeigt)
                float d2 = (head - cp).sqrMagnitude;
                if (d2 > max2) continue;
                long uid = p.GetZDOID().UserID;
                Color col;
                if (!s_team.TryGetValue(uid, out char t) || t == ' ') col = Grey;
                else if (mine == '\0' || mine == ' ') col = t == 'd' ? Green : Red;    // ohne eigenes Team/Clan: im Raid Verteidiger gruen, Angreifer rot; sonst jeder Clan rot
                else col = t == mine ? Green : Red;
                s_draw.Add(new Dot { Pos = head, Col = col, Dist = Mathf.Sqrt(d2) });
            }
        }

        private void OnGUI()
        {
            if (s_draw.Count == 0 || Event.current.type != EventType.Repaint) return;
            var cam = Utils.GetMainCamera(); if (cam == null) return;
            var tex = Tex(); var old = GUI.color;
            foreach (var dot in s_draw)
            {
                Vector3 sp = cam.WorldToScreenPoint(dot.Pos);
                if (sp.z <= 0.3f) continue;
                float size = Mathf.Lerp(18f, 9f, dot.Dist / MaxDist);
                float x = sp.x - size / 2f, y = Screen.height - sp.y - size / 2f;
                GUI.color = new Color(0f, 0f, 0f, 0.65f); GUI.DrawTexture(new Rect(x - 2f, y - 2f, size + 4f, size + 4f), tex);
                GUI.color = dot.Col; GUI.DrawTexture(new Rect(x, y, size, size), tex);
            }
            GUI.color = old;
        }
    }
}
