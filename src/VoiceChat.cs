using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace RustyCrowd
{
    // Sprach-Chat in der Naehe (wie die Minecraft-Voice-Chat-Mods), plus Gruppen und Durchsagen.
    //  - Aufnahme + Komprimierung: Steam (Push-to-Talk-Taste, Standard B, oder offenes Mikro mit Steams Spracherkennung)
    //  - Der Server schickt jedes Paket an die Spieler im Umkreis; hier wird es 3D an der Figur des Sprechers abgespielt
    //  - Gruppe (/vgroup join name): Mitglieder hoeren sich ueberall (ohne Richtung)
    //  - Durchsage (nur Admins, Taste H): alle hoeren es, mit Lautsprecher-Hall wie bei einer Stadion-Ansage
    // Ein Ring-Puffer pro Sprecher (AudioClip in Schleife): neue Stuecke werden vor den Abspielkopf geschrieben,
    // gespieltes wird geloescht. Kommt nichts mehr nach, stoppt die Quelle und puffert beim naechsten Satz neu.
    public class VoiceChat : MonoBehaviour
    {
        public const int Proto = 1;
        public const int Rate = 24000;
        private const int Len = 49152;                // 2,05 s Ring (24 x 2048)
        private const int Chunk = 2048;
        private const byte CodecSteam = 1, CodecTest = 2;
        private const byte F_Broadcast = 1, F_Group = 2, F_Name = 4, F_End = 8;

        public static VoiceChat I;
        public static bool Loopback;                  // eigenes Mikro zum Testen hoeren
        public static bool TestBroadcast;             // Test: Testton als Durchsage (/voice bc)
        public static int Sent, SentBytes, Recv, RecvBytes, Underruns, DecodeErrors, Spurts, MaxStreams;
        public static bool Talking, Broadcasting;
        public static string SteamState = "";

        private static bool s_rec;
        private static float s_stopAt = -10f, s_lastFlush;
        private static int s_seq;
        private static readonly List<byte> s_pend = new List<byte>(4096);
        private static bool s_pendBroadcast, s_endPending;
        private static readonly byte[] s_cap = new byte[16384];
        private static readonly byte[] s_pcmB = new byte[Rate * 2 * 3];
        private static float[] s_pcmF = new float[Rate * 3];
        private static readonly Dictionary<long, VoiceStream> s_streams = new Dictionary<long, VoiceStream>();
        private static readonly HashSet<string> s_muted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool s_mutedLoaded, s_hintShown, s_noSteamShown;
        private static float s_nextStats, s_nextClean;

        // Testbetrieb ohne Mikro: -crowd_voicetest an,aus (Sekunden), spricht einen Pieps-Ton mit eigenem Format
        private static float s_testOn = -1f, s_testOff;
        private static float s_testPhase, s_testNext;
        private static bool s_testTalking;
        public static int TestSpurts;

        private void Awake()
        {
            I = this;
            string t = CrowdBench.Arg("-crowd_voicetest", "");
            if (t != "")
            {
                var p = t.Split(',');
                float.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out s_testOn);
                if (p.Length > 1) float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out s_testOff);
                if (s_testOn <= 0f) s_testOn = 2f;
                if (s_testOff <= 0f) s_testOff = 4f;
                CrowdPlugin.Log.LogInfo("Sprach-Test: spricht " + s_testOn + " s, Pause " + s_testOff + " s (Testton statt Mikro)");
            }
        }

        // ------------------------------------------------------------------------------------- Stummschalten
        private static void LoadMuted()
        {
            if (s_mutedLoaded) return;
            s_mutedLoaded = true;
            foreach (var n in (CrowdPlugin.CfgVoiceMuted.Value ?? "").Split(',')) if (n.Trim().Length > 0) s_muted.Add(n.Trim());
        }
        public static void SetMuted(string name, bool on)
        {
            LoadMuted();
            name = (name ?? "").Trim(); if (name.Length == 0) return;
            if (on) s_muted.Add(name); else s_muted.Remove(name);
            CrowdPlugin.CfgVoiceMuted.Value = string.Join(",", new List<string>(s_muted).ToArray());
        }
        public static string MutedList() { LoadMuted(); return s_muted.Count == 0 ? "(nobody)" : string.Join(", ", new List<string>(s_muted).ToArray()); }

        public static void ResetAll()
        {
            foreach (var s in s_streams.Values) s.Destroy();
            s_streams.Clear();
            StopRec();
            s_pend.Clear();
        }

        // ------------------------------------------------------------------------------------- Aufnahme
        private static bool Typing()
        {
            try
            {
                return (Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Minimap.InTextInput() || Menu.IsVisible();
            }
            catch { return false; }
        }

        private static bool SteamOk()
        {
            try { return SteamManager.Initialized; } catch { return false; }
        }

        private static bool s_spurtBroadcast;
        private static void StartRec(bool bc)
        {
            if (s_rec) return;
            s_spurtBroadcast = bc;
            try
            {
                SteamUser.StartVoiceRecording();
                try { SteamFriends.SetInGameVoiceSpeaking(SteamUser.GetSteamID(), true); } catch { }
                s_rec = true; SteamState = "recording";
            }
            catch (Exception e) { SteamState = "steam error: " + e.Message; }
        }
        private static void StopRec()
        {
            if (!s_rec) return;
            try
            {
                SteamUser.StopVoiceRecording();
                try { SteamFriends.SetInGameVoiceSpeaking(SteamUser.GetSteamID(), false); } catch { }
            }
            catch { }
            s_rec = false; s_stopAt = Time.unscaledTime; SteamState = "idle"; s_endPending = true;
        }

        private void Update()
        {
            try { Tick(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Sprach-Chat: " + e.Message); }
        }

        private void Tick()
        {
            float now = Time.unscaledTime;
            var pl = Player.m_localPlayer;
            bool serverOn = EventCfg.Voice && EventNet.Connected;
            bool enabled = CrowdPlugin.CfgVoiceEnabled.Value;
            if (serverOn && enabled && !s_hintShown && pl != null)
            {
                s_hintShown = true;
                EventNet.Say("voice chat is on - hold " + CrowdPlugin.CfgVoiceKey.Value + " to talk (config: Voice)");
            }
            bool typing = Typing();
            bool ptt = !typing && (CrowdPlugin.CfgVoiceOpenMic.Value || Input.GetKey(CrowdPlugin.CfgVoiceKey.Value));
            bool bcast = !typing && EventCfg.Admin && Input.GetKey(CrowdPlugin.CfgAnnounceKey.Value);
            bool canSend = pl != null && enabled && (serverOn || Loopback);
            bool want = canSend && (ptt || bcast) && s_testOn < 0f;
            Talking = want && !bcast; Broadcasting = want && bcast;

            if (want && !s_rec && SteamOk()) StartRec(bcast);
            if (want && !SteamOk() && !s_noSteamShown) { s_noSteamShown = true; EventNet.Say("voice chat needs steam (steam voice), it doesn´t work on this version of the game"); }
            if (!want && s_rec) StopRec();
            if (s_rec || now - s_stopAt < 0.6f) Drain(bcast);

            // Testton
            if (s_testOn > 0f && pl != null && serverOn) TestTalk(now);

            // abschicken: alle 80 ms oder wenn genug zusammen ist
            if (s_pend.Count > 0 && (now - s_lastFlush > 0.08f || s_pend.Count > 1000)) Flush(false);
            // Satz zu Ende (Steam liefert nach dem Loslassen noch kurz nach): Ende-Paket
            if (s_endPending && !s_rec && now - s_stopAt > 0.6f) { s_endPending = false; Flush(true); }

            // Wiedergabe
            foreach (var s in s_streams.Values) s.Tick(now);
            BroadcastTones(now);
            if (now > s_nextClean)
            {
                s_nextClean = now + 5f;
                List<long> dead = null;
                foreach (var kv in s_streams) if (now - kv.Value.LastPacket > 60f) (dead ??= new List<long>()).Add(kv.Key);
                if (dead != null) foreach (var k in dead) { s_streams[k].Destroy(); s_streams.Remove(k); }
            }
            if (now > s_nextStats && (Sent > 0 || Recv > 0))
            {
                s_nextStats = now + (s_testOn > 0f || CrowdBench.Arg("-crowd_eventtest", "0") != "0" ? 10f : 30f);
                CrowdPlugin.Log.LogInfo("Sprach-Chat: " + StatusLine());
                foreach (var st in s_streams.Values)
                    if (now - st.LastPacket < 15f) CrowdPlugin.Log.LogInfo("Sprach-Chat: Sprecher " + (st.Name ?? "?") + " - Pakete " + st.Packets + ", Luecken " + st.Gaps + (st.Broadcast ? ", DURCHSAGE" : "") + (st.Group ? ", Gruppe" : "") + ", Figur " + (st.Pl != null && st.Pl ? "geladen" : "nicht geladen"));
            }
        }

        private static void Drain(bool bcast)
        {
            if (!SteamOk()) return;
            for (int guard = 0; guard < 4; guard++)
            {
                uint avail;
                var r = SteamUser.GetAvailableVoice(out avail);
                if (r != EVoiceResult.k_EVoiceResultOK || avail == 0) { if (r == EVoiceResult.k_EVoiceResultNotRecording && !s_rec) SteamState = "idle"; return; }
                uint written;
                r = SteamUser.GetVoice(true, s_cap, (uint)s_cap.Length, out written);
                if (r != EVoiceResult.k_EVoiceResultOK || written == 0) return;
                for (int i = 0; i < written; i++) s_pend.Add(s_cap[i]);
                s_pendBroadcast = s_spurtBroadcast;
                if (Loopback) PlayLocal(s_cap, (int)written, CodecSteam);
            }
        }

        private static void Flush(bool end)
        {
            s_lastFlush = Time.unscaledTime;
            if (!EventCfg.Voice || !EventNet.Connected) { s_pend.Clear(); return; }
            var data = new byte[s_pend.Count + 1];
            s_pend.CopyTo(data, 0);
            data[data.Length - 1] = s_testTalking ? CodecTest : CodecSteam;    // Format steht hinten (so kann Steam direkt aus dem Feld lesen)
            s_pend.Clear();
            var p = new ZPackage();
            p.Write((byte)((s_pendBroadcast ? F_Broadcast : 0) | (end ? F_End : 0)));
            p.Write(s_seq++ & 0xFFFF);
            p.Write(data);
            EventNet.Send("RustyVoice", p);
            Sent++; SentBytes += data.Length;
        }

        // Testton: 6 kHz, 8 Bit, Pieptoene (440/660 Hz) - ~6 KB/s, gleich viel Netz wie ein Sprecher mit schlechtem Mikro
        private static void TestTalk(float now)
        {
            float cyc = s_testOn + s_testOff;
            float ph = (now % cyc);
            bool on = ph < s_testOn;
            if (on && !s_testTalking) { s_testTalking = true; TestSpurts++; s_testNext = now; CrowdPlugin.Log.LogInfo("Sprach-Test: spreche (" + TestSpurts + ")"); }
            if (!on && s_testTalking) { Flush(true); s_testTalking = false; return; }
            if (!on) return;
            while (s_testNext <= now)
            {
                s_testNext += 0.1f;
                for (int i = 0; i < 600; i++)
                {
                    float f = ((int)(s_testPhase * 2f) % 2 == 0) ? 440f : 660f;
                    s_testPhase += 1f / 6000f;
                    float v = Mathf.Sin(2f * Mathf.PI * f * s_testPhase) * 0.5f;
                    s_pend.Add((byte)Mathf.Clamp(128 + v * 127f, 0, 255));
                }
                s_pendBroadcast = TestBroadcast || CrowdBench.Arg("-crowd_voicetestbc", "0") != "0";
            }
        }

        // ------------------------------------------------------------------------------------- Empfang
        public static void OnPacket(ZPackage pkg)
        {
            try
            {
                long uid = pkg.ReadLong();
                byte flags = pkg.ReadByte();
                int seq = pkg.ReadInt();
                Vector3 pos = pkg.ReadVector3();
                string name = (flags & F_Name) != 0 ? pkg.ReadString() : null;
                byte[] data = pkg.ReadByteArray();
                Recv++; RecvBytes += data.Length;
                if (!CrowdPlugin.CfgVoiceEnabled.Value) return;
                LoadMuted();
                if (!s_streams.TryGetValue(uid, out var st))
                {
                    st = new VoiceStream(uid);
                    s_streams[uid] = st;
                    MaxStreams = Mathf.Max(MaxStreams, s_streams.Count);
                }
                if (name != null) st.Name = name;
                if (st.Name != null && s_muted.Contains(st.Name) && (flags & F_Broadcast) == 0) return;
                st.Receive(flags, seq, pos, data);
            }
            catch (Exception e) { DecodeErrors++; if (DecodeErrors < 10) CrowdPlugin.Log.LogWarning("Sprach-Paket: " + e.Message); }
        }

        private static VoiceStream s_local;
        private static void PlayLocal(byte[] buf, int n, byte codec)
        {
            if (s_local == null) { s_local = new VoiceStream(-1) { Name = "you (mic test)" }; s_streams[-1] = s_local; }
            var data = new byte[n + 1];
            Array.Copy(buf, data, n); data[n] = codec;
            s_local.Receive(F_Group, 0, Vector3.zero, data);
        }

        // Steam-Daten oder Testformat -> float-Samples mit 24 kHz
        public static int Decode(byte[] data, out float[] pcm)
        {
            pcm = s_pcmF;
            if (data == null || data.Length < 2) return 0;
            byte codec = data[data.Length - 1];
            int n = data.Length - 1;
            if (codec == CodecTest)
            {
                int outN = n * 4;
                if (s_pcmF.Length < outN) s_pcmF = new float[outN];
                pcm = s_pcmF;
                float prev = (data[0] - 128) / 128f;
                for (int i = 0; i < n; i++)
                {
                    float cur = (data[i] - 128) / 128f;
                    for (int k = 0; k < 4; k++) pcm[i * 4 + k] = Mathf.Lerp(prev, cur, (k + 1) / 4f);
                    prev = cur;
                }
                return outN;
            }
            if (codec != CodecSteam || !SteamOk()) return 0;
            uint written;
            var r = SteamUser.DecompressVoice(data, (uint)n, s_pcmB, (uint)s_pcmB.Length, out written, Rate);
            if (r != EVoiceResult.k_EVoiceResultOK) { DecodeErrors++; return 0; }
            int samples = (int)written / 2;
            if (s_pcmF.Length < samples) s_pcmF = new float[samples];
            pcm = s_pcmF;
            for (int i = 0; i < samples; i++) pcm[i] = (short)(s_pcmB[i * 2] | (s_pcmB[i * 2 + 1] << 8)) / 32768f;
            return samples;
        }

        // Sprach-Durchsage: Gong, wenn sie beginnt, und derselbe Gong abwaerts, wenn sie endet - bei allen Zuhoerern und beim Sprecher selbst.
        // "Ende" erst nach 1,2 s ohne Paket, damit eine Atempause mitten im Satz keinen Abschluss-Ton ausloest.
        private static bool s_bcOn; private static float s_bcEnded = -10f;
        private static void BroadcastTones(float now)
        {
            bool act = Broadcasting;
            if (!act) foreach (var s in s_streams.Values) if (s.Broadcast && now - s.LastPacket < 1.2f) { act = true; break; }
            if (act)
            {
                if (!s_bcOn) { s_bcOn = true; if (now - s_bcEnded > 2f) { Announcer.PlayChime(); CrowdPlugin.Log.LogInfo("Sprach-Durchsage: Start-Ton"); } }
            }
            else if (s_bcOn) { s_bcOn = false; s_bcEnded = now; Announcer.PlayChime(0.5f, true); CrowdPlugin.Log.LogInfo("Sprach-Durchsage: Abschluss-Ton"); }
        }

        public static bool BroadcastActive(out string who)
        {
            who = "";
            float now = Time.unscaledTime;
            foreach (var s in s_streams.Values)
                if (s.Broadcast && now - s.LastPacket < 0.6f) { who = s.Name ?? ""; return true; }
            if (Broadcasting) { who = "you are announcing to everyone"; return true; }
            return false;
        }

        public static string StatusLine()
        {
            int active = 0; float now = Time.unscaledTime;
            foreach (var s in s_streams.Values) if (now - s.LastPacket < 1f) active++;
            return "voice " + (EventCfg.Voice ? "on (" + EventCfg.VoiceRange.ToString("0") + " m)" : "off on this server") + ", key " + CrowdPlugin.CfgVoiceKey.Value
                + (CrowdPlugin.CfgVoiceOpenMic.Value ? " (open mic)" : "") + ", steam " + (SteamOk() ? "ok" : "missing") + " " + SteamState
                + ", sent " + Sent + " (" + (SentBytes / 1024) + " KB), received " + Recv + " (" + (RecvBytes / 1024) + " KB), speaking now " + active
                + ", underruns " + Underruns + ", decode errors " + DecodeErrors + (EventNet.GroupName.Length > 0 ? ", group " + EventNet.GroupName : "");
        }

        // ------------------------------------------------------------------------------------- Anzeige
        private GUIStyle m_style, m_small;
        private void OnGUI()
        {
            if (CrowdDirector.Clean) return;
            if (m_style == null)
            {
                m_style = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
                m_small = new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            }
            float now = Time.unscaledTime;
            // eigenes Mikro
            if (Talking || Broadcasting || s_testTalking)
            {
                m_style.normal.textColor = Broadcasting ? new Color(1f, 0.75f, 0.3f) : new Color(0.4f, 1f, 0.5f);
                GUI.Label(new Rect(20, Screen.height - 170, 600, 24), Broadcasting ? "● ANNOUNCING TO EVERYONE" : (EventNet.GroupName.Length > 0 ? "● talking (group " + EventNet.GroupName + " + nearby)" : "● talking"), m_style);
            }
            // wer gerade spricht (oben rechts)
            int row = 0;
            var cam = Camera.main;
            foreach (var s in s_streams.Values)
            {
                if (s.Uid == -1 && !Loopback) continue;
                if (now - s.LastAudible > 0.35f) continue;
                if (row < 8)
                {
                    m_style.normal.textColor = s.Broadcast ? new Color(1f, 0.75f, 0.3f) : s.Group ? new Color(0.5f, 0.8f, 1f) : new Color(0.4f, 1f, 0.5f);
                    GUI.Label(new Rect(Screen.width - 330, 120 + row * 22, 320, 22), "● " + (s.Name ?? "?") + (s.Group ? " (group)" : ""), m_style);
                    row++;
                }
                // Punkt ueber dem Kopf
                if (cam != null && s.Pl != null && !s.Broadcast)
                {
                    Vector3 hp = s.Pl.GetHeadPoint() + Vector3.up * 0.55f;
                    Vector3 sp = cam.WorldToScreenPoint(hp);
                    if (sp.z > 0f && sp.z < 45f)
                    {
                        m_small.normal.textColor = new Color(0.4f, 1f, 0.5f);
                        GUI.Label(new Rect(sp.x - 40, Screen.height - sp.y - 12, 80, 24), "●))", m_small);
                    }
                }
            }
        }
    }

    // Ein Sprecher: Ring-Puffer + AudioSource
    public class VoiceStream
    {
        private const int Len = 49152, Chunk = 2048;
        public long Uid;
        public string Name;
        public bool Broadcast, Group;
        public float LastPacket = -100f, LastAudible = -100f;
        public Player Pl;
        public Vector3 NetPos; public bool HasNetPos;
        public int Packets, Gaps;
        private int m_lastSeq = -1;

        private GameObject m_go;
        private AudioSource m_src;
        private AudioClip m_clip;
        private long m_written, m_read, m_zeroed;
        private int m_lastPos;
        private bool m_started;
        private float m_nextFind;
        private bool m_fx;
        // 11.12. (Spielertest 1: "abgehackt", "zu leise"): Pakete kommen alle ~80 ms (bei 15-30 FPS gebuendelt alle 1-2 Frames)
        // plus Netz-Schwankung. 120 ms Vorpuffer war zu knapp -> jede kleine Verspaetung = Stopp + neu vorpuffern = Loch.
        // Jetzt 200 ms Start, waechst bei Aussetzern bis 500 ms, bei kurzen Luecken mitten im Satz kein Stopp mehr.
        public const float JitterStartMs = 200f, JitterMinMs = 160f, JitterMaxMs = 500f;
        private float m_jitterMs = JitterStartMs, m_lastUnder, m_gain = 1f, m_agc = 1f, m_starvedAt = -1f;
        private static readonly float[] s_zero = new float[Chunk];
        private static float[] s_tmpA = new float[1], s_tmpB = new float[1];
        private static float[] s_zeroLen;
        private static readonly Dictionary<int, float[]> s_bufs = new Dictionary<int, float[]>();
        private static float[] Buf(int len)
        {
            if (s_bufs.TryGetValue(len, out var b)) return b;
            if (s_bufs.Count > 512) s_bufs.Clear();
            b = new float[len]; s_bufs[len] = b;
            return b;
        }

        public VoiceStream(long uid) { Uid = uid; }

        private void Ensure()
        {
            if (m_go != null) return;
            m_go = new GameObject("RustyVoice_" + Uid);
            UnityEngine.Object.DontDestroyOnLoad(m_go);
            m_src = m_go.AddComponent<AudioSource>();
            m_clip = AudioClip.Create("voice_" + Uid, Len, 1, VoiceChat.Rate, false);
            if (s_zeroLen == null || s_zeroLen.Length != Len) s_zeroLen = new float[Len];
            m_clip.SetData(s_zeroLen, 0);     // sicher still anfangen (ein gemeinsames Null-Feld statt jedes Mal ein neues)
            m_src.clip = m_clip; m_src.loop = true; m_src.playOnAwake = false;
            m_src.dopplerLevel = 0f; m_src.priority = 0; m_src.spread = 0f;
            m_src.rolloffMode = AudioRolloffMode.Linear;
            m_src.minDistance = 4f;
            m_src.maxDistance = Mathf.Max(10f, EventCfg.VoiceRange);
        }

        private void SetMode(bool broadcast, bool group)
        {
            Ensure();
            Broadcast = broadcast; Group = group;
            m_src.spatialBlend = broadcast || group || Uid == -1 ? 0f : 1f;
            if (broadcast && !m_fx)
            {
                // Lautsprecher-Klang: schmaler Frequenzbereich, etwas Kratzen, Echo, grosser Hall
                m_fx = true;
                // 11.12.: Test 1 "klingt wie ein Zug im Bahnhof", Woerter verschwammen im Hall -> kein Kratzen mehr, kurzes leises Echo,
                // kleinerer Raum. Bleibt erkennbar eine Durchsage, ist aber verstaendlich.
                var hp = m_go.AddComponent<AudioHighPassFilter>(); hp.cutoffFrequency = 250f; hp.highpassResonanceQ = 1f;
                var lp = m_go.AddComponent<AudioLowPassFilter>(); lp.cutoffFrequency = 5000f; lp.lowpassResonanceQ = 1f;
                var ec = m_go.AddComponent<AudioEchoFilter>(); ec.delay = 180f; ec.decayRatio = 0.2f; ec.wetMix = 0.16f; ec.dryMix = 1f;
                var rv = m_go.AddComponent<AudioReverbFilter>(); rv.reverbPreset = AudioReverbPreset.Hallway;
            }
            if (!broadcast && m_fx)
            {
                m_fx = false;
                foreach (var c in m_go.GetComponents<Behaviour>()) if (c is AudioHighPassFilter || c is AudioLowPassFilter || c is AudioDistortionFilter || c is AudioEchoFilter || c is AudioReverbFilter) UnityEngine.Object.Destroy(c);
            }
        }

        public void Receive(byte flags, int seq, Vector3 pos, byte[] data)
        {
            float now = Time.unscaledTime;
            bool broadcast = (flags & 1) != 0, group = (flags & 2) != 0;
            if (broadcast != Broadcast || group != Group || m_go == null) SetMode(broadcast, group);
            if (now - LastPacket > 1.5f) VoiceChat.Spurts++;
            LastPacket = now;
            Packets++;
            if (m_lastSeq >= 0 && seq != ((m_lastSeq + 1) & 0xFFFF) && Uid != -1) Gaps++;
            m_lastSeq = seq;
            if (!broadcast && !group) { NetPos = pos; HasNetPos = true; }
            int n = VoiceChat.Decode(data, out float[] pcm);
            if (n <= 0) return;
            // Begrenzer gegen Schreihaelse/uebersteuerte Mikros: zu laute Stuecke sofort leiser, danach langsam zurueck
            float peak = 0f;
            for (int i = 0; i < n; i++) { float a = pcm[i] < 0f ? -pcm[i] : pcm[i]; if (a > peak) peak = a; }
            // 11.12. "zu leise": Steam-Sprache kommt oft sehr leise an (keine Pegelanpassung). Leise Mikros langsam anheben (bis 3,5x,
            // Ziel Spitze ~0,55), aber nur bei echter Sprache (Rauschen unter 0,03 wird nicht hochgezogen).
            if (peak > 0.03f)
            {
                float agcWant = Mathf.Clamp(0.55f / peak, 1f, 3.5f);
                m_agc = agcWant < m_agc ? Mathf.Lerp(m_agc, agcWant, 0.5f) : Mathf.Min(agcWant, m_agc + 0.08f);
            }
            float peakA = peak * m_agc;
            float want = peakA > 0.8f ? 0.8f / peakA : 1f;
            m_gain = want < m_gain ? want : Mathf.Min(want, m_gain + 0.04f);
            float vol = Mathf.Clamp(CrowdPlugin.CfgVoiceVolume.Value, 0f, 3f) * (broadcast ? 1.15f : 1f) * m_gain * m_agc;
            Push(pcm, n, vol);
        }

        private void Push(float[] pcm, int n, float vol)
        {
            Ensure();
            if (Time.unscaledTime - m_lastUnder > 30f && m_jitterMs > JitterMinMs) { m_jitterMs = Mathf.Max(JitterMinMs, m_jitterMs * 0.92f); m_lastUnder = Time.unscaledTime; }
            int jitter = (int)(VoiceChat.Rate * m_jitterMs / 1000f);   // vorpuffern (200 ms, nach Aussetzern mehr)
            int maxLag = VoiceChat.Rate * 6 / 5;         // erst mehr als 1,2 s hinterher -> aufholen (vorher 0,5 s: schnitt Woerter ab)
            if (m_started && m_written - m_read > maxLag)
            {
                long target = m_written - jitter;
                m_src.timeSamples = (int)(target % Len); m_lastPos = m_src.timeSamples; m_read = target;
            }
            if (!m_started && m_written < m_read) m_written = m_read;
            // laeuft noch (kurzes Loch mitten im Satz, es wurde Stille gespielt): nicht neu starten, sondern ein Stueck vor der
            // Wiedergabe weiterschreiben -> kurze Pause statt Stopp + kompletter Neu-Vorpuffer
            // (nur wenn wirklich leergelaufen - sonst wuerde normale Schwankung kuenstliche Pausen einbauen)
            if (m_started && m_starvedAt >= 0f) { if (m_written < m_read + jitter / 2) m_written = m_read + jitter / 2; m_starvedAt = -1f; }
            int w = (int)(m_written % Len);
            int first = Math.Min(n, Len - w);
            // SetData braucht ein Feld in genau der passenden Laenge. Statt fuer jedes Paket ein neues anzulegen (Steam liefert wechselnde
            // Laengen -> Dauer-Muell fuer die Speicherbereinigung), die Felder je Laenge behalten.
            s_tmpA = Buf(first);
            for (int i = 0; i < first; i++) s_tmpA[i] = Mathf.Clamp(pcm[i] * vol, -1f, 1f);
            m_clip.SetData(s_tmpA, w);
            if (first < n)
            {
                int rest = n - first;
                s_tmpB = Buf(rest);
                for (int i = 0; i < rest; i++) s_tmpB[i] = Mathf.Clamp(pcm[first + i] * vol, -1f, 1f);
                m_clip.SetData(s_tmpB, 0);
            }
            m_written += n;
            LastAudible = Time.unscaledTime;
            if (!m_started && m_written - m_read >= jitter)
            {
                m_src.timeSamples = (int)(m_read % Len);
                m_lastPos = m_src.timeSamples;
                m_src.Play();
                m_started = true;
            }
        }

        public void Tick(float now)
        {
            if (m_src == null) return;
            if (m_started)
            {
                int pos = m_src.timeSamples;
                int adv = pos - m_lastPos; if (adv < 0) adv += Len;
                m_lastPos = pos;
                m_read += adv;
                if (m_read < m_written) LastAudible = now;
                // Gespieltes loeschen (in Stuecken, Ring ist ein Vielfaches davon)
                if (m_zeroed < m_read - Len) m_zeroed = (m_read - Len) / Chunk * Chunk;
                while (m_read - m_zeroed >= Chunk) { m_clip.SetData(s_zero, (int)(m_zeroed % Len)); m_zeroed += Chunk; }
                if (m_read >= m_written)
                {
                    if (now - LastPacket < 0.4f)
                    {
                        // Loch mitten im Satz: weiterlaufen (spielt Stille, der Ring ist hinter dem Geschriebenen geloescht),
                        // Puffer fuer die Zukunft vergroessern. Das naechste Paket wird kurz vor die Wiedergabe gelegt (Push).
                        if (m_starvedAt < 0f) { m_starvedAt = now; VoiceChat.Underruns++; m_jitterMs = Mathf.Min(JitterMaxMs, m_jitterMs * 1.35f); m_lastUnder = now; }
                        // nicht ueber den geloeschten Bereich hinaus in alte Daten laufen
                        if (m_read - m_written > Len - 2 * Chunk) { m_src.Stop(); m_started = false; m_read = m_written; m_starvedAt = -1f; }
                    }
                    else
                    {
                        // Satz zu Ende: anhalten, beim naechsten Paket neu vorpuffern
                        m_src.Stop(); m_started = false; m_starvedAt = -1f;
                        m_read = m_written;
                    }
                }
            }
            // Position: echte Figur, wenn geladen, sonst die Position vom Server
            if (!Broadcast && !Group && Uid != -1)
            {
                if ((Pl == null || !Pl) && now > m_nextFind) { m_nextFind = now + 1f; Pl = Find(Uid); }
                if (Pl != null && Pl) m_go.transform.position = Pl.GetHeadPoint();
                else if (HasNetPos) m_go.transform.position = Vector3.Lerp(m_go.transform.position, NetPos + Vector3.up * 1.6f, 0.2f);
                m_src.maxDistance = Mathf.Max(10f, EventCfg.VoiceRange);
            }
            else if (Camera.main != null) m_go.transform.position = Camera.main.transform.position;
        }

        private static Player Find(long uid)
        {
            foreach (var p in Player.GetAllPlayers())
            {
                if (p == null) continue;
                var nv = p.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid() && nv.GetZDO().GetOwner() == uid) return p;
            }
            return null;
        }

        public void Destroy()
        {
            if (m_go != null) UnityEngine.Object.Destroy(m_go);
            // der Ton-Puffer ist ein eigenes Unity-Objekt und verschwindet NICHT mit dem Spielobjekt (vorher blieb pro beendetem Sprecher einer liegen)
            if (m_clip != null) UnityEngine.Object.Destroy(m_clip);
            m_go = null; m_src = null; m_clip = null; m_started = false;
        }
    }
}
