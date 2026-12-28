using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Video;

namespace RustyCrowd
{
    // 15.12.: Event-Show (Server: EvShow/BuildRush)
    //  - Leinwand: der Server sagt, wo sie steht ("RustyScreen"); Videos laufen darauf, synchron fuer alle (Startzeit = Server-Zeit).
    //    Wer weit weg ist oder die Leinwand nicht sieht, bekommt das Video zusaetzlich klein oben rechts.
    //  - Ansagen (TTS) in voller Qualitaet mit Lautsprecher-Hall (wie die Live-Durchsage), Text oben gross.
    //  - Medien werden beim Joinen im Hintergrund geladen (BepInEx\cache\vastheim_media), damit sie sofort laufen.
    //  - Bau-Rausch: in der Bau-Zone kostenlos bauen (alle Bauteile freigeschaltet, keine Werkbank noetig), ausserhalb normal.
    public class EventMedia : MonoBehaviour
    {
        public const int Proto = 3;      // 16.12.: 3 = Kill-Feed/Ansagen ("RustyFeat")
        private class Item { public char Kind; public string Name = "", Url = "", File = ""; public float Secs; public AudioClip Clip; public bool Ready, Loading, Failed; }
        private static readonly Dictionary<string, Item> s_items = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        private static EventMedia I;
        public static int Loaded, Failed, Plays;
        private static CultureInfo CI => CultureInfo.InvariantCulture;
        private static string Dir => Path.Combine(Paths.CachePath, "vastheim_media");

        // Leinwand
        private static bool s_scrOn; private static Vector3 s_scrPos; private static float s_scrYaw, s_scrW = 9.6f, s_scrH = 5.4f;
        private GameObject m_screen; private VideoPlayer m_vp; private RenderTexture m_rt;
        private AudioSource m_vidAudio, m_tts; private GameObject m_ttsGo;
        // laufende Wiedergabe
        private char m_kind; private string m_name = "", m_title = "", m_text = ""; private double m_t0; private float m_secs; private bool m_started, m_prepared, m_shown;
        public static string State = "";

        public static void Init(GameObject go) { if (I == null) I = go.AddComponent<EventMedia>(); }

        // ---------------------------------------------------------------------------------------- vom Server
        public static void OnMedia(string list)
        {
            int n = 0;
            foreach (var line in (list ?? "").Split('\n'))
            {
                var f = line.Split('|'); if (f.Length < 4 || f[0].Length == 0 || !WebUrl(f[2])) continue;
                string name = f[1], url = f[2];
                if (s_items.TryGetValue(name, out var old) && old.Url == url) continue;
                var it = new Item { Kind = f[0][0], Name = name, Url = url };
                float.TryParse(f[3], NumberStyles.Float, CI, out it.Secs);
                s_items[name] = it; n++;
            }
            CrowdPlugin.Log.LogInfo("Event-Medien: " + s_items.Count + " bekannt (" + n + " neu), lade im Hintergrund");
            if (I != null) I.StartCoroutine(I.LoadAll());
        }
        public static void OnScreen(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "off") { s_scrOn = false; if (I != null) I.UpdateScreen(); CrowdPlugin.Log.LogInfo("Leinwand: aus"); return; }
            var f = s.Split(' ');
            try
            {
                s_scrPos = new Vector3(float.Parse(f[0], CI), float.Parse(f[1], CI), float.Parse(f[2], CI));
                s_scrYaw = float.Parse(f[3], CI); s_scrW = float.Parse(f[4], CI); s_scrH = float.Parse(f[5], CI); s_scrOn = true;
                CrowdPlugin.Log.LogInfo("Leinwand: " + s_scrPos.ToString("0") + " Richtung " + s_scrYaw.ToString("0") + ", " + s_scrW + " x " + s_scrH + " m");
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Leinwand: " + e.Message); }
            if (I != null) I.UpdateScreen();
        }
        public static void OnPlay(string s)
        {
            if (I == null) return;
            var f = (s ?? "").Split('|'); if (f.Length < 4) return;
            I.Begin(f[0][0], f[1], double.Parse(f[2], CI), float.Parse(f[3], CI), f.Length > 4 ? f[4] : "", f.Length > 5 ? f[5] : "");
        }
        public static void Disconnected()
        {
            s_scrOn = false;
            if (I != null) { I.StopAll(); I.UpdateScreen(); }
        }

