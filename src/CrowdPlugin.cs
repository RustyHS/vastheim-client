using System;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Client-Mod fuer riesige Valheim-Server: andere Spieler werden je nach Entfernung
    // billiger dargestellt (Crowd-LOD), damit hunderte Wikinger im Bild bleiben koennen.
    // F8 schaltet die Optimierung im Spiel an/aus (zum Vergleichen).
    // Mit -crowdbench startet zusaetzlich der automatische Messlauf.
    [BepInPlugin("rusty.crowd", "Vastheim Client", "0.6.6")]
    public class CrowdPlugin : BaseUnityPlugin
    {
        public static CrowdPlugin Instance;
        public static ManualLogSource Log;
        public static bool Bench;

        public static ConfigEntry<bool> CfgEnabled;
        public static ConfigEntry<KeyCode> CfgToggleKey;
        public static ConfigEntry<bool> CfgShowStats;
        public static ConfigEntry<int> CfgFullCount;
        public static ConfigEntry<float> CfgFullDist;
        public static ConfigEntry<float> CfgMidDist;
        public static ConfigEntry<float> CfgFarDist;
        public static ConfigEntry<int> CfgBudget;
        public static ConfigEntry<string> CfgAnimMode;
        public static ConfigEntry<bool> CfgImpostor;
        public static ConfigEntry<float> CfgImpDist;
        public static ConfigEntry<int> CfgNameTags;
        public static ConfigEntry<float> CfgNameTagDist;
        public static ConfigEntry<int> CfgMapPins;
        public static ConfigEntry<string> CfgLowEnd;
        public static ConfigEntry<bool> CfgVoiceEnabled, CfgVoiceOpenMic;
        public static ConfigEntry<KeyCode> CfgVoiceKey, CfgAnnounceKey, CfgCinemaKey;
        public static ConfigEntry<float> CfgVoiceVolume;
        public static ConfigEntry<string> CfgVoiceMuted;
        public static string TestFlags = "";   // erster Startparameter, der mit -crowd anfaengt (Test-Werkzeuge) - leer bei normalen Spielern
        public static bool LowEnd;      // Sparmodus fuer schwache CPUs (wenige Kerne): kleinere Detail-Distanzen, weniger Animationen

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            CfgEnabled = Config.Bind("Crowd", "Enabled", true, "Draw other players simpler the further away they are (needed for big crowds)");
            CfgToggleKey = Config.Bind("Crowd", "ToggleKey", KeyCode.F8, "Key to toggle it in game");
            CfgVoiceEnabled = Config.Bind("Voice", "Enabled", true, "Proximity voice chat (only if the server has it on)");
            CfgVoiceKey = Config.Bind("Voice", "PushToTalkKey", KeyCode.B, "Hold to talk");
            CfgVoiceOpenMic = Config.Bind("Voice", "OpenMic", false, "Talk without holding a key (Steam detects when you speak)");
            CfgVoiceVolume = Config.Bind("Voice", "Volume", 1f, "Volume of other players (0-3)");
            CfgVoiceMuted = Config.Bind("Voice", "Muted", "", "Players you muted (comma separated, use /vmute name)");
            CfgAnnounceKey = Config.Bind("Admin", "AnnounceKey", KeyCode.H, "Admins: hold to talk to everyone on the server");
            CfgCinemaKey = Config.Bind("Admin", "CinemaKey", KeyCode.F6, "Admins: cinema mode (free camera, follow players, auto director)");
            CfgShowStats = Config.Bind("Crowd", "ShowStats", true, "Small info line top left (FPS, players on screen, detail levels)");
            CfgFullCount = Config.Bind("Tiers", "FullDetailPlayers", 16, "This many nearest players always stay fully detailed");
            CfgFullDist = Config.Bind("Tiers", "FullDetailDistance", 22f, "Full detail up to this distance (m)");
            CfgMidDist = Config.Bind("Tiers", "MidDistance", 55f, "Up to here: shadows on, animation 20 times per second");
            CfgFarDist = Config.Bind("Tiers", "FarDistance", 120f, "Beyond this, far players get the least animation time");
            CfgBudget = Config.Bind("Tiers", "AnimationBudget", 64, "This many far players get animated per frame (the rest wait a moment)");
            CfgAnimMode = Config.Bind("Tiers", "AnimationMode", "budget", "budget = own animation scheduler, toggle = let Unity do it");
            CfgImpostor = Config.Bind("Impostor", "Enabled", true, "Draw far players as pre-baked figures (saves a lot of performance)");
            CfgImpDist = Config.Bind("Impostor", "Distance", 30f, "Use impostors beyond this distance (m)");
            CfgNameTags = Config.Bind("NameTags", "MaxNameTags", 5, "Show at most this many name tags of other players");
            CfgNameTagDist = Config.Bind("NameTags", "MaxDistance", 15f, "Name tags only up to this distance (m)");
            CfgMapPins = Config.Bind("NameTags", "MaxMapPins", 40, "Show at most this many other players on the map (the nearest). 0 = all");
            CfgLowEnd = Config.Bind("Performance", "LowEndMode", "auto", "Low-end mode for weaker CPUs. auto = on with 4 or fewer CPU threads, on = always, off = never. Fewer fully animated players, shorter detail distances");
            {
                string le = CrowdBench.Arg("-crowd_lowend", "");
                string mode = le == "1" ? "on" : le == "0" ? "off" : (CfgLowEnd.Value ?? "auto").Trim().ToLowerInvariant();
                int threads = SystemInfo.processorCount;
                LowEnd = mode == "on" || (mode != "off" && threads <= 4);
                Log.LogInfo("Sparmodus: " + (LowEnd ? "AN" : "aus") + " (Einstellung " + mode + ", " + threads + " CPU-Threads)");
            }
            ImpostorSystem.NoInstancing = CrowdBench.Arg("-crowd_noinst", "0") == "1";
            {
                var iq = CrowdBench.Arg("-crowd_impq", "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                if (iq.Length >= 1) ImpostorSystem.QuantNear = float.Parse(iq[0], ci);
                if (iq.Length >= 2) ImpostorSystem.QuantFar = float.Parse(iq[1], ci);
                ImpostorSystem.CoarseSkin = CrowdBench.Arg("-crowd_impskin", "1") != "0";
                string isy = CrowdBench.Arg("-crowd_impsync", "");
                if (isy != "") ImpostorSystem.SyncDist = float.Parse(isy, ci);
                if (LowEnd) { ImpostorSystem.QuantNear = Math.Min(ImpostorSystem.QuantNear, 30f); if (ImpostorSystem.SyncDist > 0f) ImpostorSystem.SyncDist = Math.Min(ImpostorSystem.SyncDist, 40f); }
            }
            string am = CrowdBench.Arg("-crowd_animmode", "");
            if (am != "") CfgAnimMode.Value = am;
            string bu = CrowdBench.Arg("-crowd_budget", "");
            if (bu != "") CfgBudget.Value = int.Parse(bu);

            string[] args = Environment.GetCommandLineArgs();
            foreach (var a in args) if (a.StartsWith("-crowd", StringComparison.OrdinalIgnoreCase)) { TestFlags = a; break; }
            Bench = args.Any(a => a.Equals("-crowdbench", StringComparison.OrdinalIgnoreCase));

            var h = new Harmony("rusty.crowd");
            try { VastJoin.Init(Config, h); } catch (System.Exception e) { Log.LogWarning("Join-Button: " + e.Message); }
            h.PatchAll(typeof(LodPatches));
            NetLag.Init(h, CrowdBench.Arg("-crowd_netlag", ""));
            h.PatchAll(typeof(FixedGuardPatches));
            h.PatchAll(typeof(NetFixPatches));
            h.PatchAll(typeof(NamePatches));
            h.PatchAll(typeof(TriggerPatches));
            h.PatchAll(typeof(UpSyncPatch));
            h.PatchAll(typeof(GhostCreatePatch));
            try { h.PatchAll(typeof(FigureVisPatch)); } catch (System.Exception e) { Log.LogWarning("Gastgeber-Figur: " + e.Message); }
            try { h.PatchAll(typeof(SpectacleShotPatch)); } catch (System.Exception e) { Log.LogWarning("Pfeile auf den Drachen: " + e.Message); }
            try { h.PatchAll(typeof(CrowdWalkPatch)); } catch (System.Exception e) { Log.LogWarning("Regie laufen: " + e.Message); }
            try { h.PatchAll(typeof(SpectacleNoPvpPatch)); } catch (System.Exception e) { Log.LogWarning("Kampf ohne Spieler-Schaden: " + e.Message); }
            try { h.PatchAll(typeof(GhostHitPatch)); } catch (System.Exception e) { Log.LogWarning("Geister-Treffer: " + e.Message); }
            h.PatchAll(typeof(MapPinPatch));
            try { h.PatchAll(typeof(ChatCapPatch)); } catch (System.Exception e) { Log.LogWarning("ChatCap: " + e.Message); }
            try { h.PatchAll(typeof(BossScale.DropPatch)); h.PatchAll(typeof(BossScale.HurtPatch)); h.PatchAll(typeof(BossScale.DifficultyPatch)); }
            catch (System.Exception e) { Log.LogWarning("Boss-Skalierung: " + e.Message); }
            h.PatchAll(typeof(CrowdFindEnemyPatch));
            CrowdBase.Init(h);
            CrowdRagdolls.Init(h);
            CrowdTombs.Init(h);
            TrailMeshFix.Init(h);
            h.PatchAll(typeof(CrowdClosestPlayerPatch));
            h.PatchAll(typeof(CrowdAreaReadyPatch));
            try { h.PatchAll(typeof(TeleportGiveUpPatch)); } catch (System.Exception e) { Log.LogWarning("Teleport-Notbremse: " + e.Message); }
            try { h.PatchAll(typeof(ClanUiPatches)); } catch (System.Exception e) { Log.LogWarning("Clan-Menue: " + e.Message); }
            try { h.PatchAll(typeof(ClanMap)); } catch (System.Exception e) { Log.LogWarning("Clan-Karte: " + e.Message); }
            if (Bench)
            {
                Application.runInBackground = true;
                h.PatchAll(typeof(BenchPatches));
                h.PatchAll(typeof(PhaseTimer));
                if (CrowdBench.Arg("-crowd_probe", "1") != "0")
                {
                    ScriptProbe.Install(h);
                    string pm = CrowdBench.Arg("-crowd_probe_methods", "");
                    if (pm != "") ScriptProbe.InstallNamed(h, pm.Split(','));
                    Logger.LogInfo("Skript-Messung: " + ScriptProbe.Patched + " Methoden");
                }
            }

            if (!Bench)
            {
                string pm2 = CrowdBench.Arg("-crowd_probe_methods", "");
                // "all" = wie im Messlauf alle Update/LateUpdate/FixedUpdate-Methoden der Spiel-Skripte messen (zeigt, welche Skripte in einem Szenario die Zeit fressen)
                if (pm2 == "all") { ScriptProbe.Install(h); Logger.LogInfo("Skript-Messung (alle): " + ScriptProbe.Patched + " Methoden"); }
                else if (pm2 != "") { ScriptProbe.InstallNamed(h, pm2.Split(',')); Logger.LogInfo("Skript-Messung (gezielt): " + ScriptProbe.Patched + " Methoden"); }
            }

            var go = new GameObject("RustyCrowd");
            DontDestroyOnLoad(go);
            go.AddComponent<CrowdLod>();
            go.AddComponent<CrowdBaseRunner>();
            go.AddComponent<CrowdLodLate>();
            go.AddComponent<CrowdMountLate>();
            go.AddComponent<LoadWatch>();
            go.AddComponent<TeamDots>();
            go.AddComponent<RingView>();
            CrowdSleepTest.Init(h);
            try { PieceBatch.Init(h); } catch (System.Exception e) { Logger.LogWarning("Gebaeude backen: " + e); }
            try { EventNet.Init(h); EventTest.Init(); } catch (System.Exception e) { Logger.LogWarning("Event-Teile: " + e); }
            if (int.TryParse(CrowdBench.Arg("-crowd_fpscap", "0"), out int fcap) && fcap > 0) { FpsCap.Cap = fcap; go.AddComponent<FpsCap>(); Logger.LogInfo("Bildrate begrenzt auf " + fcap); }
            if (Bench)
            {
                go.AddComponent<FrameStartProbe>();
                go.AddComponent<CrowdBench>();
            }
            CrowdPlay.On = !Bench && args.Any(a => a.Equals("-crowd_play", StringComparison.OrdinalIgnoreCase));
            if (CrowdPlay.On)
            {
                Application.runInBackground = true;
                h.PatchAll(typeof(CrowdPlayPatches));
                go.AddComponent<CrowdPlay>();
                if (CrowdBench.Arg("-crowd_director", "") != "")
                {
                    h.PatchAll(typeof(DirectorCamPatch));
                    go.AddComponent<CrowdDirector>();
                }
            }
            Logger.LogInfo("Rusty Crowd geladen. LOD " + (CfgEnabled.Value ? "an" : "aus") + ", Bench " + Bench);
        }
    }
}
