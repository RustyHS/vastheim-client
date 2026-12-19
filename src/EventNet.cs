using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Event-Einstellungen vom Server (Sprach-Chat, Spawn-Schutz, Schutzzone, Willkommens-Text, Admin-Rechte)
    public static class EventCfg
    {
        public static bool Voice;
        public static float VoiceRange = 40f;
        public static float SpawnProtect;
        public static float SafeRadius;
        public static Vector3 SafeCenter;
        public static string Motd = "";
        public static bool Admin;
        public static string Collide = "";   // 09.12. vom Server: crowd (Standard) | off | on; leer = aelterer Server -> crowd
        public static bool PvpForce;         // Server: PvP ist fuer alle an und laesst sich nicht abschalten (Schutzzonen gelten weiter)
        public static bool GraveMats;        // 11.12. Server: beim Tod nur Materialien ins Grab, Ausruestung (auch nicht angelegte) bleibt beim Spieler (12.12.: nicht mehr benutzt)
        public static bool GraveLock;
        public static bool ClansOn;          // 12.12. Server hat Clans an: Kriegsbanner/Aussenposten-Stein im Hammer, Clan-Menue am Ward        // 12.12. Server: Ausruestung bleibt im Grab, nur der Tote darf sie nehmen; andere nur Materialien
        public static int TestTools = -1;    // 1 = Server erlaubt Test-Werkzeuge, 0 = nicht, -1 = Server sagt nichts dazu (aelterer Server)
        public static int Version;           // zaehlt jede neue Einstellung vom Server

        public static void Begin() { EventMedia.BuildFree = ""; Voice = false; SpawnProtect = 0f; SafeRadius = 0f; Motd = ""; Admin = false; PvpForce = false; Collide = ""; GraveMats = false; GraveLock = false; ClansOn = false; RingView.ClearFromServer(); }
        public static void Reset() { Begin(); VoiceRange = 40f; }

        public static void Set(string k, string v)
        {
            var ci = CultureInfo.InvariantCulture;
            try
            {
                switch (k)
                {
                    case "voice": Voice = v == "1"; break;
                    case "voicerange": VoiceRange = float.Parse(v, ci); break;
                    case "spawnprot": SpawnProtect = float.Parse(v, ci); break;
                    case "saferad": SafeRadius = float.Parse(v, ci); break;
                    case "safex": SafeCenter.x = float.Parse(v, ci); break;
                    case "safez": SafeCenter.z = float.Parse(v, ci); break;
                    case "motd": Motd = v ?? ""; break;
                    case "pvpforce": PvpForce = v == "1"; break;
                    case "gravemats": GraveMats = v == "1"; break;
                    case "gravelock": GraveLock = v == "1"; break;
                    case "clans": ClansOn = v == "1"; break;
                    case "buildfree": EventMedia.BuildFree = v ?? ""; break;
                    case "ringin": case "ringmid": case "ringnames": RingView.SetFromServer(k, v); break;
                    case "collide": Collide = (v ?? "").Trim().ToLowerInvariant(); break;
                    case "testtools": TestTools = v == "1" ? 1 : 0; break;
                    case "admin": Admin = v == "1" && CrowdBench.Arg("-crowd_noadmin", "0") == "0"; break;   // Test: so tun, als waere man kein Admin
                }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Event-Einstellung " + k + ": " + e.Message); }
        }

        public static void Applied()
        {
            Version++;
            try { ClanUiPatches.ApplyPieces(); } catch { }
            if (TestTools == 1 && CrowdBench.Arg("-crowd_admintest", "0") == "1") Admin = true;      // nur auf Test-Servern: Kino-Test ohne Admin-Liste
            // Test-Werkzeuge (Messlauf, Szenarien, Regie-Kamera ...) laufen nur mit -crowd... Startparametern. Auf einem Server,
            // der sie nicht ausdruecklich erlaubt (Event-Server), wird das Spiel dann sofort beendet - bevor irgendwas davon startet.
            if (TestTools == 0 && CrowdPlugin.TestFlags.Length > 0)
            {
                CrowdPlugin.Log.LogWarning("Test tools are not allowed on this server (start parameter " + CrowdPlugin.TestFlags + "). Start the game without -crowd... parameters. Closing.");
                try { if (ZNet.instance != null) ZNet.instance.Disconnect(ZNet.instance.GetServerPeer()); } catch { }
                Application.Quit();
                return;
            }
            CrowdPlugin.Log.LogInfo("Event-Einstellungen: Sprach-Chat " + (Voice ? "an (" + VoiceRange.ToString("0") + " m)" : "aus")
                + ", Spawn-Schutz " + SpawnProtect.ToString("0") + " s, Schutzzone " + SafeRadius.ToString("0") + " m, Kollision " + (Collide.Length > 0 ? Collide : "crowd (Server sagt nichts)") + (Admin ? ", Admin" : "") + (Motd.Length > 0 ? ", Willkommens-Text da" : ""));
        }
    }

    // Verbindung zum Server fuer die Event-Teile + Chat-/Konsolenbefehle + Durchsagen
    public static class EventNet
    {
        public const int Proto = EventMedia.Proto;      // 15.12.: 2 = Leinwand/Medien/Bau-Rausch
        public static ZRpc Rpc;
        public static bool Connected => Rpc != null;
        public static string LastReply = "";
        public static string GroupName = "", GroupMembers = "";

        public static void OnConnect(ZRpc rpc)
        {
            Rpc = rpc;
            Announcer.ConnCount++;
            try
            {
                rpc.Register<ZPackage>("RustyVoiceIn", (r, pkg) => VoiceChat.OnPacket(pkg));
                rpc.Register<string, string>("RustyVoiceGroupInfo", (r, g, members) =>
                {
                    GroupName = g ?? ""; GroupMembers = members ?? "";
                    CrowdPlugin.Log.LogInfo("Sprach-Gruppe: " + (GroupName.Length > 0 ? GroupName + " (" + GroupMembers + ")" : "keine"));
                });
                rpc.Register<string, string, float, int>("RustyAnnounce", (r, title, text, secs, chime) => Announcer.Show(title, text, secs, chime != 0));
                rpc.Register<string>("RustyAdminReply", (r, text) => { LastReply = text ?? ""; Say(LastReply); });
                rpc.Register<ZPackage>("RustyCinemaFeed", (r, pkg) => Cinema.OnFeed(pkg));
                rpc.Register<ZPackage>("RustyPins", (r, pkg) => EventPins.OnPins(pkg));
                rpc.Register<ZPackage>("RustyTeams", (r, pkg) => TeamDots.OnTeams(pkg));
                rpc.Register<float>("RustyRaidLoot", (r, pct) => TeamDots.OnRaidLoot(pct));
                rpc.Register<bool>("RustyRaidKeep", (r, on) => TeamDots.OnRaidKeep(on));
                rpc.Register<string>("RustyClanUiState", (r, s) => ClanUi.OnState(s));
                rpc.Register<string>("RustyClanUiTarget", (r, s) => ClanUi.OnTarget(s));
                rpc.Register<string>("RustyClanUiMsg", (r, s) => ClanUi.OnMsg(s));
                rpc.Register<string>("RustyOdinBack", (r, s) => ClanUi.OnOdinBack(s));
                rpc.Register<ZPackage>("RustyClanTags", (r, pkg) => ClanMap.OnTags(pkg));
                rpc.Register<string>("RustyMedia", (r, s) => EventMedia.OnMedia(s));
                rpc.Register<string>("RustyScreen", (r, s) => EventMedia.OnScreen(s));
                rpc.Register<string>("RustyPlay", (r, s) => EventMedia.OnPlay(s));
                rpc.Register<string>("RustyFeat", (r, s) => FeatUi.OnFeat(s));
                rpc.Register<ZPackage>("RustyMyPlots", (r, pkg) => ClanMap.OnPlots(pkg));
                rpc.Invoke("RustyVoiceHello", VoiceChat.Proto);
                rpc.Invoke("RustyEventHello", Proto);
                rpc.Invoke("RustyTeamsHello", 1);
                try { rpc.Invoke("RustyJoinInfo", VastJoin.Info()); } catch { }
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Event-Verbindung: " + e.Message); }
        }

        public static void OnDisconnect()
        {
            Rpc = null;
            EventPins.Clear();
            TeamDots.Clear();
            RingView.ClearFromServer();
            GroupName = ""; GroupMembers = "";
            VoiceChat.ResetAll();
            Cinema.ForceOff();
            try { EventMedia.Disconnected(); } catch { }
            try { FeatUi.Disconnected(); } catch { }
        }

        public static void Send(string method, params object[] args)
        {
            try { Rpc?.Invoke(method, args); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Event-Senden " + method + ": " + e.Message); }
        }

        // Meldung in Chat/Konsole und oben links
        public static void Say(string text)
        {
            CrowdPlugin.Log.LogInfo("Event: " + text);
            try { Chat.instance?.AddString("[vastheim] " + text); } catch { }
            try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.TopLeft, text); } catch { }
        }

        // ------------------------------------------------------------------------------------- Befehle (Chat mit "/" oder F5-Konsole)
        private static bool s_cmds;
        public static void RegisterCommands()
        {
            if (s_cmds) return;
            s_cmds = true;
            new Terminal.ConsoleCommand("vgroup", "[join <name> [password] | leave] voice group: members hear each other anywhere", args =>
            {
                if (args.Length < 2) { args.Context?.AddString(GroupName.Length > 0 ? "voice group " + GroupName + ": " + GroupMembers : "no voice group. /vgroup join <name> [password]"); return; }
                Send("RustyVoiceGroup", args.ArgsAll);
            });
            new Terminal.ConsoleCommand("welcome", "show the server's welcome text again", args =>
            {
                if (EventCfg.Motd.Length == 0) { args.Context?.AddString("no info from this server"); return; }
                var parts = EventCfg.Motd.Split(new[] { '|' }, 2);
                Announcer.Show(parts.Length > 1 ? parts[0].Trim() : "WELCOME TO VASTHEIM", (parts.Length > 1 ? parts[1] : parts[0]).Trim(), 12f, false);
            });
            new Terminal.ConsoleCommand("pin", "[admin] <text> event marker on everyone's map at your position (or: pin x z text)", args => Send("RustyAdminCmd", "pin " + args.ArgsAll));
            new Terminal.ConsoleCommand("unpin", "[admin] [text|all] remove event markers", args => Send("RustyAdminCmd", "unpin " + args.ArgsAll));
            new Terminal.ConsoleCommand("vmute", "<name> mute a player's voice for you", args =>
            {
                if (args.Length < 2) { args.Context?.AddString("muted: " + VoiceChat.MutedList()); return; }
                VoiceChat.SetMuted(args.ArgsAll, true); args.Context?.AddString("muted " + args.ArgsAll);
            });
            new Terminal.ConsoleCommand("vunmute", "<name> unmute a player's voice", args =>
            {
                if (args.Length < 2) return;
                VoiceChat.SetMuted(args.ArgsAll, false); args.Context?.AddString("unmuted " + args.ArgsAll);
            });
            new Terminal.ConsoleCommand("voice", "voice chat status, '/voice test' plays your own mic back to you", args =>
            {
                if (args.Length >= 2 && args[1] == "bc") { VoiceChat.TestBroadcast = !VoiceChat.TestBroadcast; args.Context?.AddString("test tone as announcement " + VoiceChat.TestBroadcast); return; }
                if (args.Length >= 2 && args[1] == "test") { VoiceChat.Loopback = !VoiceChat.Loopback; args.Context?.AddString("mic test " + (VoiceChat.Loopback ? "on - you hear yourself (push to talk: " + CrowdPlugin.CfgVoiceKey.Value + ")" : "off")); return; }
                args.Context?.AddString(VoiceChat.StatusLine());
            });
            // 11.12.: Clans und Raids (gleich wie "!clan ..." / "!raid ..." im Chat)
            new Terminal.ConsoleCommand("clan", "clans: '/clan help'", args => Send("RustyChatCmd", "!clan " + (args.Length >= 2 ? args.ArgsAll : "")));
            new Terminal.ConsoleCommand("raid", "declared clan raids: '/raid help'", args => Send("RustyChatCmd", "!raid " + (args.Length >= 2 ? args.ArgsAll : "")));
            // Admin (der Server prueft selbst, ob man Admin ist)
            new Terminal.ConsoleCommand("ev", "[admin] event command, '/ev help'", args => Send("RustyAdminCmd", args.Length >= 2 ? args.ArgsAll : "status"));
            new Terminal.ConsoleCommand("announce", "[admin] <text> big announcement for everyone", args => Send("RustyAdminCmd", "announce " + args.ArgsAll));
            new Terminal.ConsoleCommand("countdown", "[admin] <5m|90s|off> <text> countdown for everyone", args => Send("RustyAdminCmd", "countdown " + args.ArgsAll));
            new Terminal.ConsoleCommand("cinema", "[admin] cinema mode (free camera, follow players, auto director)", args =>
            {
                if (args.Length >= 3 && args[1] == "follow") { Cinema.FollowName(args.ArgsAll.Substring(6).Trim()); return; }
                Cinema.Toggle();
            });
        }

        // Ab Client-Start, unabhaengig vom Server
        public static void Init(Harmony h)
        {
            RegisterCommands();
            var go = new GameObject("RustyEvent");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<VoiceChat>();
            go.AddComponent<Announcer>();
            go.AddComponent<SpawnGuard>();
            go.AddComponent<Cinema>();
            EventMedia.Init(go);
            OdinBar.Init(go);
            SpectacleFx.Init(go);
            try { h.PatchAll(typeof(OdinHotbarPatch)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Odin-Leiste: " + e.Message); }
            try { h.PatchAll(typeof(SpawnGuardPatches)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Spawn-Schutz: " + e.Message); }
            try { h.PatchAll(typeof(CinemaPatches)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Kinomodus: " + e.Message); }
        }
    }

    // ----------------------------------------------------------------------------------------- Durchsagen (Text)
    // Grosse Schrift oben in der Mitte, mit Gong. Bei Sprach-Durchsagen zeigt VoiceChat zusaetzlich "ANNOUNCEMENT".
    public class Announcer : MonoBehaviour
    {
        private static string s_title = "", s_text = "";
        private static float s_until, s_start;
        private static AudioSource s_src;
        private static AudioClip s_chime, s_chimeDown;
        public static int Shown;

        public static void Show(string title, string text, float secs, bool chime)
        {
            if (CrowdDirector.Clean) return;      // 16.12.: Aufnahmen ohne Einblendungen
            s_title = title ?? ""; s_text = text ?? "";
            s_start = Time.unscaledTime; s_until = s_start + Mathf.Clamp(secs, 1f, 60f);
            Shown++;
            CrowdPlugin.Log.LogInfo("Durchsage: " + s_title + " | " + s_text);
            try { Chat.instance?.AddString("<color=#ffcc66>" + s_title + (s_text.Length > 0 ? ": " + s_text : "") + "</color>"); } catch { }
            if (chime) PlayChime();
        }

        public static void PlayChime(float vol = 0.55f, bool down = false)
        {
            try
            {
                if (s_src == null)
                {
                    var go = new GameObject("RustyChime"); DontDestroyOnLoad(go);
                    s_src = go.AddComponent<AudioSource>(); s_src.spatialBlend = 0f; s_src.playOnAwake = false;
                    s_src.bypassReverbZones = true;
                }
                if (s_chime == null) { s_chime = MakeChime(false); s_chimeDown = MakeChime(true); }
                s_src.PlayOneShot(down ? s_chimeDown : s_chime, vol * Mathf.Clamp01(CrowdPlugin.CfgVoiceVolume.Value));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Gong: " + e.Message); }
        }

        // Drei Toene wie eine Lautsprecher-Ansage im Stadion/Bahnhof (G4 - C5 - E5), weich ein- und ausklingend
        // down = Abschluss-Ton: dieselben drei Toene abwaerts (E5 - C5 - G4)
        private static AudioClip MakeChime(bool down)
        {
            int rate = 44100; float len = 2.6f;
            int n = (int)(rate * len);
            var d = new float[n];
            float[] freq = down ? new[] { 659.25f, 523.25f, 392.00f } : new[] { 392.00f, 523.25f, 659.25f };
            float[] at = { 0f, 0.42f, 0.84f };
            for (int k = 0; k < 3; k++)
            {
                int s0 = (int)(at[k] * rate);
                for (int i = s0; i < n; i++)
                {
                    float t = (i - s0) / (float)rate;
                    float env = Mathf.Min(1f, t / 0.008f) * Mathf.Exp(-t * 2.2f);
                    float w = 2f * Mathf.PI * freq[k] * t;
                    float v = Mathf.Sin(w) * 0.62f + Mathf.Sin(2f * w) * 0.22f + Mathf.Sin(3f * w + 0.3f) * 0.08f + Mathf.Sin(4.2f * w) * 0.04f * Mathf.Exp(-t * 6f);
                    d[i] += v * env * 0.33f;
                }
            }
            // weiches Ende
            for (int i = n - 4000; i < n; i++) d[i] *= (n - i) / 4000f;
            var c = AudioClip.Create(down ? "vastheim_chime_down" : "vastheim_chime", n, 1, rate, false);
            c.SetData(d, 0);
            return c;
        }

        // Willkommens-Text vom Server: einmal pro Verbindung, nach der Landung
        private static int s_motdFor = -1;
        public static int ConnCount;
        private void Update()
        {
            EventPins.Apply();
            var p = Player.m_localPlayer;
            if (p == null || EventCfg.Motd.Length == 0 || s_motdFor == ConnCount || p.InIntro()) return;
            s_motdFor = ConnCount;
            string[] parts = EventCfg.Motd.Split(new[] { '|' }, 2);
            Show(parts.Length > 1 ? parts[0].Trim() : "WELCOME TO VASTHEIM", (parts.Length > 1 ? parts[1] : parts[0]).Trim(), 12f, true);
        }

        private GUIStyle m_title, m_text, m_shadowT, m_shadowX;

        private void OnGUI()
        {
            float now = Time.unscaledTime;
            bool voice = VoiceChat.BroadcastActive(out string who);
            if (now > s_until && !voice) return;
            if (m_title == null)
            {
                m_title = new GUIStyle(GUI.skin.label) { fontSize = 44, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
                m_title.normal.textColor = new Color(1f, 0.85f, 0.45f);
                m_shadowT = new GUIStyle(m_title); m_shadowT.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
                m_text = new GUIStyle(GUI.skin.label) { fontSize = 26, alignment = TextAnchor.UpperCenter, wordWrap = true };
                m_text.normal.textColor = Color.white;
                m_shadowX = new GUIStyle(m_text); m_shadowX.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            }
            string title = s_title, text = s_text;
            float a = 1f;
            if (now <= s_until)
            {
                a = Mathf.Clamp01((now - s_start) / 0.25f) * Mathf.Clamp01((s_until - now) / 0.6f);
            }
            else { title = "ANNOUNCEMENT"; text = who; }
            var old = GUI.color; GUI.color = new Color(1f, 1f, 1f, a);
            float w = Screen.width, y = Screen.height * 0.16f;
            GUI.Label(new Rect(3, y + 3, w, 60), title, m_shadowT);
            GUI.Label(new Rect(0, y, w, 60), title, m_title);
            if (!string.IsNullOrEmpty(text))
            {
                GUI.Label(new Rect(w * 0.15f + 2, y + 64, w * 0.7f, 120), text, m_shadowX);
                GUI.Label(new Rect(w * 0.15f, y + 62, w * 0.7f, 120), text, m_text);
            }
            GUI.color = old;
        }
    }
}

namespace RustyCrowd
{
    // Event-Markierungen vom Server auf der Karte (nicht gespeichert, verschwinden beim Abmelden)
    public static class EventPins
    {
        private static readonly List<Minimap.PinData> s_pins = new List<Minimap.PinData>();
        private static readonly List<KeyValuePair<Vector3, string>> s_pending = new List<KeyValuePair<Vector3, string>>();
        private static bool s_dirty, s_first = true;
        public static int Count => s_pins.Count;

        public static void Clear()
        {
            try { if (Minimap.instance != null) foreach (var p in s_pins) Minimap.instance.RemovePin(p); } catch { }
            s_pins.Clear(); s_pending.Clear(); s_dirty = false; s_first = true;
        }

        public static void OnPins(ZPackage pkg)
        {
            try
            {
                int n = pkg.ReadInt();
                s_pending.Clear();
                for (int i = 0; i < n; i++) { var pos = pkg.ReadVector3(); s_pending.Add(new KeyValuePair<Vector3, string>(pos, pkg.ReadString())); }
                s_dirty = true;
                Apply();
                CrowdPlugin.Log.LogInfo("Event-Markierungen: " + n);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Event-Markierungen: " + e.Message); }
        }

        // Karte gibt es erst im Spiel -> spaeter nachholen
        public static void Apply()
        {
            if (!s_dirty || Minimap.instance == null) return;
            s_dirty = false;
            int before = s_pins.Count;
            try { foreach (var p in s_pins) Minimap.instance.RemovePin(p); } catch { }
            s_pins.Clear();
            foreach (var kv in s_pending)
                s_pins.Add(Minimap.instance.AddPin(kv.Key, Minimap.PinType.Icon3, kv.Value, false, false, 0L));
            bool first = s_first; s_first = false;
            if (s_pins.Count > before && !first)
            {
                var last = s_pending[s_pending.Count - 1];
                Announcer.Show("NEW MARKER ON THE MAP", last.Value, 7f, true);
            }
        }
    }
}