        // ---------------------------------------------------------------------------------------- Laden
        private static string FileFor(Item it)
        {
            // name and url come from the server: only plain characters and media file types, so nothing can end up outside this folder
            string ext = Path.GetExtension(new Uri(it.Url).AbsolutePath).ToLowerInvariant(); if (Array.IndexOf(Types, ext) < 0) ext = it.Kind == 'v' ? ".mp4" : ".ogg";
            var n = new System.Text.StringBuilder(); foreach (char c in it.Name) if (n.Length < 60) n.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return Path.Combine(Dir, n + "_" + ((uint)it.Url.GetHashCode()).ToString("x8") + ext);
        }
        private static readonly string[] Types = { ".mp4", ".webm", ".ogg", ".mp3", ".wav", ".jpg", ".png" };
        private static bool WebUrl(string url) { return Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp); }
        private IEnumerator LoadAll()
        {
            try { Directory.CreateDirectory(Dir); } catch { }
            foreach (var it in new List<Item>(s_items.Values))
            {
                if (it.Ready || it.Loading) continue;
                yield return LoadOne(it);
            }
        }
        private IEnumerator LoadOne(Item it)
        {
            it.Loading = true; it.File = FileFor(it);
            if (!File.Exists(it.File) || new FileInfo(it.File).Length < 1000)
            {
                var rq = UnityWebRequest.Get(it.Url); rq.timeout = 300;
                yield return rq.SendWebRequest();
                if (rq.result != UnityWebRequest.Result.Success) { it.Failed = true; it.Loading = false; Failed++; CrowdPlugin.Log.LogWarning("Event-Medien: " + it.Name + " nicht geladen: " + rq.error); yield break; }
                try { File.WriteAllBytes(it.File + ".tmp", rq.downloadHandler.data); if (File.Exists(it.File)) File.Delete(it.File); File.Move(it.File + ".tmp", it.File); }
                catch (Exception e) { it.Failed = true; it.Loading = false; CrowdPlugin.Log.LogWarning("Event-Medien: " + it.Name + " speichern: " + e.Message); yield break; }
            }
            if (it.Kind == 'a')
            {
                var at = it.File.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? AudioType.MPEG : it.File.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? AudioType.WAV : AudioType.OGGVORBIS;
                var aq = UnityWebRequestMultimedia.GetAudioClip(new Uri(it.File).AbsoluteUri, at);
                yield return aq.SendWebRequest();
                if (aq.result != UnityWebRequest.Result.Success) { it.Failed = true; it.Loading = false; Failed++; CrowdPlugin.Log.LogWarning("Event-Medien: " + it.Name + " Ton: " + aq.error); yield break; }
                it.Clip = DownloadHandlerAudioClip.GetContent(aq);
            }
            it.Ready = true; it.Loading = false; Loaded++;
            CrowdPlugin.Log.LogInfo("Event-Medien: " + it.Name + " bereit (" + new FileInfo(it.File).Length / 1024 + " KB)");
        }

        // ---------------------------------------------------------------------------------------- Abspielen
        private void Begin(char kind, string name, double t0, float secs, string title, string text)
        {
            StopAll();
            m_kind = kind; m_name = name; m_t0 = t0; m_secs = secs; m_title = title; m_text = text; m_started = false; m_prepared = false; m_shown = false;
            Plays++;
            s_items.TryGetValue(name, out var it);
            CrowdPlugin.Log.LogInfo("Event-Show: " + (kind == 'v' ? "Video " : "Ansage ") + name + " in " + (t0 - Now()).ToString("0.0") + " s (" + (it != null ? (it.Ready ? "geladen" : it.Failed ? "Laden fehlgeschlagen" : "laedt noch") : "unbekannt") + ")");
            if (title.Length > 0 || text.Length > 0) Announcer.Show(title.Length > 0 ? title : "ANNOUNCEMENT", text, Mathf.Clamp(secs + 2f, 4f, 40f), kind == 'a');
            if (kind == 'v') PrepareVideo(it);
            else if (it != null && !it.Ready && !it.Loading) StartCoroutine(LoadOne(it));
        }
        private static double Now() => ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0.0;
        private void StopAll()
        {
            if (m_vp != null) { try { m_vp.Stop(); } catch { } }
            if (m_tts != null) m_tts.Stop();
            m_name = ""; m_kind = '\0'; State = "";
            UpdateScreen();
        }
        private void EnsureVideo()
        {
            if (m_vp != null) return;
            var go = new GameObject("VastheimVideo"); DontDestroyOnLoad(go);
            m_vidAudio = go.AddComponent<AudioSource>(); m_vidAudio.spatialBlend = 0f; m_vidAudio.playOnAwake = false; m_vidAudio.bypassReverbZones = true;
            m_vp = go.AddComponent<VideoPlayer>();
            m_vp.playOnAwake = false; m_vp.isLooping = false; m_vp.skipOnDrop = true; m_vp.waitForFirstFrame = true;
            // ohne Alpha-Kanal: das Video schreibt Alpha 0 -> sonst waere die Leinwand durchsichtig
            var fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float) ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.RGB565;
            m_rt = new RenderTexture(1280, 720, 0, fmt); m_rt.Create();
            m_vp.renderMode = VideoRenderMode.RenderTexture; m_vp.targetTexture = m_rt;
            m_vp.audioOutputMode = VideoAudioOutputMode.AudioSource; m_vp.controlledAudioTrackCount = 1; m_vp.EnableAudioTrack(0, true); m_vp.SetTargetAudioSource(0, m_vidAudio);
            m_vp.source = VideoSource.Url;
            m_vp.prepareCompleted += vp => { m_prepared = true; CrowdPlugin.Log.LogInfo("Video: bereit (" + vp.width + "x" + vp.height + ", " + vp.length.ToString("0.0") + " s)"); };
            m_vp.errorReceived += (vp, msg) => { CrowdPlugin.Log.LogWarning("Video: " + msg); State = "error " + msg; };
        }
        private void PrepareVideo(Item it)
        {
            if (it == null) return;
            EnsureVideo();
            string url = it.Ready && File.Exists(it.File) ? new Uri(it.File).AbsoluteUri : it.Url;
            m_vp.url = url; m_prepared = false; m_vp.Prepare();
            ClearRt();
        }
        private void ClearRt() { if (m_rt == null) return; var prev = RenderTexture.active; RenderTexture.active = m_rt; GL.Clear(true, true, Color.black); RenderTexture.active = prev; }
        private float Vol => Mathf.Clamp(CrowdPlugin.CfgVoiceVolume.Value, 0f, 3f);
        // 16.12.: kurze Ansager-Stimme (First Blood usw.) sofort abspielen, eigene Quelle (laeuft parallel zu Durchsagen)
        private AudioSource m_call;
        public static bool PlayCallout(string name)
        {
            if (I == null || !s_items.TryGetValue(name, out var it) || !it.Ready || it.Clip == null) return false;
            if (I.m_call == null)
            {
                var go = new GameObject("VastheimCallout"); DontDestroyOnLoad(go);
                I.m_call = go.AddComponent<AudioSource>(); I.m_call.spatialBlend = 0f; I.m_call.playOnAwake = false; I.m_call.bypassReverbZones = true;
                var ec = go.AddComponent<AudioEchoFilter>(); ec.delay = 140f; ec.decayRatio = 0.18f; ec.wetMix = 0.12f; ec.dryMix = 1f;
                var rv = go.AddComponent<AudioReverbFilter>(); rv.reverbPreset = AudioReverbPreset.Arena; rv.dryLevel = 0f; rv.room = -1400f;
            }
            I.m_call.Stop(); I.m_call.clip = it.Clip; I.m_call.volume = 0.95f * I.Vol; I.m_call.Play();
            return true;
        }
        private void EnsureTts()
        {
            if (m_tts != null) return;
            m_ttsGo = new GameObject("VastheimAnnouncer"); DontDestroyOnLoad(m_ttsGo);
            m_tts = m_ttsGo.AddComponent<AudioSource>(); m_tts.spatialBlend = 0f; m_tts.playOnAwake = false; m_tts.bypassReverbZones = true;
            // wie die Live-Durchsage: Lautsprecher-Klang, kurzes Echo, Hall
            var hp = m_ttsGo.AddComponent<AudioHighPassFilter>(); hp.cutoffFrequency = 180f;
            var lp = m_ttsGo.AddComponent<AudioLowPassFilter>(); lp.cutoffFrequency = 7000f;
            var ec = m_ttsGo.AddComponent<AudioEchoFilter>(); ec.delay = 180f; ec.decayRatio = 0.2f; ec.wetMix = 0.14f; ec.dryMix = 1f;
            var rv = m_ttsGo.AddComponent<AudioReverbFilter>(); rv.reverbPreset = AudioReverbPreset.Hallway;
        }

        private void Update()
        {
            try { FreeBuildTick(); } catch { }
            if (m_name.Length == 0) return;
            double now = Now(); double el = now - m_t0;
            if (el > m_secs + 1.5) { CrowdPlugin.Log.LogInfo("Event-Show: " + m_name + " fertig"); StopAll(); return; }
            if (m_kind == 'a')
            {
                if (m_started || el < 0) return;
                if (!s_items.TryGetValue(m_name, out var it) || !it.Ready || it.Clip == null) return;      // laedt noch: einsteigen, sobald da
                EnsureTts();
                m_tts.clip = it.Clip; m_tts.volume = 0.9f * Vol; m_tts.time = Mathf.Clamp((float)el, 0f, Mathf.Max(0f, it.Clip.length - 0.1f)); m_tts.Play();
                m_started = true; State = "tts " + m_name;
                CrowdPlugin.Log.LogInfo("Event-Show: Ansage " + m_name + " laeuft (" + it.Clip.length.ToString("0.0") + " s" + (el > 0.3 ? ", " + el.ToString("0.0") + " s spaeter eingestiegen" : "") + ")");
                return;
            }
            if (m_kind == 'v' && m_vp != null)
            {
                m_vidAudio.volume = 0.9f * Vol;
                if (!m_shown) { m_shown = true; UpdateScreen(); }
                if (!m_started && el >= 0 && m_prepared)
                {
                    if (el > 0.5) m_vp.time = el;
                    m_vp.Play(); m_started = true; State = "video " + m_name;
                    CrowdPlugin.Log.LogInfo("Event-Show: Video " + m_name + " laeuft" + (el > 0.5 ? " (" + el.ToString("0.0") + " s spaeter eingestiegen)" : ""));
                }
                // auseinandergelaufen (Ruckler/Laden): nachziehen
                if (m_started && m_vp.isPlaying && Math.Abs(m_vp.time - el) > 1.5 && el < m_secs - 2) m_vp.time = el;
            }
        }

        // ---------------------------------------------------------------------------------------- Leinwand
        // Leinwand als Welt-Canvas (Valheims UI rendert sicher; "Unlit/Texture" gibt es im Spiel nicht)
        private UnityEngine.UI.RawImage m_raw;
        private void UpdateScreen()
        {
            bool show = s_scrOn && m_kind == 'v' && m_name.Length > 0;
            if (!show) { if (m_screen != null) m_screen.SetActive(false); return; }
            if (m_screen == null)
            {
                m_screen = new GameObject("VastheimScreen"); DontDestroyOnLoad(m_screen);
                var canvas = m_screen.AddComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace; canvas.sortingOrder = 0;
                var b = new GameObject("Border"); b.transform.SetParent(m_screen.transform, false);
                var img = b.AddComponent<UnityEngine.UI.Image>(); img.color = new Color(0.02f, 0.02f, 0.02f, 1f); img.raycastTarget = false;
                var brt = b.GetComponent<RectTransform>(); brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one; brt.offsetMin = new Vector2(-24f, -24f); brt.offsetMax = new Vector2(24f, 24f);
                var v = new GameObject("Video"); v.transform.SetParent(m_screen.transform, false);
                m_raw = v.AddComponent<UnityEngine.UI.RawImage>(); m_raw.raycastTarget = false; m_raw.color = Color.white;
                var vrt = v.GetComponent<RectTransform>(); vrt.anchorMin = Vector2.zero; vrt.anchorMax = Vector2.one; vrt.offsetMin = Vector2.zero; vrt.offsetMax = Vector2.zero;
                CrowdPlugin.Log.LogInfo("Leinwand: Welt-Canvas angelegt");
            }
            EnsureVideo();
            m_raw.texture = m_rt;
            var rtf = m_screen.GetComponent<RectTransform>();
            rtf.sizeDelta = new Vector2(1000f, 1000f * s_scrH / Mathf.Max(0.1f, s_scrW));
            m_screen.transform.SetPositionAndRotation(s_scrPos, Quaternion.Euler(0f, s_scrYaw + 180f, 0f));      // Vorderseite schaut zum Publikum
            m_screen.transform.localScale = Vector3.one * (s_scrW / 1000f);
            m_screen.SetActive(true);
        }
        // weit weg oder Leinwand nicht im Bild: Video klein oben rechts
        private void OnGUI()
        {
            if (m_kind != 'v' || !m_started || m_rt == null || Event.current.type != EventType.Repaint) return;
            var cam = Utils.GetMainCamera(); bool pip = true;
            if (s_scrOn && cam != null)
            {
                Vector3 vp = cam.WorldToViewportPoint(s_scrPos);
                float d = Vector3.Distance(cam.transform.position, s_scrPos);
                pip = !(vp.z > 0f && vp.x > 0.05f && vp.x < 0.95f && vp.y > 0.05f && vp.y < 0.95f && d < Mathf.Max(70f, s_scrW * 7f));
            }
            if (!pip) return;
            float w = Screen.width * 0.3f, h = w * 9f / 16f, x = Screen.width - w - 16f, y = 16f;
            GUI.DrawTexture(new Rect(x - 3f, y - 3f, w + 6f, h + 6f), Texture2D.blackTexture);
            GUI.DrawTexture(new Rect(x, y, w, h), m_rt, ScaleMode.ScaleToFit, false);
        }

        // ---------------------------------------------------------------------------------------- Bau-Rausch
        public static string BuildFree = "";
        private static bool s_freeSet; private static float s_nextFree;
        private static readonly System.Reflection.FieldInfo f_noCost = AccessTools.Field(typeof(Player), "m_noPlacementCost");
        private static readonly System.Reflection.MethodInfo m_updPieces = AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList");
        private static void FreeBuildTick()
        {
            if (Time.unscaledTime < s_nextFree) return; s_nextFree = Time.unscaledTime + 0.5f;
            var p = Player.m_localPlayer; if (p == null || f_noCost == null) { s_freeSet = false; return; }
            bool want = false;
            if (BuildFree.Length > 0)
            {
                var f = BuildFree.Split(' ');
                if (f.Length >= 3 && float.TryParse(f[0], NumberStyles.Float, CI, out float x) && float.TryParse(f[1], NumberStyles.Float, CI, out float z) && float.TryParse(f[2], NumberStyles.Float, CI, out float r))
                { float dx = p.transform.position.x - x, dz = p.transform.position.z - z; want = dx * dx + dz * dz <= r * r; }
            }
            bool cur = (bool)f_noCost.GetValue(p);
            if (want && !cur) { f_noCost.SetValue(p, true); s_freeSet = true; try { m_updPieces?.Invoke(p, null); } catch { } MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, "BUILD RUSH\nfree building here - place as many pieces as you can!"); CrowdPlugin.Log.LogInfo("Bau-Rausch: kostenlos bauen an"); }
            else if (!want && cur && s_freeSet) { f_noCost.SetValue(p, false); s_freeSet = false; try { m_updPieces?.Invoke(p, null); } catch { } CrowdPlugin.Log.LogInfo("Bau-Rausch: kostenlos bauen aus"); }
        }
    }
}
