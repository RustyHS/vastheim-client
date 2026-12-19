using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace RustyCrowd
{
    // Spieltest zum Selberspielen (-crowd_play): eigene Testfigur, Gottmodus (keine Monster), Testliste auf F10.
    // "Hinbringen" stellt die Bots passend auf (Steuerdatei des Bot-Starters), "Passt"/"Problem" speichert
    // das Urteil zusammen mit den gemessenen FPS in results\spieltest_<zeit>.md.
    public class CrowdPlay : MonoBehaviour
    {
        public static bool On;
        public static bool Open;
        public static bool Auto;          // Selbsttest: keine Eingaben annehmen (Fenster liegt im Hintergrund)

        private enum Setup { None, Hill, Battle, Ring, Mobs, Build, Explore, JoinStorm, Logout, Life, Dungeon, Death, Chat, Dig, Ship, Map, Valk, MegaBase, Raid, Spawn, Chaos, SpawnPvp, Farm, Siege, Forest, Magic, Fire, Portals, Capital, Vehicles, Naval, Boss, Graves, HitMe, Chaos2, Grief, Apocalypse, BigSiege }

        private class Test
        {
            public string Name, Hint, Label;      // Label: Show-Abschnitt (Spieltest Event-Show, -crowd_play_show)
            public Setup Kind;
            public string Result = "", Note = "";
            public string Stats = "";
        }

        private readonly List<Test> m_tests = new List<Test>
        {
            new Test { Name = "Horde ueber den Huegel (mit Lox-Reitern)", Kind = Setup.Hill,
                Hint = "Du wirst auf einen freien Huegel gebracht, Baeume im Laufweg werden weggeraeumt. Nach ~10 s kommt die Horde ueber die Kuppe und rennt links und rechts an dir vorbei. Tipp: vorher 1000 Bots waehlen." },
            new Test { Name = "Schlacht mittendrin", Kind = Setup.Battle,
                Hint = "Flache Wiese, Platz wird freigeraeumt. Eine Armee steht direkt um dich herum, die andere ~80 m vor dir. Nach ~8 s stuermen beide los und prallen ~45 m vor dir aufeinander - du bist mittendrin. Mitlaufen, umschauen, auf Ruckler achten." },
            new Test { Name = "Kampf gegen Trolle & Draugr", Kind = Setup.Mobs,
                Hint = "Flache Wiese, vor dir erscheinen 40 Mobs (Trolle, Draugr, Elite-Grauzwerge), die Bots umzingeln sie und kaempfen. Mobs greifen dich nicht an (Gottmodus). Dein PC rechnet die Mobs - das ist der haerteste Test fuer dich." },
            new Test { Name = "Mitten in der Menge laufen", Kind = Setup.Ring,
                Hint = "Freie Wiese, alle Bots laufen um dich herum durcheinander. Selbst durchlaufen, rennen, springen, Kamera drehen. Achte auf Ruckeln, Springen der Figuren, Ploppen." },
            new Test { Name = "Alle bauen", Kind = Setup.Build,
                Hint = "Flache Wiese, die Bots verteilen sich um dich und bauen alle 4 s ein Bauteil (wachsende Mauern). Durchlaufen, selbst bauen, schauen ob's ruckelt." },
            new Test { Name = "Ansturm: 900 joinen auf einmal", Kind = Setup.JoinStorm,
                Hint = "Erst gehen alle bis auf 100 raus, dann joinen 900 auf einmal um dich herum. Achte auf Ruckler, waehrend sie auftauchen (Aussehen wird gebaut)." },
            new Test { Name = "Massen-Logout: 800 gehen auf einmal", Kind = Setup.Logout,
                Hint = "Erst 1000 um dich, dann loggen 800 gleichzeitig aus. Achte auf Haenger/Ruckler." },
            new Test { Name = "Erkunden (Server-Last)", Kind = Setup.Explore,
                Hint = "Die Bots verteilen sich in 100 Gruppen ueber die Map und erzeugen dabei neue Gebiete (Baeume, Steine). Du siehst kaum Bots - hier geht's darum, ob DEIN Spiel dabei ruckelt. Einfach rumlaufen." },
            new Test { Name = "Aussehen / Animation", Kind = Setup.None,
                Hint = "Nah und fern anschauen: sehen die Figuren normal aus (Ausruestung, Laufen, Zuschlagen, Reiter auf Lox)? Fehlt etwas oder flackert?" },
            new Test { Name = "Alle kaempfen und sammeln (Tiere, Effekte, Beute)", Kind = Setup.Life,
                Hint = "Wie mitten in der Menge, aber jeder Bot verhaelt sich wie ein voller Client: ihm gehoeren Tiere, die herumlaufen und sterben, jeder Schlag erzeugt Effekte, Beute faellt und wird aufgehoben. Achte auf: laufen die Tiere fluessig, ruckelt das Bild?" },
            new Test { Name = "Dungeon: 150 gehen in denselben Dungeon", Kind = Setup.Dungeon,
                Hint = "Du wirst zum naechsten Dungeon gebracht und hineingesetzt, 150 Bots kommen mit hinein. Achte auf: stehen die Figuren richtig im Raum (nicht im Boden, nicht weg), laeuft es fluessig?" },
            new Test { Name = "Sterben und wiederkommen (25 Tode pro Sekunde)", Kind = Setup.Death,
                Hint = "Alle Bots um dich herum; staendig sterben welche (Leiche, Grabstein) und kommen nach 10 s als neue Figur wieder. Achte auf: verschwinden die Toten sauber, tauchen sie wieder auf, bleiben Geisterfiguren stehen?" },
            new Test { Name = "Chat-Flut (15 Rufe und Pings pro Sekunde)", Kind = Setup.Chat,
                Hint = "Alle Bots um dich herum, staendig ruft oder pingt jemand. Achte auf Ruckler und ob der Chat benutzbar bleibt." },
            new Test { Name = "Alle graben (9 Gebiete aendern sich 5x pro Sekunde)", Kind = Setup.Dig,
                Hint = "Alle Bots um dich herum, in den 9 Gebieten um dich wird staendig gegraben/planiert (grosse Gelaende-Daten). Achte auf Ruckler." },
            new Test { Name = "Boote: 6 Schiffe mit je 8 Mann kreisen um dich", Kind = Setup.Ship,
                Hint = "Sechs Langschiffe fahren im Kreis um dich (ueber die Wiese - es geht nur um die Besatzung). Achte auf: stehen die Leute fest an Deck oder rutschen/schweben sie hinterher?" },
            new Test { Name = "Grosse Karte offen (1000 Spieler-Punkte)", Kind = Setup.Map,
                Hint = "Alle Bots um dich herum, die grosse Karte ist offen (jeder Bot zeigt seinen Standort). Rein- und rauszoomen, verschieben. Achte auf Ruckler." },
            new Test { Name = "Walkueren: 200 neue Spieler kommen an", Kind = Setup.Valk,
                Hint = "200 Bots werden wie neue Spieler von einer Walkuere eingeflogen (ca. 1 Minute). Du siehst hoechstens 16 fremde Walkueren gleichzeitig. Nach oben schauen. Achte auf Ruckler und haengende Walkueren." },
            new Test { Name = "Mega-Basis: 30.000 Bauteile um dich", Kind = Setup.MegaBase,
                Hint = "Um dich herum entsteht eine Stadt aus ~450 Holzhaeusern (30.000 Bauteile, dauert ~1 Minute). Dein PC ist Besitzer wie beim Basis-Bauer. Danach kurz Regen (Dach-Pruefung). Durchlaufen und auf Ruckler achten." },
            new Test { Name = "Raid: Basis wird eingerissen (Einsturz)", Kind = Setup.Raid,
                Hint = "Eine Stadt aus Holzhaeusern entsteht, dann werden 400 tragende Bodenplatten pro Sekunde zerschlagen - Waende und Decken stuerzen nach. Achte auf Ruckler." },
            new Test { Name = "Spawn-Gedraenge: 1000 dicht um dich (Event-Start)", Kind = Setup.Spawn,
                Hint = "Wie beim Event-Start an den Spawn-Steinen: alle 1000 stehen dicht gedraengt um dich, alle innerhalb von 30 m. Haertester Fall fuer die Detailstufen - fast alle sind nah. Umschauen, durchlaufen." },
            new Test { Name = "Event-Abend: alles gleichzeitig", Kind = Setup.Chaos,
                Hint = "Menge um dich und alles auf einmal: Tiere, Effekte und Beute, Bauen, Rufe und Pings, Tode und Wiederkommen, Schiffe. So sieht ein voller Event-Abend aus. Durchlaufen und auf Ruckler achten." },
            // Ideen aus dem Vastheim-Discord (Dez 2026)
            new Test { Name = "Spawn-Camping: 1000 dicht, 40 % kaempfen gegeneinander", Kind = Setup.SpawnPvp,
                Hint = "Wie Spawn-Gedraenge, aber 40 % der Bots schlagen auf ihre Nachbarn ein (PvP-Treffer), und staendig sterben welche und kommen am selben Ort wieder. Umschauen, durchlaufen." },
            new Test { Name = "Farmen: 300 gezaehmte Tiere + 4000 Feldpflanzen", Kind = Setup.Farm,
                Hint = "Um dich herum entstehen Felder (4000 Pflanzen) und 50 Gehege mit gezaehmten Tieren, dein PC ist Besitzer wie bei einer grossen Farm. 1000 Bots stehen drumherum. Durchlaufen und auf Ruckler achten." },
            new Test { Name = "Belagerung: Festung mit 15.000 Teilen, Mauern fallen, PvP", Kind = Setup.Siege,
                Hint = "Eine Festung aus Holzhaeusern, 1000 Angreifer dicht drin und drumherum, 40 % kaempfen, 120 tragende Teile pro Sekunde brechen weg, staendig Tode. Durchlaufen und auf Ruckler achten." },
            new Test { Name = "Holzfaeller: Wald faellt, Holz bleibt liegen", Kind = Setup.Forest,
                Hint = "Um dich herum waechst ein dichter Wald (400 Baeume), der Baum fuer Baum gefaellt wird. Staemme fallen, zerbrechen, das Holz bleibt liegen (Idee aus dem Discord). 1000 Bots stehen drumherum. Durchlaufen und auf Ruckler achten." },
            new Test { Name = "Magie-Schlacht: Feuerbaelle + Beschwoerungen in der Menge", Kind = Setup.Magic,
                Hint = "1000 dicht um dich, 30 % kaempfen, 40 Feuerbaelle pro Sekunde fliegen kreuz und quer und explodieren, 100 beschworene Skelette (Idee aus dem Discord). Durchlaufen und auf Ruckler achten." },
            // Ideen aus Reddit r/valheim (Dez 2026)
            new Test { Name = "Feuer: Holzstadt brennt, Feuer breitet sich aus", Kind = Setup.Fire,
                Hint = "Eine Holzstadt (8.000 Teile) um dich, 40 s lang faellt Glut auf die Daecher, danach breitet sich Valheims Feuer selbst aus. 1000 Bots drumherum. Durchlaufen und auf Ruckler achten." },
            new Test { Name = "Portale: 300 Portale, 200 heissen gleich", Kind = Setup.Portals,
                Hint = "300 Portale um dich, 200 davon heissen \"1\" (Reddit: was, wenn alle ihre Portale gleich nennen). Der Server muss sie paaren. Auf Ruckler achten." },
            new Test { Name = "Fahrzeuge: Karren, Rammen, Katapulte in der Menge", Kind = Setup.Vehicles,
                Hint = "40 Karren, 12 Rammboecke und 8 Katapulte mitten zwischen 1000 Bots, Karren und Rammen werden staendig angeschoben (Idee aus dem Discord). Dein PC ist Besitzer. Auf Ruckler achten." },
            new Test { Name = "Hauptstadt: 80.000 Bauteile an einem Ort", Kind = Setup.Capital,
                Hint = "Mehrere Clans bauen ihre Hauptstadt nebeneinander: 80.000 Bauteile um dich (dauert ein paar Minuten). Dein PC ist Besitzer von allem (schlimmster Fall). Durchlaufen und auf Ruckler achten." },
            new Test { Name = "Seeschlacht: Schiffe, Sturm, Geschosse, Schiffe brechen", Kind = Setup.Naval,
                Hint = "Discord-Idee: 30 Bot-Schiffe mit je 8 Mann kreisen, 40 eigene Schiffe liegen um dich und werden angeschoben, alle 3 s zerbricht eins, Gewitter, Feuerbaelle fliegen, 30 % PvP. Auf Ruckler achten." },
            new Test { Name = "Boss: Der Aeltere in der Menge (Beute + Staerke)", Kind = Setup.Boss,
                Hint = "Der Aeltere erscheint neben dir und wird mit festen Treffern totgeschlagen. Log zeigt Treffer bis zum Tod und die Beute (Vanilla: einer pro Spieler online, max 100). Mit Server -lt_bossnear/-lt_bossmax anders." },
            // 07.12. abends: Event mit PvP-Pflicht (neue Tests)
            new Test { Name = "Grabsteine bleiben liegen: Event-Abend im Zeitraffer (PvP-Tode am Spawn)", Kind = Setup.Graves,
                Hint = "1000 dicht um dich, 40 % kaempfen, 20 Tode pro Sekunde - und die Grabsteine bleiben liegen (wie im Event, wenn keiner sie leert). Nach 10 min liegen ~12.000 Grabsteine um dich. Log alle 30 s: FPS, Grabsteine, Speicher." },
            new Test { Name = "Du wirst angegriffen: 24 schlagen auf dich ein, 60 schiessen von weiter weg", Kind = Setup.HitMe,
                Hint = "1000 dicht um dich, 24 stehen im Kreis um dich und schlagen zu, 60 aus 10-30 m treffen dich wie mit Pfeilen (die sind bei dir meist nur Geister). Du bist im Gottmodus. Log: Treffer pro Sekunde, FPS." },
            new Test { Name = "Event-Abend komplett: alles + Grabsteine bleiben + Portal-Pendler + Angriffe auf dich", Kind = Setup.Chaos2,
                Hint = "Wie Event-Abend, dazu: Grabsteine bleiben liegen, 6 % pendeln alle 45 s per Portal zu 4 Basen 600 m weg und zurueck, 8 schlagen und 20 schiessen auf dich. Fuer den Dauerlauf." },
            new Test { Name = "Griefer: einer mauert die Spawn-Steine ein und graebt dort (veraenderter Client)", Kind = Setup.Grief,
                Hint = "Ein Bot schickt wie ein veraenderter Client 80 Mauerteile im Ring um die Spawn-Steine und 40 Gelaende-Aenderungen in die Schutzzone. Der Server soll sie ablehnen (Server-Log: Schutzzone). Bei dir passiert nichts." },
            new Test { Name = "Weltuntergang: Stadt brennt, Boss, Magie-Schlacht, Fahrzeuge, Menge, Tode, Pendler - alles auf einmal", Kind = Setup.Apocalypse,
                Hint = "Discord (Wycked): nicht nur einzeln, sondern alles gleichzeitig. Holzstadt brennt, der Aeltere steht in der Menge, Feuerbaelle + Skelette, Karren/Rammen/Katapulte, Tiere, Bauen, Rufe, Tode mit liegenbleibenden Grabsteinen, Pendler, Angriffe auf dich." },
            new Test { Name = "Grosse Belagerung: Festung, 60 Rammen schlagen zu, 40 Katapulte feuern, 1000 kaempfen", Kind = Setup.BigSiege,
                Hint = "Im Video versprochen (Killowatt): Festung mit 15.000 Teilen, davor 60 Rammboecke mit Brennstoff, die gegen die Mauern geschoben werden, dahinter 40 Katapulte mit echten Geschossen, 20 Karren. 1000 Bots, 40 % PvP, Tode. Dein PC ist Besitzer von allem." },
        };

        // Mobs fuer den Kampf-Test (dieser PC besitzt und rechnet sie, wie ein echter Spieler)
        private readonly List<Character> m_mobs = new List<Character>();
        private bool m_keepMobs;
        private Vector3 m_mobCenter; private float m_mobYaw, m_nextMob;
        private int m_mobSpawned;
        private static readonly string[] s_mobTypes = { "Troll", "Draugr", "Draugr", "Greydwarf_Elite", "Draugr_Elite", "Troll", "Draugr", "Greydwarf_Elite" };
        private const int MobCount = 40;
        private Coroutine m_setup;
        private string m_status = "";

        private string m_control, m_file;
        private bool m_prepped;
        private int m_active = -1;
        private readonly List<float> m_ft = new List<float>(16384);
        private readonly Queue<KeyValuePair<float, float>> m_recent = new Queue<KeyValuePair<float, float>>();
        private float m_fpsShow, m_worstShow, m_fpsAcc, m_fpsT;
        private int m_fpsN;
        private Rect m_win = new Rect(20, 70, 620, 10);
        private Vector2 m_scroll;
        private GUIStyle m_small, m_bold, m_hintStyle;
        private string m_msg = "";
        private float m_msgUntil;

        // 16.12.: Spieltest der Event-Show (-crowd_play_show): normale Spielfigur (kein Gottmodus), Testliste = Teile der Show,
        // "Hinbringen" springt die Show zu diesem Teil (ev show jump <Teil>), "Passt"/"Problem" wie immer
        public static bool ShowMode;
        private void Awake()
        {
            ShowMode = CrowdBench.Arg("-crowd_play_show", "") != "";
            if (ShowMode)
            {
                m_tests.Clear();
                m_tests.Add(new Test { Name = "Lobby und Begruessung an der Buehne", Label = "LOBBY", Hint = "Buehne 30 m, Leinwand 29 m, Begruessungsvideo, Feuerwerk, Geschenk (Yule-Muetze) vor die Fuesse. Achte auf: wirkt es gross genug, laeuft Video + Ton, Abendlicht, Fackeln." });
                // 18.12. abends: Ablauf wie die Event-Show n160 (Konvoi statt The Walls, Jarl-Duelle nach dem Raid)
                m_tests.Add(new Test { Name = "Iron Run (Konvoi gegen Angreifer)", Label = "THE IRON RUN", Hint = "Erst das Erklaervideo. Konvoi: Karren ankuppeln (E), den Fackeln nach zur eigenen Base ziehen, im Fackelkreis gibt dein Client automatisch ab - ein voller Karren daheim = Sieg. Angreifer: du wartest am Hinterhalt (zu frueh loslaufen = zurueck), er geht auf, wenn der Konvoi nah ist; Karren klauen und ins Versteck (Fackelkreis) ziehen. Achte auf: verstehst du sofort, was du tun sollst? Ist es zu leicht/zu schwer?" });
                m_tests.Add(new Test { Name = "Raid mit Schiffen", Label = "THE RAID", Hint = "Dorf auf einer Insel (bei vielen Spielern bis zu 3 Inseln gleichzeitig, je Insel andere Waffen). Angreifer am Ufer gegenueber mit Flotte. Ausruestung kommt direkt ins Inventar. Vorbereitung, dann Horn: Rueckenwind - rueber segeln, anlanden (erster an Land = Brueckenkopf, Respawn am Strand), Ward zerstoeren. Teste: Schiff steuern, Anlanden, Respawn." });
                m_tests.Add(new Test { Name = "Jarl-Duelle", Label = "JARL DUELS", Hint = "Die Jarls der groessten Clans kaempfen in der Mitte des Theaters, jedes Duell mit anderen Waffen, sonst kann niemand treffen. Achte auf: sieht man das gut vom Sitzplatz, Ansage, Feuerwerk beim Sieger." });
                m_tests.Add(new Test { Name = "Ragnarok", Label = "RAGNAROK", Hint = "Finale: Himmel wird blutrot, Moder steigt auf, Odin und sein Wolf kaempfen mit euch gegen den Drachen, alle bekommen einen Bogen. Danach Walhalla ueber der Leinwand - Walkueren tragen dich hinauf. Achte auf: ruckelt es, versteht man, was zu tun ist?" });
                m_tests.Add(new Test { Name = "Zeremonie", Label = "CEREMONY", Hint = "Oben in Walhalla (Odin dahinter): Bestenliste, Clan-Wertung, Kroenung (Sieger-Clan + bester Wikinger bekommen Lichtsaeule + Krone), Feuerwerk - dann bringen dich die Walkueren wieder runter." });
            }
            m_control = CrowdBench.Arg("-crowd_control", "");
            string outDir = CrowdBench.Arg("-crowd_out", "");
            if (outDir != "")
            {
                Directory.CreateDirectory(outDir);
                m_file = Path.Combine(outDir, "spieltest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".md");
            }
        }

        private void Update()
        {
            try { CrowdBase.Tick(); } catch { }
            float dt = Time.unscaledDeltaTime;
            float now = Time.unscaledTime;
            // Anzeige: FPS der letzten Sekunde, schlimmster Frame der letzten 5 s
            m_fpsAcc += dt; m_fpsN++;
            if (now - m_fpsT >= 1f) { m_fpsShow = m_fpsN / Mathf.Max(0.001f, m_fpsAcc); m_fpsAcc = 0f; m_fpsN = 0; m_fpsT = now; }
            m_recent.Enqueue(new KeyValuePair<float, float>(now, dt * 1000f));
            while (m_recent.Count > 0 && now - m_recent.Peek().Key > 5f) m_recent.Dequeue();
            if (Time.frameCount % 10 == 0) { float w = 0f; foreach (var kv in m_recent) if (kv.Value > w) w = kv.Value; m_worstShow = w; }
            if (m_active >= 0 && m_ft.Count < 200000) m_ft.Add(dt * 1000f);
            // Boote: direkt nach dem Setzen der Figuren messen (sonst misst man die Fahrt des Schiffs zwischen zwei Bildern mit)
            if (m_active >= 0 && m_tests[m_active].Kind == Setup.Ship) { if (CrowdLod.AfterDraw == null) CrowdLod.AfterDraw = () => { try { SampleShips(Time.unscaledTime); } catch { } }; }
            else if (CrowdLod.AfterDraw != null) { CrowdLod.AfterDraw = null; m_shipTs.Clear(); m_crew.Clear(); }

            var p = Player.m_localPlayer;
            if (!m_prepped && p != null && now > 3f)
            {
                if (!ShowMode)
                {
                    try
                    {
                        p.SetGodMode(true);      // keine Monster, kein Tod
                        p.SetGhostMode(true);
                    }
                    catch (Exception e) { CrowdPlugin.Log.LogWarning("Spieltest: Gottmodus: " + e.Message); }
                    Control("day");
                    try { if (EnvMan.instance != null) EnvMan.instance.SetForceEnvironment("Clear"); } catch { }
                }
                m_prepped = true;
                Auto = CrowdBench.Arg("-crowd_play_auto", "") != "";
                Open = !Auto;
                if (!Open) StartCoroutine(AutoRun(CrowdBench.Arg("-crowd_play_auto", ""), float.Parse(CrowdBench.Arg("-crowd_play_hold", "30"), CultureInfo.InvariantCulture)));
                Msg(ShowMode ? "Event-Show: laeuft von allein. F10 = Testliste (Teil ueberspringen/wiederholen, Passt/Problem)." : "Testliste: F10 auf/zu. Bei jedem Test auf \"Hinbringen\" - der Rest geht von allein.");
                if (ShowMode) Open = false;
                Save();
            }
            if (Input.GetKeyDown(KeyCode.F10) && !Auto) Open = !Open;
            if (Auto && now >= m_nextGuard)
            {
                // Selbsttest: Fenster klein und im Hintergrund halten, damit nichts auf seinem Bildschirm aufpoppt
                m_nextGuard = now + 2f;
                try
                {
                    int w = int.Parse(CrowdBench.Arg("-screen-width", "1280")), h = int.Parse(CrowdBench.Arg("-screen-height", "720"));
                    if (Screen.fullScreenMode != FullScreenMode.Windowed || Screen.width != w || Screen.height != h)
                    {
                        Screen.SetResolution(w, h, FullScreenMode.Windowed);
                        CrowdPlugin.Log.LogInfo("Autotest: Fenster zurueck auf " + w + "x" + h);
                    }
                    if (GetForegroundWindow() == GetActiveWindow() && GetActiveWindow() != IntPtr.Zero) { FocusBack(); CrowdPlugin.Log.LogInfo("Autotest: Fokus zurueckgegeben"); }
                }
                catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: Fenster: " + e.Message); }
            }
            try { TickMobs(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Spieltest: Mobs: " + e.Message); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private float m_nextGuard;
        private static void FocusBack()
        {
            try
            {
                IntPtr me = GetActiveWindow();
                if (me != IntPtr.Zero) SetWindowPos(me, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                if (long.TryParse(CrowdBench.Arg("-crowd_focus", ""), out long v) && v != 0) SetForegroundWindow(new IntPtr(v));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: Fokus: " + e.Message); }
        }

        private void Msg(string m) { m_msg = m; m_msgUntil = Time.unscaledTime + 6f; }

        // Selbsttest (-crowd_play_auto "0,1,2" -crowd_play_hold 30): jeden Test hinbringen, Bilder machen, Werte loggen, beenden
        // ---------------------------------------------------------------- Dungeon
        public static Vector3 DungeonSpot; public static bool InDungeonTest; private float m_dungeonSince = 1e9f;
        private IEnumerator DungeonRoutine(Test t)
        {
            var ci = CultureInfo.InvariantCulture;
            var p = Player.m_localPlayer;
            InDungeonTest = false;
            if (p == null || string.IsNullOrEmpty(m_control)) { Status(t.Name + ": keine Steuerdatei (Bot-Starter laeuft nicht?)"); yield break; }
            string file = Path.Combine(Path.GetDirectoryName(m_control), "dungeon.txt");
            try { if (File.Exists(file)) File.Delete(file); } catch { }
            Control("finddungeon " + F(p.transform.position.x) + " " + F(p.transform.position.z));
            Status(t.Name + ": suche naechsten Dungeon ...");
            float until = Time.unscaledTime + 25f; string txt = null;
            while (Time.unscaledTime < until)
            {
                try { if (File.Exists(file)) txt = File.ReadAllText(file); } catch { }
                if (!string.IsNullOrEmpty(txt)) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            var parts = (txt ?? "").Trim().Split(' ');
            if (parts.Length < 4) { Status(t.Name + ": kein Dungeon gefunden (" + (txt ?? "keine Antwort vom Bot-Starter") + ")"); yield break; }
            Vector3 loc = new Vector3(float.Parse(parts[1], ci), float.Parse(parts[2], ci), float.Parse(parts[3], ci));
            CrowdPlugin.Log.LogInfo("Spieltest: Dungeon " + parts[0] + " bei " + loc);
            Status(t.Name + ": " + parts[0] + " gefunden, Teleport zum Eingang ...");
            Vector3 outside = loc + new Vector3(7f, 0f, 7f);
            outside.y = (WorldGenerator.instance != null ? Mathf.Max(WorldGenerator.instance.GetHeight(outside.x, outside.z), 30f) : loc.y) + 2f;
            p.TeleportTo(outside, p.transform.rotation, true);
            until = Time.unscaledTime + 60f;
            yield return new WaitForSecondsRealtime(0.5f);
            while (Player.m_localPlayer != null && Player.m_localPlayer.IsTeleporting() && Time.unscaledTime < until) yield return null;
            // Innenraum wird mit dem Gebiet aufgebaut: auf den Ankunftspunkt hinter der Tuer warten (wie beim echten Betreten)
            Status(t.Name + ": warte auf den Innenraum ...");
            Vector3 dest = Vector3.zero; Quaternion rot = Quaternion.identity; bool have = false;
            var mGet = AccessTools.Method(typeof(Teleport), "GetTeleportPoint");
            until = Time.unscaledTime + 40f;
            while (!have && Time.unscaledTime < until)
            {
                yield return new WaitForSecondsRealtime(1f);
                float best = 120f * 120f;
                foreach (var tp in UnityEngine.Object.FindObjectsOfType<Teleport>())
                {
                    if (tp == null || tp.transform.position.y < 3000f) continue;
                    float dx = tp.transform.position.x - loc.x, dz = tp.transform.position.z - loc.z;
                    if (dx * dx + dz * dz > best) continue;
                    best = dx * dx + dz * dz;
                    try { dest = (Vector3)mGet.Invoke(tp, null); } catch { dest = tp.transform.position + tp.transform.forward * 2f + Vector3.up; }
                    rot = tp.transform.rotation; have = true;
                }
            }
            p = Player.m_localPlayer;
            if (p == null) yield break;
            try
            {
                // Diagnose: was ist vom Ort ueberhaupt da?
                var sb = new System.Text.StringBuilder();
                int nl = 0, nt = 0, ng = 0, np = 0;
                foreach (var l in UnityEngine.Object.FindObjectsOfType<Location>()) { if (Flat(l.transform.position - loc) < 200f) { nl++; if (nl <= 4) sb.Append(" Ort ").Append(l.name).Append(l.transform.position); } }
                foreach (var tp in UnityEngine.Object.FindObjectsOfType<Teleport>()) { if (Flat(tp.transform.position - loc) < 200f) { nt++; if (nt <= 6) sb.Append(" Tuer ").Append(tp.name).Append(tp.transform.position).Append(tp.m_targetPoint != null ? "->" + tp.m_targetPoint.transform.position : ""); } }
                foreach (var g in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>()) { if (Flat(g.transform.position - loc) < 200f) { ng++; if (ng <= 3) sb.Append(" Generator ").Append(g.transform.position); } }
                foreach (var lp in UnityEngine.Object.FindObjectsOfType<LocationProxy>()) { if (Flat(lp.transform.position - loc) < 200f) np++; }
                int trees = 0; foreach (var tb in UnityEngine.Object.FindObjectsOfType<TreeBase>()) if (Flat(tb.transform.position - loc) < 80f) trees++;
                CrowdPlugin.Log.LogInfo("Spieltest: Dungeon-Diagnose: Orte " + nl + ", Ort-Stellvertreter " + np + ", Tueren " + nt + ", Generatoren " + ng + ", Baeume <80 m " + trees + ":" + sb);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Spieltest: Dungeon-Diagnose: " + e.Message); }
            if (!have)
            {
                var zc = ZoneSystem.GetZonePos(ZoneSystem.GetZone(loc));
                dest = new Vector3(zc.x, loc.y + 5000f + 1f, zc.z);
                CrowdPlugin.Log.LogWarning("Spieltest: keine Dungeon-Tuer gefunden, nehme die Raummitte " + dest);
            }
            // Valheim lehnt einen Teleport ab, wenn der letzte keine 2 s her ist, und stellt den Spieler zurueck, wenn am Ziel noch
            // kein Boden steht. Beides ist hier schon passiert (der Test lief dann unbemerkt DRAUSSEN) -> wiederholen und pruefen.
            int tries = 0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                p = Player.m_localPlayer;
                if (p == null) yield break;
                float tu = Time.unscaledTime + 8f; bool started = false;
                while (!started && Time.unscaledTime < tu)
                {
                    started = p.TeleportTo(dest, rot, false);
                    tries++;
                    if (!started) yield return new WaitForSecondsRealtime(0.5f);
                }
                until = Time.unscaledTime + 30f;
                yield return new WaitForSecondsRealtime(0.5f);
                while (Player.m_localPlayer != null && Player.m_localPlayer.IsTeleporting() && Time.unscaledTime < until) yield return null;
                yield return new WaitForSecondsRealtime(2f);
                p = Player.m_localPlayer;
                if (p == null) yield break;
                if (p.transform.position.y > 3000f) break;
                CrowdPlugin.Log.LogWarning("Spieltest: Dungeon-Teleport Versuch " + (attempt + 1) + " hat nicht geklappt (stehe bei " + p.transform.position + ", gestartet: " + started + ") - noch einmal");
                yield return new WaitForSecondsRealtime(2.5f);
            }
            DungeonSpot = p.transform.position; InDungeonTest = true;
            bool inside = DungeonSpot.y > 3000f;
            CrowdPlugin.Log.LogInfo("Spieltest: " + (inside ? "im Dungeon" : "NICHT IM DUNGEON (Test ungueltig)") + " bei " + DungeonSpot + " (Tuer gefunden: " + have + ", am Boden: " + p.IsOnGround() + ", Teleport-Versuche: " + tries + ")");
            Control("dungeon " + CrowdBench.Arg("-crowd_dungeon_n", "150") + " 4.5 " + F(DungeonSpot.x) + " " + DungeonSpot.y.ToString("0.00", ci) + " " + F(DungeonSpot.z));
            Status(t.Name + ": du bist drin, die Bots kommen zu dir in den Raum.");
        }

        // Stehen die anderen im Dungeon auf meiner Hoehe? (vor dem Fix standen alle auf 655 m: die Hoehe passte nicht ins Datenformat)
        private string DungeonStats()
        {
            var me = Player.m_localPlayer; var lod = CrowdLod.I;
            if (me == null || lod == null || me.transform.position.y < 3000f) return "";
            Vector3 mp = me.transform.position;
            int inRoom = 0, wrong = 0, netRoom = 0, netWrong = 0; float worst = 0f;
            foreach (var q in lod.AllPositions())
            {
                float dx = q.x - mp.x, dz = q.z - mp.z;
                if (dx * dx + dz * dz > 15f * 15f) continue;
                float dy = Mathf.Abs(q.y - mp.y);
                if (dy < 4f) inRoom++; else { wrong++; if (dy > worst) worst = dy; }
            }
            float tn = Time.time;
            foreach (var c in CrowdNetClient.States.Values)
            {
                if (tn - c.Time > 8f) continue;
                float dx = c.Pos.x - mp.x, dz = c.Pos.z - mp.z;
                if (dx * dx + dz * dz > 15f * 15f) continue;
                if (Mathf.Abs(c.Pos.y - mp.y) < 4f) netRoom++; else netWrong++;
            }
            if (Time.time - m_dungeonSince < 0f) m_dungeonSince = Time.time;
            return ", Dungeon (ich auf " + mp.y.ToString("0.0", CultureInfo.InvariantCulture) + " m): gezeichnet im Raum " + inRoom + ", falsche Hoehe " + wrong
                + (wrong > 0 ? " (bis " + worst.ToString("0", CultureInfo.InvariantCulture) + " m daneben)" : "") + "; laut Netz im Raum " + netRoom + ", falsche Hoehe " + netWrong;
        }

        // ---------------------------------------------------------------- Objekte fremder Clients (Tiere, Effekte, Beute der Bots)
        private class Foreign { public ZDO Z; public uint Rev; public float Last; public bool Seen; }
        private readonly Dictionary<ZDOID, Foreign> m_foreign = new Dictionary<ZDOID, Foreign>();
        private readonly List<float> m_foreignGaps = new List<float>();
        private readonly List<ZDOID> m_foreignDead = new List<ZDOID>();
        private float m_foreignScan; private int m_foreignMobs, m_foreignNear, m_foreignFx, m_foreignDrops;
        private static readonly System.Reflection.FieldInfo f_instances = AccessTools.Field(typeof(ZNetScene), "m_instances");
        private void TickForeign()
        {
            var me = Player.m_localPlayer;
            if (me == null || ZNetScene.instance == null) return;
            float now = Time.time;
            if (now >= m_foreignScan)
            {
                m_foreignScan = now + 1f;
                var inst = f_instances.GetValue(ZNetScene.instance) as Dictionary<ZDO, ZNetView>;
                int mobs = 0, near = 0, fx = 0, drops = 0; Vector3 mp = me.transform.position;
                foreach (var f in m_foreign.Values) f.Seen = false;
                if (inst != null) foreach (var kv in inst)
                {
                    var z = kv.Key; var v = kv.Value;
                    if (z == null || v == null || !CrowdScenes.IsBotUid(z.m_uid.UserID)) continue;
                    if (v.GetComponent<Character>() != null)
                    {
                        if (v.GetComponent<Player>() != null) continue;
                        mobs++;
                        if ((v.transform.position - mp).sqrMagnitude < 40f * 40f) near++;
                        if (!m_foreign.TryGetValue(z.m_uid, out var f)) { f = new Foreign { Z = z, Rev = z.DataRevision, Last = now }; m_foreign[z.m_uid] = f; }
                        f.Seen = true;
                    }
                    else if (v.GetComponent<ItemDrop>() != null) drops++;
                    else if (v.GetComponent<Piece>() == null) fx++;
                }
                m_foreignDead.Clear();
                foreach (var kv in m_foreign) if (!kv.Value.Seen) m_foreignDead.Add(kv.Key);
                foreach (var k in m_foreignDead) m_foreign.Remove(k);
                m_foreignMobs = mobs; m_foreignNear = near; m_foreignFx = fx; m_foreignDrops = drops;
            }
            foreach (var f in m_foreign.Values)
            {
                uint r = f.Z.DataRevision;
                if (r == f.Rev) continue;
                float gap = now - f.Last; f.Rev = r; f.Last = now;
                if (gap < 2.5f && m_foreignGaps.Count < 50000) m_foreignGaps.Add(gap);      // stehende Tiere melden sich nur alle 3 s -> zaehlen nicht
            }
        }
        // ---- Boote: wie fest steht die Besatzung an Deck? Pro Figur die Spannweite ihres Platzes im Schiffs-Koordinatensystem.
        private class Crew { public Vector3 Min, Max; public int N; public int Ship; }
        private readonly Dictionary<ZDOID, Crew> m_crew = new Dictionary<ZDOID, Crew>();
        private readonly List<Transform> m_shipTs = new List<Transform>();
        private float m_nextShipScan;
        private void SampleShips(float now)
        {
            var lod = CrowdLod.I;
            if (lod == null || ZNetScene.instance == null) return;
            if (now >= m_nextShipScan)
            {
                m_nextShipScan = now + 1f;
                m_shipTs.Clear();
                foreach (var sh in UnityEngine.Object.FindObjectsByType<Ship>(FindObjectsSortMode.None)) if (sh != null) m_shipTs.Add(sh.transform);
            }
            if (m_shipTs.Count == 0) return;
            lod.ForEachDrawn((id, pos) =>
            {
                // nur wer laut Server auf einem Traeger steht (Merker-Bit 128) - sonst zaehlen Zuschauer mit, durch die das Schiff faehrt
                if (!CrowdNetClient.States.TryGetValue(id, out var cs) || (cs.Flags & 128) == 0) return;
                for (int i = 0; i < m_shipTs.Count; i++)
                {
                    var t = m_shipTs[i];
                    if (t == null) continue;
                    Vector3 d = pos - t.position;
                    if (d.sqrMagnitude > 13f * 13f) continue;
                    Vector3 l = t.InverseTransformPoint(pos);
                    if (Mathf.Abs(l.x) > 3.5f || Mathf.Abs(l.z) > 11f || l.y < -1.5f || l.y > 4f) continue;
                    if (!m_crew.TryGetValue(id, out var c) || c.Ship != i) { c = new Crew { Min = l, Max = l, Ship = i }; m_crew[id] = c; }
                    c.Min = Vector3.Min(c.Min, l); c.Max = Vector3.Max(c.Max, l); c.N++;
                    break;
                }
            });
        }
        private string ShipText()
        {
            if (m_shipTs.Count == 0)
            {
                if (m_active < 0 || m_tests[m_active].Kind != Setup.Ship) return "";
                int inst = 0, h = "VikingShip".GetStableHashCode();
                try { var d = f_instances.GetValue(ZNetScene.instance) as Dictionary<ZDO, ZNetView>; if (d != null) foreach (var kv in d) if (kv.Key.GetPrefab() == h) inst++; } catch { }
                return " | Schiffe 0 (Objekte mit Schiffs-Prefab hier " + inst + ", auf Traegern laut Netz " + CrowdNetClient.RelCount + ", Rel-Meldungen " + CrowdNetClient.RelEntries + ")";
            }
            var spans = new List<float>();
            foreach (var c in m_crew.Values) if (c.N > 20) spans.Add((c.Max - c.Min).magnitude);
            string t = " | Schiffe " + m_shipTs.Count + ", Besatzung an Deck " + spans.Count + ", auf Traegern laut Netz " + CrowdNetClient.RelCount;
            if (spans.Count > 0)
            {
                spans.Sort();
                var ci = CultureInfo.InvariantCulture;
                int over = 0; foreach (var sp in spans) if (sp > 0.3f) over++;
                t += ", Wackeln 50%/80%/max " + spans[spans.Count / 2].ToString("0.00", ci) + "/" + spans[(int)(spans.Count * 0.8f)].ToString("0.00", ci) + "/" + spans[spans.Count - 1].ToString("0.00", ci) + " m, ueber 0,3 m: " + over;
            }
            m_crew.Clear();
            return t;
        }
        private string ForeignText()
        {
            int world = 0;
            try { var inst = f_instances.GetValue(ZNetScene.instance) as Dictionary<ZDO, ZNetView>; if (inst != null) world = inst.Count; } catch { }
            string w = ", Welt-Objekte " + world;
            if (m_foreignMobs == 0 && m_foreignFx == 0 && m_foreignDrops == 0) return w;
            var ci = CultureInfo.InvariantCulture;
            string t = w + ", Objekte fremder Clients: Tiere " + m_foreignMobs + " (<40 m " + m_foreignNear + "), Effekte " + m_foreignFx + ", Beute " + m_foreignDrops;
            int n = m_foreignGaps.Count;
            if (n > 0)
            {
                m_foreignGaps.Sort();
                int slow = 0; foreach (var g in m_foreignGaps) if (g > 0.3f) slow++;
                t += "; Tier-Updates " + n + ", Abstand 50%/90%/99% " + m_foreignGaps[n / 2].ToString("0.00", ci) + "/" + m_foreignGaps[(int)(n * 0.9f)].ToString("0.00", ci) + "/" + m_foreignGaps[(int)(n * 0.99f)].ToString("0.00", ci)
                    + " s, ueber 0,3 s: " + (slow * 100f / n).ToString("0.0", ci) + " %";
                m_foreignGaps.Clear();
            }
            return t;
        }

        private static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);
        private static string WalkMode(int test)
        {
            string a = CrowdBench.Arg("-crowd_play_walk", "");
            if (a == "") return "";
            if (!a.Contains(":")) return a;
            foreach (var part in a.Split(';'))
            {
                var kv = part.Split(':');
                if (kv.Length == 2 && kv[0].Trim() == test.ToString()) return kv[1].Trim();
            }
            return "";
        }

        private bool m_walkInit; private Vector3 m_walkHome, m_walkDir; private float m_walkNext; public float WalkDist;
        // Eigene Figur im Selbsttest bewegen (ohne Tastatur, laeuft auch im Hintergrund)
        private void AutoWalk(string mode, float dt)
        {
            var pl = Player.m_localPlayer;
            if (pl == null || dt <= 0f || dt > 0.2f) return;
            Vector3 p = pl.transform.position;
            if (!m_walkInit) { m_walkInit = true; m_walkHome = p; m_walkNext = 0f; m_walkDir = Vector3.zero; WalkDist = 0f; }
            Vector3 v;
            if (mode == "mit")
            {
                // Durchschnittsrichtung der Menge im Umkreis
                Vector3 sum = Vector3.zero; int n = 0;
                foreach (var c in CrowdNetClient.States.Values)
                {
                    float dx = c.Pos.x - p.x, dz = c.Pos.z - p.z;
                    if (dx * dx + dz * dz > 45f * 45f || Time.time - c.Time > 8f) continue;
                    sum += c.Vel; n++;
                }
                Vector3 want = Vector3.zero;
                if (n > 3) { sum /= n; sum.y = 0f; if (sum.magnitude > 1.5f) want = sum; }
                m_walkDir = Vector3.Lerp(m_walkDir, want, 1f - Mathf.Exp(-dt * 3f));
                v = m_walkDir;
            }
            else
            {
                if (Time.time >= m_walkNext)
                {
                    m_walkNext = Time.time + UnityEngine.Random.Range(0.3f, 1.1f);
                    float a = UnityEngine.Random.Range(0f, 6.2832f);
                    m_walkDir = UnityEngine.Random.value < 0.2f ? Vector3.zero : new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * UnityEngine.Random.Range(3f, 7f);
                    Vector3 home = m_walkHome - p; home.y = 0f;
                    if (home.magnitude > 5f) m_walkDir = home.normalized * 6f;
                }
                v = m_walkDir;
            }
            if (v.sqrMagnitude < 0.04f) return;
            p += v * dt; WalkDist += v.magnitude * dt;
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(p, out float h)) p.y = Mathf.Max(h, 30f) + 0.03f;
            var rb = pl.GetComponent<Rigidbody>();
            pl.transform.SetPositionAndRotation(p, Quaternion.LookRotation(v.normalized, Vector3.up));
            if (rb != null) { rb.position = p; rb.velocity = Vector3.zero; }
        }

        private IEnumerator AutoRun(string list, float hold)
        {
            string dir = Path.Combine(Path.GetDirectoryName(m_file), "autotest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(dir);
            CrowdPlugin.Log.LogInfo("Autotest: Start, Bilder in " + dir);
            try
            {
                var w = AccessTools.Field(typeof(WorldGenerator), "m_world").GetValue(WorldGenerator.instance) as World;
                CrowdPlugin.Log.LogInfo("Autotest: Welt " + (w != null ? w.m_name + " Seed " + w.m_seedName + " (" + w.m_seed + ")" : "?"));
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: Welt: " + e.Message); }
            FocusBack();
            yield return new WaitForSecondsRealtime(12f);
            string from = CrowdBench.Arg("-crowd_play_from", "");
            if (from.Contains(",") && Player.m_localPlayer != null)
            {
                var fp = from.Split(',');
                float fx = float.Parse(fp[0], CultureInfo.InvariantCulture), fz = float.Parse(fp[1], CultureInfo.InvariantCulture);
                Vector3 tp = new Vector3(fx, WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(fx, fz) + 1.5f : 60f, fz);
                CrowdPlugin.Log.LogInfo("Autotest: Startpunkt " + tp);
                Player.m_localPlayer.TeleportTo(tp, Player.m_localPlayer.transform.rotation, true);
                yield return new WaitForSecondsRealtime(1f);
                float tu = Time.unscaledTime + 40f;
                while (Player.m_localPlayer != null && Player.m_localPlayer.IsTeleporting() && Time.unscaledTime < tu) yield return null;
                yield return new WaitForSecondsRealtime(4f);
            }
            foreach (var part in list.Split(','))
            {
                if (!int.TryParse(part.Trim(), out int i) || i < 0 || i >= m_tests.Count) continue;
                var t = m_tests[i];
                CrowdPlugin.Log.LogInfo("Autotest: === " + i + " " + t.Name + " ===");
                Vector3 before = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
                float t0 = Time.unscaledTime;
                Bring(i);
                yield return null;
                while (m_setup != null && Time.unscaledTime - t0 < (t.Kind == Setup.MegaBase || t.Kind == Setup.Raid ? 420f : t.Kind == Setup.Capital ? 900f : 150f)) yield return null;
                var pl = Player.m_localPlayer;
                try { CheckBotGround(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: Bodenformel: " + e.Message); }
                CrowdPlugin.Log.LogInfo("Autotest: aufgebaut nach " + (Time.unscaledTime - t0).ToString("0.0", CultureInfo.InvariantCulture) + " s, vorher " + before + ", jetzt " + (pl != null ? pl.transform.position.ToString() : "-")
                    + ", Blick " + (pl != null ? pl.transform.rotation.eulerAngles.y.ToString("0", CultureInfo.InvariantCulture) : "-") + ", weggeraeumt " + CrowdScenes.LastCleared + ", Status: " + m_status);
                float h0 = Time.unscaledTime;
                // -crowd_play_walk "zickzack" (auf der Stelle wild hin und her) oder "mit" (mit der Menge mitlaufen); je Test: "3:zickzack;0:mit"
                string walk = WalkMode(i);
                m_walkInit = false;
                if (walk != "") CrowdPlugin.Log.LogInfo("Autotest: eigene Figur laeuft: " + walk);
                // -crowd_play_tp N: nach 12 s teleportieren N Bots aus der Menge weit weg, nach 26 s zurueck. Wie schnell sind ihre Figuren weg/wieder da?
                int tpN = t.Kind == Setup.Ring ? int.Parse(CrowdBench.Arg("-crowd_play_tp", "0")) : 0; int tpState = 0; float tpNext = 0f, tpT0 = 0f; int tpBase = 0;
                var tpLog = new System.Text.StringBuilder();
                int shot = 0;
                float[] at = { 4f, hold * 0.35f, hold * 0.6f, hold - 2f };
                int nShots = int.Parse(CrowdBench.Arg("-crowd_play_shots", "4"));
                if (nShots > 4) { at = new float[nShots]; for (int q = 0; q < nShots; q++) at[q] = 4f + (hold - 6f) * q / (nShots - 1); }
                float nextStat = 0f;
                float nextPhase = s_phaseEvery; int phaseFrame0 = Time.frameCount;
                while (Time.unscaledTime - h0 < hold)
                {
                    float el = Time.unscaledTime - h0;
                    if (el >= nextStat)
                    {
                        nextStat = el + 2f;
                        var lod = CrowdLod.I;
                        int fresh = 0; float tn = Time.time;
                        foreach (var c in CrowdNetClient.States.Values) if (tn - c.Time < 8f) fresh++;
                        CrowdPlugin.Log.LogInfo("Autotest:   " + el.ToString("0", CultureInfo.InvariantCulture) + " s: Netz-Spieler " + fresh + ", sichtbar " + (lod != null ? lod.Remote : -1)
                            + " (Geister " + (lod != null ? lod.GhostCount : -1) + ", davon ohne Objekt " + (lod != null ? lod.NoZdoGhosts : -1) + ", echte " + (lod != null ? lod.InstCount : -1) + "), <100 m " + CountNear(100f) + ", FPS " + m_fpsShow.ToString("0", CultureInfo.InvariantCulture)
                            + ", Treffer von Geistern gezaehlt " + GhostHitPatch.Counted + " (PvP geblockt " + GhostHitPatch.PvpBlocked + ")"
                            + ", Boden: Kacheln " + CrowdGround.Tiles + "+" + CrowdGround.FarTiles + " fern, hochgesetzt " + CrowdGround.Clamped + ", Sink " + SinkStats() + ", " + CrowdGround.ErrText()
                            + ", " + CrowdNetClient.CorrText() + ", Lox " + CrowdMounts.Count + " (ohne Reiter " + CrowdMounts.NoRider + ")" + FloatStats() + FloatWorst());
                        if (lod != null) { lod.ProbeOn = true; CrowdPlugin.Log.LogInfo("Autotest:   " + el.ToString("0", CultureInfo.InvariantCulture) + " s: " + lod.ProbeText() + (walk != "" ? ", selbst gelaufen " + WalkDist.ToString("0", CultureInfo.InvariantCulture) + " m" : "") + DungeonStats() + ForeignText() + ShipText() + NetLag.Text() + " | " + CrowdNetClient.NetText()); }
                    }
                    // Langlauf-Diagnose (-crowd_phases 1 -crowd_phaseevery 120): alle N s die Unity-Abschnitte + Valheim-Update-Listen
                    // der letzten N s ins Log und neu zaehlen -> zeigt, WELCHER Teil ueber die Zeit langsamer wird
                    if (s_phases && PhaseTimer.Installed && s_phaseEvery > 0f && el >= nextPhase)
                    {
                        nextPhase = el + s_phaseEvery;
                        try
                        {
                            int fr = Time.frameCount - phaseFrame0; phaseFrame0 = Time.frameCount;
                            string ph = "";
                            foreach (var kv in PhaseTimer.Top(fr, 14)) ph += (ph == "" ? "" : ", ") + kv.Key.Replace("PlayerLoop.", "") + " " + kv.Value.ToString("0.0", CultureInfo.InvariantCulture);
                            string pr = "";
                            for (int pi = 0; pi < Prof.Names.Length; pi++) { double ms = Prof.AvgMs(pi); if (ms >= 0.2) pr += Prof.Names[pi] + " " + ms.ToString("0.0", CultureInfo.InvariantCulture) + " "; }
                            CrowdPlugin.Log.LogInfo("Autotest: Abschnitte " + el.ToString("0", CultureInfo.InvariantCulture) + " s (" + fr + " Frames, ms/Frame): " + ph + " | eigene: " + pr);
                            PhaseTimer.Reset(); Prof.Reset();
                        }
                        catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: Abschnitte: " + e.Message); }
                    }
                    try { TickForeign(); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: fremde Objekte: " + e.Message); }
                    if (tpN > 0 && Player.m_localPlayer != null)
                    {
                        if (tpState == 0 && el >= 12f)
                        {
                            Vector3 mp = Player.m_localPlayer.transform.position;
                            tpBase = CountNear(120f); tpState = 1; tpT0 = el; tpNext = el + 0.25f;
                            Control("dungeon " + tpN + " 8 " + F(mp.x) + " 5400 " + F(mp.z));
                            tpLog.Append("Teleport weg (vorher " + tpBase + " Figuren <120 m): ");
                        }
                        else if (tpState == 1 && el >= 26f)
                        {
                            CrowdPlugin.Log.LogInfo("Autotest: " + tpLog); tpLog.Length = 0;
                            tpBase = CountNear(120f); tpState = 2; tpT0 = el; tpNext = el + 0.25f;
                            Control("dungeon 0");
                            tpLog.Append("Teleport zurueck (vorher " + tpBase + "): ");
                        }
                        if ((tpState == 1 || tpState == 2) && el >= tpNext && el - tpT0 <= 12f)
                        {
                            tpNext += el - tpT0 < 4f ? 0.5f : 2f;
                            tpLog.Append((el - tpT0).ToString("0.0", CultureInfo.InvariantCulture)).Append("s=").Append(CountNear(120f)).Append(' ');
                        }
                    }
                    if (walk != "" && el > 3f) { try { AutoWalk(walk, Time.deltaTime); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Autotest: laufen: " + e.Message); walk = ""; } }
                    if (shot < at.Length && el >= at[shot])
                    {
                        string fn = Path.Combine(dir, i.ToString("00") + "_" + shot + ".png");
                        ScreenCapture.CaptureScreenshot(fn);
                        CrowdPlugin.Log.LogInfo("Autotest: Bild " + fn + " bei " + el.ToString("0", CultureInfo.InvariantCulture) + " s, Bots <100 m: " + CountNear(100f) + ", <300 m: " + CountNear(300f) + ", Mobs " + m_mobs.Count + ", FPS " + m_fpsShow.ToString("0", CultureInfo.InvariantCulture));
                        shot++;
                    }
                    yield return null;
                }
                if (tpLog.Length > 0) CrowdPlugin.Log.LogInfo("Autotest: " + tpLog + " | 'ist weg' vom Server: " + CrowdNetClient.GoneSeen);
                if (tpN > 0) Control("dungeon 0");
                t.Stats = Measure();
                t.Result = "Autotest";
                if (CrowdBench.Arg("-crowd_memtest", "0") != "0") LogMemTest(t.Name);
                CrowdPlugin.Log.LogInfo("Autotest: " + t.Name + ": " + t.Stats + ", Mobs gespawnt " + m_mobSpawned + ", lebend " + m_mobs.Count);
                Save();
            }
            StopMobs();
            Control("tomblife 90"); Control("hitme 0"); Control("hop 0"); Control("grief 0"); Control("spam 0"); Control("build 0"); Control("zonegen 0"); Control("die 0"); Control("shout 0"); Control("dig 0"); Control("flood 0"); Control("ship 0"); Control("killmobs"); Control("formation ring"); Control("bots 300");
            CrowdPlugin.Log.LogInfo("Autotest: fertig");
            yield return new WaitForSecondsRealtime(3f);
            Application.Quit();
        }

        private void Control(string cmd)
        {
            if (string.IsNullOrEmpty(m_control)) { Msg("Keine Steuerdatei (Bot-Starter laeuft nicht?)"); return; }
            try
            {
                string existing = File.Exists(m_control) ? File.ReadAllText(m_control) : "";
                File.WriteAllText(m_control, (existing.Length > 0 ? existing.TrimEnd() + "\n" : "") + cmd + "\n");
                CrowdPlugin.Log.LogInfo("Spieltest: Steuerbefehl " + cmd);
            }
            catch (Exception e) { Msg("Steuerdatei: " + e.Message); }
        }

        public static int TestGen;      // jeder neue Test zaehlt hoch -> laufende Szenario-Koroutinen (Magie, Wald) hoeren auf
        private void Bring(int i)
        {
            TestGen++;
            if (m_setup != null) StopCoroutine(m_setup);
            if (m_keepClear != null) { StopCoroutine(m_keepClear); m_keepClear = null; }
            m_setup = StartCoroutine(BringRoutine(i));
        }

        private void Status(string s) { m_status = s; Msg(s); CrowdPlugin.Log.LogInfo("Spieltest: " + s); }

        private static string F(float v) => v.ToString("0", CultureInfo.InvariantCulture);

        private IEnumerator BringRoutine(int i)
        {
            var t = m_tests[i];
            m_active = i;
            var p = Player.m_localPlayer;
            if (p == null) yield break;
            if (ShowMode)
            {
                Control("ev show jump " + t.Label);
                Status(t.Name + ": die Show springt zu diesem Teil. F10 zu und mitspielen.");
                Open = false; Save(); m_setup = null;
                yield break;
            }
            // Reste vom vorigen Test aufraeumen
            Control("build 0"); Control("zonegen 0"); Control("life 0"); Control("dungeon 0"); Control("die 0"); Control("shout 0"); Control("dig 0"); Control("flood 0"); Control("ship 0"); Control("valk 0"); Control("tomblife 90"); Control("hitme 0"); Control("hop 0"); Control("grief 0"); Control("spam 0");
            try { if (Minimap.instance != null && Minimap.instance.m_mode == Minimap.MapMode.Large) Minimap.instance.SetMapMode(Minimap.MapMode.Small); } catch { }
            if (Auto) Control("bots " + CrowdBench.Arg("-crowd_bots", "1000"));     // Selbsttest: jeder Test beginnt mit allen Bots (nach "Massen-Logout" waren sonst nur noch 200 da)
            StopMobs();
            Control("day");
            try { if (EnvMan.instance != null) EnvMan.instance.SetForceEnvironment("Clear"); } catch { }

            Vector3 spot = p.transform.position; float yaw = Mathf.Round(p.transform.rotation.eulerAngles.y);
            bool move = t.Kind != Setup.Explore && t.Kind != Setup.Dungeon;      // alles ausser Erkunden: freie Wiese suchen und hinteleportieren
            if (move)
            {
                Status(t.Name + ": suche passenden Ort ...");
                // Suche im Hintergrund (Weltgenerator ist rein rechnerisch, Valheim nutzt ihn selbst aus einem Thread)
                Vector3 from = p.transform.position; float fyaw = yaw;
                Vector3 found = from; float foundYaw = yaw; bool ok = false, done = false;
                var kind = t.Kind;
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        if (kind == Setup.Hill) ok = CrowdScenes.FindHill(from, out found, out foundYaw);
                        else if (kind == Setup.Naval) ok = CrowdScenes.FindWater(from, 95f, out found);     // Seeschlacht gehoert aufs Wasser
                        else
                        {
                            // flaches Feld suchen, man steht am Rand und schaut hinein
                            float r = kind == Setup.Battle ? 75f : kind == Setup.Mobs ? 60f : kind == Setup.Build ? 55f : (kind == Setup.MegaBase || kind == Setup.Raid || kind == Setup.Siege || kind == Setup.Fire || kind == Setup.Capital) ? 70f : kind == Setup.Farm || kind == Setup.Forest ? 62f : 50f;
                            ok = CrowdScenes.FindFlat(from, r, out Vector3 field);
                            float back = kind == Setup.Battle ? 40f : kind == Setup.Mobs ? 30f : 0f;
                            found = field - Quaternion.Euler(0f, fyaw, 0f) * Vector3.forward * back;
                            found.y = WorldGenerator.instance.GetHeight(found.x, found.z);
                        }
                    }
                    catch (Exception e) { CrowdPlugin.Log.LogWarning("Szene: Ortssuche: " + e); }
                    done = true;
                });
                float st = Time.unscaledTime;
                while (!done && Time.unscaledTime - st < 30f) yield return null;
                CrowdPlugin.Log.LogInfo("Spieltest: Ortssuche " + ((Time.unscaledTime - st) * 1000f).ToString("0", CultureInfo.InvariantCulture) + " ms, ok=" + ok + ", Ort " + found + ", Richtung " + foundYaw);
                spot = found; yaw = Mathf.Round(foundYaw);
                if (!ok) Status(t.Name + ": kein idealer Ort gefunden, nehme den besten in der Naehe");
                p = Player.m_localPlayer;
                if (p == null) yield break;
                if (Vector3.Distance(new Vector3(spot.x, 0f, spot.z), new Vector3(p.transform.position.x, 0f, p.transform.position.z)) > 8f)
                {
                    Status(t.Name + ": Teleport ...");
                    p.TeleportTo(spot + Vector3.up * 1.5f, Quaternion.Euler(0f, yaw, 0f), true);
                    float until = Time.unscaledTime + 45f;
                    yield return new WaitForSecondsRealtime(0.5f);
                    while (Player.m_localPlayer != null && Player.m_localPlayer.IsTeleporting() && Time.unscaledTime < until) yield return null;
                    yield return new WaitForSecondsRealtime(1.5f);
                }
                p = Player.m_localPlayer;
                if (p == null) yield break;
                spot = p.transform.position;
                p.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                p.SetLookDir(Quaternion.Euler(0f, yaw, 0f) * Vector3.forward);
            }

            if (t.Kind == Setup.Dungeon)
            {
                yield return DungeonRoutine(t);
                m_ft.Clear();
                Save();
                m_setup = null;
                yield break;
            }

            // Regression (-crowd_reset 1): Reste frueherer Tests (Basen, Tiere, Grabsteine, Pflanzen ...) erst komplett wegraeumen,
            // sonst misst jeder spaetere Test die Altlasten aller vorherigen mit (06.12.: Test 26 Feuer 38 FPS einzeln, 8 FPS als 27. Test)
            if (CrowdBench.Arg("-crowd_reset", "0") != "0" && t.Kind != Setup.Explore)
            {
                int resetTotal = 0;
                for (int pass = 0; pass < 40; pass++)
                {
                    int r = CrowdScenes.ResetArea(spot, float.Parse(CrowdBench.Arg("-crowd_resetradius", "220"), CultureInfo.InvariantCulture), 2500);
                    resetTotal += r;
                    if (r > 0) Status(t.Name + ": Reste frueherer Tests weg: " + resetTotal);
                    yield return new WaitForSecondsRealtime(r > 0 ? 0.3f : 1f);
                    if (r == 0 && pass >= 3) break;
                }
                CrowdBase.Spawned.Clear(); CrowdBase.RaidTargets.Clear();
                CrowdPlugin.Log.LogInfo("Szene: Platz zurueckgesetzt, " + resetTotal + " Objekte von frueheren Tests entfernt");
            }
            // Platz schaffen - mehrmals, weil Gebiete nach dem Teleport erst nach und nach geladen/erzeugt werden
            int cleared = 0;
            float[] waits = { 0f, 2.5f, 4f };
            for (int pass = 0; pass < waits.Length; pass++)
            {
                if (waits[pass] > 0f) yield return new WaitForSecondsRealtime(waits[pass]);
                int c = ClearScene(t.Kind, spot, yaw);
                if (c < 0) break;
                cleared += c;
                Status(t.Name + ": " + cleared + " Baeume/Steine weggeraeumt ...");
            }
            if (t.Kind != Setup.Explore) cleared += CrowdScenes.ClearBotJunk(spot, 400f);
            // Objekte kommen vom Server noch eine Weile nach (dichte Gegenden: Tausende) -> 40 s lang im Hintergrund weiter raeumen
            if (m_keepClear != null) StopCoroutine(m_keepClear);
            if (t.Kind != Setup.Explore) m_keepClear = StartCoroutine(KeepClear(t.Kind, spot, yaw));
            CrowdScenes.LastCleared = cleared;
            string ys = F(yaw);
            switch (t.Kind)
            {
                case Setup.Hill:
                    Control("formation horde " + ys);
                    Status(t.Name + ": " + cleared + " Baeume weg, Horde stellt sich hinter der Kuppe auf - in ~10 s geht's los. F10 zu und nach vorne schauen.");
                    break;
                case Setup.Battle:
                    Control("formation battle " + ys);
                    Status(t.Name + ": Armeen stellen sich auf, Angriff in ~8 s. F10 zu.");
                    break;
                case Setup.Spawn:
                    Control("formation spawn");
                    Status(t.Name + ": alle draengen sich um dich. F10 zu und umschauen.");
                    break;
                case Setup.SpawnPvp:
                    Control("formation spawn"); Control("pvp " + CrowdBench.Arg("-crowd_pvp", "0.4")); Control("die " + CrowdBench.Arg("-crowd_die", "15"));
                    Status(t.Name + ": alle draengen sich um dich und kaempfen. F10 zu und umschauen.");
                    break;
                case Setup.Farm:
                    Control("formation ring");
                    yield return CrowdFarm.Build(spot, int.Parse(CrowdBench.Arg("-crowd_farmanimals", "300")), int.Parse(CrowdBench.Arg("-crowd_farmcrops", "4000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), st2 => Status(st2));
                    yield return new WaitForSecondsRealtime(5f);
                    { int fa; int fl = CrowdFarm.Alive(out fa); CrowdPlugin.Log.LogInfo("Spieltest: Farm steht, " + CrowdFarm.Info + ", lebend " + fl + " davon Tiere " + fa); }
                    Status(t.Name + ": " + CrowdFarm.Info + ", Bots um dich herum. F10 zu und durchlaufen.");
                    break;
                case Setup.Magic:
                    Control("formation spawn"); Control("pvp " + CrowdBench.Arg("-crowd_magicpvp", "0.3"));
                    StartCoroutine(CrowdMagic.Run(spot, float.Parse(CrowdBench.Arg("-crowd_magicrate", "40"), CultureInfo.InvariantCulture), int.Parse(CrowdBench.Arg("-crowd_summons", "100")), 150f));
                    Status(t.Name + ": Feuerbaelle fliegen, Skelette erscheinen. F10 zu und umschauen.");
                    break;
                case Setup.Forest:
                    Control("formation ring");
                    yield return CrowdForest.Build(spot, int.Parse(CrowdBench.Arg("-crowd_foresttrees", "400")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), st4 => Status(st4));
                    yield return new WaitForSecondsRealtime(3f);
                    StartCoroutine(CrowdForest.Run(spot, float.Parse(CrowdBench.Arg("-crowd_forestrate", "6"), CultureInfo.InvariantCulture), 4f, 150f));
                    Status(t.Name + ": " + CrowdForest.Info + ", Faellen laeuft. F10 zu und durchlaufen.");
                    break;
                case Setup.Fire:
                    if (CrowdBase.AliveCount() < 5000)
                        yield return CrowdBase.Build(spot, int.Parse(CrowdBench.Arg("-crowd_firebase", "8000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), st4 => Status(st4));
                    yield return new WaitForSecondsRealtime(3f);
                    Control("formation ring");
                    StartCoroutine(CrowdFire.Run(spot, float.Parse(CrowdBench.Arg("-crowd_firerate", "2"), CultureInfo.InvariantCulture), 45f, 170f));
                    Status(t.Name + ": Glut faellt, Feuer breitet sich aus. F10 zu.");
                    break;
                case Setup.Portals:
                    Control("formation ring");
                    yield return CrowdPortals.Build(spot, int.Parse(CrowdBench.Arg("-crowd_portals", "300")), int.Parse(CrowdBench.Arg("-crowd_portalsame", "200")), st5 => Status(st5));
                    Status(t.Name + ": " + CrowdPortals.Made + " Portale stehen. F10 zu.");
                    break;
                case Setup.Boss:
                    Control("formation " + CrowdBench.Arg("-crowd_bossform", "spawn"));
                    StartCoroutine(CrowdBoss.Run(spot, CrowdBench.Arg("-crowd_boss", "gd_king"), float.Parse(CrowdBench.Arg("-crowd_bosshit", "300"), CultureInfo.InvariantCulture), 160f));
                    Status(t.Name + ": Boss-Test laeuft. F10 zu.");
                    break;
                case Setup.Naval:
                    Control("formation spawn"); Control("pvp 0.3"); Control("ship " + CrowdBench.Arg("-crowd_navalships", "30 8 7"));
                    StartCoroutine(CrowdNaval.Run(spot, int.Parse(CrowdBench.Arg("-crowd_naval", "40")), float.Parse(CrowdBench.Arg("-crowd_navalbreak", "3"), CultureInfo.InvariantCulture), 170f));
                    StartCoroutine(CrowdMagic.Run(spot, float.Parse(CrowdBench.Arg("-crowd_navalshots", "20"), CultureInfo.InvariantCulture), 0, 170f));
                    Status(t.Name + ": Seeschlacht laeuft. F10 zu und umschauen.");
                    break;
                case Setup.Vehicles:
                    Control("formation spawn"); Control("pvp 0.2");
                    StartCoroutine(CrowdVehicles.Run(spot, int.Parse(CrowdBench.Arg("-crowd_carts", "40")), int.Parse(CrowdBench.Arg("-crowd_rams", "12")), int.Parse(CrowdBench.Arg("-crowd_catapults", "8")), 170f));
                    Status(t.Name + ": Fahrzeuge in der Menge. F10 zu und durchlaufen.");
                    break;
                case Setup.Capital:
                    Control("formation camp"); // Menge waehrend des Bauens weg (Lager 300 m+), sonst baut der Client bei 13 FPS nur ~250 Teile/s
                    yield return CrowdBase.Build(spot, int.Parse(CrowdBench.Arg("-crowd_capital", "80000")), float.Parse(CrowdBench.Arg("-crowd_capitalms", "35"), CultureInfo.InvariantCulture), st6 => Status(st6));
                    yield return new WaitForSecondsRealtime(4f);
                    Control("formation ring");
                    Status(t.Name + ": " + CrowdBase.AliveCount() + " Bauteile stehen, Bots um dich herum. F10 zu und durchlaufen.");
                    break;
                case Setup.Siege:
                    if (CrowdBase.AliveCount() < 5000)
                        yield return CrowdBase.Build(spot, int.Parse(CrowdBench.Arg("-crowd_siegebase", "15000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), st3 => Status(st3));
                    yield return new WaitForSecondsRealtime(4f);
                    Control("formation spawn"); Control("pvp " + CrowdBench.Arg("-crowd_pvp", "0.4")); Control("die " + CrowdBench.Arg("-crowd_siegedie", "10")); Control("shout 5");
                    CrowdBase.ResetStats();
                    StartCoroutine(CrowdBase.Raid(float.Parse(CrowdBench.Arg("-crowd_siegefrac", "0.5"), CultureInfo.InvariantCulture), float.Parse(CrowdBench.Arg("-crowd_siegerate", "120"), CultureInfo.InvariantCulture)));
                    Status(t.Name + ": Angriff laeuft, Mauern brechen. F10 zu.");
                    break;
                case Setup.Chaos:
                    Control("formation ring"); Control("life " + CrowdBench.Arg("-crowd_life", "0.15 0.6 3")); Control("build " + CrowdBench.Arg("-crowd_build", "6"));
                    Control("shout " + CrowdBench.Arg("-crowd_shout", "8")); Control("die " + CrowdBench.Arg("-crowd_die", "10")); Control("ship 3 8 6");
                    Status(t.Name + ": alles laeuft gleichzeitig. F10 zu und durchlaufen.");
                    break;
                case Setup.Graves:
                    Control("formation spawn"); Control("pvp " + CrowdBench.Arg("-crowd_pvp", "0.4")); Control("tomblife 100000"); Control("die " + CrowdBench.Arg("-crowd_gravesdie", "20"));
                    StartCoroutine(Verlauf(t.Name));
                    Status(t.Name + ": alle draengen sich um dich, kaempfen und sterben - die Grabsteine bleiben liegen. F10 zu.");
                    break;
                case Setup.HitMe:
                    Control("formation spawn"); Control("pvp 0.3"); Control("hitme " + CrowdBench.Arg("-crowd_hitme", "24 60"));
                    StartCoroutine(Verlauf(t.Name));
                    Status(t.Name + ": du wirst von allen Seiten angegriffen (Gottmodus). F10 zu.");
                    break;
                case Setup.Chaos2:
                    Control("formation ring"); Control("life " + CrowdBench.Arg("-crowd_life", "0.15 0.6 3")); Control("build " + CrowdBench.Arg("-crowd_build", "6"));
                    Control("shout " + CrowdBench.Arg("-crowd_shout", "8")); Control("tomblife 100000"); Control("die " + CrowdBench.Arg("-crowd_die2", "6")); Control("ship 3 8 6");
                    Control("hop " + CrowdBench.Arg("-crowd_hop", "0.06 600 45")); Control("hitme " + CrowdBench.Arg("-crowd_hitme2", "8 20"));
                    StartCoroutine(Verlauf(t.Name));
                    Status(t.Name + ": alles laeuft gleichzeitig, Grabsteine bleiben, Pendler, Angriffe auf dich. F10 zu und durchlaufen.");
                    break;
                case Setup.Grief:
                    Control("formation ring"); Control("grief " + CrowdBench.Arg("-crowd_grief", "80 40")); Control("spam 7 2");
                    Status(t.Name + ": ein Bot versucht, die Spawn-Steine einzumauern, ein anderer spammt den Chat. In 12 s wird er stummgeschaltet.");
                    yield return new WaitForSecondsRealtime(12f);
                    Control("ev mute Bot8"); Control("cheathit 3");
                    break;
                case Setup.Apocalypse:
                    {
                        float dur = float.Parse(CrowdBench.Arg("-crowd_apodur", "300"), CultureInfo.InvariantCulture);
                        if (CrowdBase.AliveCount() < 5000)
                            yield return CrowdBase.Build(spot + new Vector3(-35f, 0f, 0f), int.Parse(CrowdBench.Arg("-crowd_firebase", "8000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), st6 => Status(st6));
                        yield return new WaitForSecondsRealtime(3f);
                        Control("formation ring"); Control("life " + CrowdBench.Arg("-crowd_life", "0.15 0.6 3")); Control("build " + CrowdBench.Arg("-crowd_build", "6"));
                        Control("shout " + CrowdBench.Arg("-crowd_shout", "8")); Control("tomblife 100000"); Control("die " + CrowdBench.Arg("-crowd_die2", "6"));
                        Control("hop " + CrowdBench.Arg("-crowd_hop", "0.06 600 45")); Control("hitme " + CrowdBench.Arg("-crowd_hitme2", "8 20"));
                        StartCoroutine(CrowdFire.Run(spot + new Vector3(-35f, 0f, 0f), float.Parse(CrowdBench.Arg("-crowd_firerate", "2"), CultureInfo.InvariantCulture), 45f, dur));
                        StartCoroutine(CrowdMagic.Run(spot + new Vector3(25f, 0f, 20f), float.Parse(CrowdBench.Arg("-crowd_magicrate", "40"), CultureInfo.InvariantCulture), int.Parse(CrowdBench.Arg("-crowd_summons", "100")), dur));
                        StartCoroutine(CrowdBoss.Run(spot + new Vector3(10f, 0f, -25f), CrowdBench.Arg("-crowd_boss", "gd_king"), float.Parse(CrowdBench.Arg("-crowd_apobosshit", "25"), CultureInfo.InvariantCulture), dur));
                        StartCoroutine(CrowdVehicles.Run(spot + new Vector3(30f, 0f, -10f), int.Parse(CrowdBench.Arg("-crowd_carts", "40")), int.Parse(CrowdBench.Arg("-crowd_rams", "12")), int.Parse(CrowdBench.Arg("-crowd_catapults", "8")), dur));
                        StartCoroutine(Verlauf(t.Name));
                        Status(t.Name + ": alles laeuft gleichzeitig. F10 zu.");
                    }
                    break;
                case Setup.BigSiege:
                    {
                        float dur = float.Parse(CrowdBench.Arg("-crowd_apodur", "300"), CultureInfo.InvariantCulture);
                        if (CrowdBase.AliveCount() < 5000)
                            yield return CrowdBase.Build(spot, int.Parse(CrowdBench.Arg("-crowd_siegebase", "15000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), st7 => Status(st7));
                        yield return new WaitForSecondsRealtime(4f);
                        Control("formation spawn"); Control("pvp " + CrowdBench.Arg("-crowd_pvp", "0.4")); Control("die " + CrowdBench.Arg("-crowd_siegedie", "8")); Control("shout 5");
                        CrowdBase.ResetStats();
                        float half = Mathf.Ceil(Mathf.Sqrt(int.Parse(CrowdBench.Arg("-crowd_siegebase", "15000")) / 66f)) * 5f;
                        StartCoroutine(CrowdSiege2.Run(spot, half, int.Parse(CrowdBench.Arg("-crowd_bigrams", "60")), int.Parse(CrowdBench.Arg("-crowd_bigcats", "40")), int.Parse(CrowdBench.Arg("-crowd_bigcarts", "20")), float.Parse(CrowdBench.Arg("-crowd_catevery", "8"), CultureInfo.InvariantCulture), dur));
                        StartCoroutine(CrowdBase.Raid(float.Parse(CrowdBench.Arg("-crowd_siegefrac", "0.5"), CultureInfo.InvariantCulture), float.Parse(CrowdBench.Arg("-crowd_bigraid", "40"), CultureInfo.InvariantCulture)));
                        StartCoroutine(Verlauf(t.Name));
                        Status(t.Name + ": Belagerung laeuft. F10 zu.");
                    }
                    break;
                case Setup.Ring:
                    Control("formation ring");
                    Status(t.Name + ": Bots kommen um dich herum. F10 zu und durchlaufen.");
                    break;
                case Setup.Life:
                    Control("formation ring"); Control("life " + CrowdBench.Arg("-crowd_life", "0.15 0.6 3"));
                    Status(t.Name + ": Bots um dich herum, mit eigenen Tieren, Effekten und Beute. F10 zu.");
                    break;
                case Setup.Build:
                    Control("formation ring"); Control("build 4");
                    Status(t.Name + ": Bots verteilen sich um dich und bauen alle 4 s. F10 zu.");
                    break;
                case Setup.Mobs:
                    m_mobCenter = spot; m_mobYaw = yaw; m_keepMobs = true; m_mobSpawned = 0;
                    Status(t.Name + ": Mobs erscheinen vor dir ...");
                    float mu = Time.unscaledTime + 15f;
                    while (m_mobs.Count < MobCount && Time.unscaledTime < mu) yield return null;
                    Control("formation mobs");
                    Status(t.Name + ": " + m_mobs.Count + " Mobs da, Bots greifen an. Mobs werden nachgeschoben. F10 zu.");
                    break;
                case Setup.JoinStorm:
                    Control("formation ring"); Control("bots 100");
                    Status(t.Name + ": alle bis auf 100 gehen raus ... (15 s)");
                    yield return new WaitForSecondsRealtime(15f);
                    Control("bots 1000");
                    Status(t.Name + ": JETZT joinen 900 auf einmal um dich herum.");
                    break;
                case Setup.Logout:
                    Control("formation ring"); Control("bots 1000");
                    Status(t.Name + ": 1000 Bots kommen zu dir ... (bis zu 60 s)");
                    float lu = Time.unscaledTime + 60f;
                    while (CountNear(150f) < 900 && Time.unscaledTime < lu) yield return new WaitForSecondsRealtime(1f);
                    yield return new WaitForSecondsRealtime(5f);
                    Control("bots 200");
                    Status(t.Name + ": JETZT loggen 800 gleichzeitig aus.");
                    break;
                case Setup.Explore:
                    Control("zonegen 300"); Control("formation explore");
                    Status(t.Name + ": Bots verteilen sich ueber die Map und erzeugen neue Gebiete. Rumlaufen und auf Ruckler achten.");
                    break;
                case Setup.Death:
                    Control("formation ring"); Control("die " + CrowdBench.Arg("-crowd_die", "25"));
                    Status(t.Name + ": Bots um dich herum, staendig sterben welche und kommen wieder. F10 zu.");
                    break;
                case Setup.Chat:
                    Control("formation ring"); Control("shout " + CrowdBench.Arg("-crowd_shout", "15"));
                    Status(t.Name + ": Bots um dich herum, es wird gerufen und gepingt. F10 zu.");
                    break;
                case Setup.Ship:
                    Control("formation ring"); Control("ship " + CrowdBench.Arg("-crowd_ship", "6 8 6"));
                    Status(t.Name + ": Schiffe kreisen um dich. F10 zu.");
                    break;
                case Setup.Map:
                    Control("formation ring");
                    try { if (Minimap.instance != null) Minimap.instance.SetMapMode(Minimap.MapMode.Large); } catch { }
                    Status(t.Name + ": grosse Karte ist offen. Zoomen/verschieben und auf Ruckler achten.");
                    break;
                case Setup.Valk:
                    Control("formation ring"); Control("valk " + CrowdBench.Arg("-crowd_valk", "200 20"));
                    Status(t.Name + ": 200 Walkueren fliegen ein (ca. 1 Minute). Nach oben schauen. F10 zu.");
                    break;
                case Setup.MegaBase:
                    Control("formation ring");
                    yield return CrowdBase.Build(spot, int.Parse(CrowdBench.Arg("-crowd_base", "30000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), s => Status(s));
                    yield return new WaitForSecondsRealtime(8f);
                    CrowdPlugin.Log.LogInfo("Spieltest: Basis gebaut, " + CrowdBase.BuildInfo + " | " + CrowdBase.StatText());
                    if (EnvMan.instance != null)
                    {
                        EnvMan.instance.SetForceEnvironment("Rain");
                        float wu = Time.unscaledTime + 10f;
                        while (!EnvMan.IsWet() && Time.unscaledTime < wu) yield return null;
                        yield return new WaitForSecondsRealtime(1f);
                        CrowdPlugin.Log.LogInfo("Spieltest: Basis " + CrowdBase.RoofBench());
                        yield return new WaitForSecondsRealtime(0.5f);
                        CrowdPlugin.Log.LogInfo("Spieltest: Basis " + CrowdBase.RoofBench());
                        EnvMan.instance.SetForceEnvironment("");
                    }
                    CrowdBase.ResetStats();
                    CrowdPlugin.Log.LogInfo("Spieltest: Basis " + CrowdBase.RenderInfo());
                    try { CrowdPlugin.Log.LogInfo("Spieltest: Sicht-Kontrolle " + CrowdBase.WallDiag(Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : spot)); } catch (Exception e) { CrowdPlugin.Log.LogWarning("Sicht-Kontrolle: " + e.Message); }
                    { string bp = CrowdBench.Arg("-crowd_basephases", ""); if (bp != "") StartCoroutine(CrowdBase.PhaseExperiment(bp)); }
                    Status(t.Name + ": " + CrowdBase.AliveCount() + " Bauteile stehen, Bots um dich herum. F10 zu und durchlaufen.");
                    break;
                case Setup.Raid:
                    Control("formation ring");
                    if (CrowdBase.AliveCount() < 5000)
                        yield return CrowdBase.Build(spot, int.Parse(CrowdBench.Arg("-crowd_raidbase", "20000")), float.Parse(CrowdBench.Arg("-crowd_basems", "10"), CultureInfo.InvariantCulture), s => Status(s));
                    yield return new WaitForSecondsRealtime(6f);
                    CrowdBase.ResetStats();
                    StartCoroutine(CrowdBase.Raid(float.Parse(CrowdBench.Arg("-crowd_raidfrac", "0.6"), CultureInfo.InvariantCulture), float.Parse(CrowdBench.Arg("-crowd_raidrate", "400"), CultureInfo.InvariantCulture)));
                    Status(t.Name + ": tragende Bodenplatten werden zerschlagen, Haeuser stuerzen ein. F10 zu.");
                    break;
                case Setup.Dig:
                    Control("formation ring"); Control("dig " + CrowdBench.Arg("-crowd_dig", "9 8000 5"));
                    Status(t.Name + ": Bots um dich herum, ringsum wird gegraben. F10 zu.");
                    break;
                default:
                    Control("formation ring");
                    Status(t.Name + ": Bots kommen um dich herum - einfach anschauen.");
                    break;
            }
            m_ft.Clear();      // Messung erst ab hier (ohne Teleport/Ladebildschirm)
            if (s_phases) { try { if (!PhaseTimer.Installed) PhaseTimer.Install(); PhaseTimer.Reset(); } catch { } }
            if (s_phases) { Prof.Reset(); PhaseTimer.Slow.Clear(); PhaseTimer.SlowMs = float.Parse(CrowdBench.Arg("-crowd_slowms", "150"), CultureInfo.InvariantCulture); PhaseTimer.CaptureSlow = true; }
            Save();
            m_setup = null;
        }

        // Speicher nach jedem Test (07.12., -crowd_memtest 1): welche Art Unity-Objekt waechst ueber eine ganze Regression?
        private static readonly Dictionary<string, int> s_memPrev = new Dictionary<string, int>();
        private static void LogMemTest(string name)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                long liveMono = System.GC.GetTotalMemory(true) >> 20;
                long unity = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() >> 20, reserved = UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() >> 20;
                long gfx = UnityEngine.Profiling.Profiler.GetAllocatedMemoryForGraphicsDriver() >> 20;
                long proc = 0; try { proc = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 >> 20; } catch { }
                var counts = new Dictionary<string, int>();
                long meshMb = 0, texMb = 0;
                foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>()) { meshMb += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(m); }
                foreach (var tx in Resources.FindObjectsOfTypeAll<Texture>()) { texMb += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(tx); }
                counts["Netze"] = Resources.FindObjectsOfTypeAll<Mesh>().Length;
                counts["Texturen"] = Resources.FindObjectsOfTypeAll<Texture>().Length;
                counts["Materialien"] = Resources.FindObjectsOfTypeAll<Material>().Length;
                counts["Ton"] = Resources.FindObjectsOfTypeAll<AudioClip>().Length;
                counts["Spielobjekte"] = Resources.FindObjectsOfTypeAll<GameObject>().Length;
                counts["Partikel"] = Resources.FindObjectsOfTypeAll<ParticleSystem>().Length;
                counts["Animatoren"] = Resources.FindObjectsOfTypeAll<Animator>().Length;
                var sb = new System.Text.StringBuilder();
                foreach (var kv in counts)
                {
                    s_memPrev.TryGetValue(kv.Key, out int pv);
                    sb.Append(kv.Key).Append(' ').Append(kv.Value);
                    if (s_memPrev.ContainsKey(kv.Key)) sb.Append(" (").Append(kv.Value - pv >= 0 ? "+" : "").Append(kv.Value - pv).Append(')');
                    sb.Append(", ");
                    s_memPrev[kv.Key] = kv.Value;
                }
                CrowdPlugin.Log.LogInfo("Speichertest nach \"" + name + "\": Prozess privat " + proc + " MB, Unity " + unity + " (reserviert " + reserved + ", Grafik " + gfx + ") MB, Skripte lebend " + liveMono
                    + " MB | Netze " + (meshMb >> 20) + " MB, Texturen " + (texMb >> 20) + " MB | " + sb.ToString() + "Objekte in der Szene " + (ZNetScene.instance != null ? ZNetScene.instance.NrOfInstances() : 0)
                    + ", Welt-Objekte " + (ZDOMan.instance != null ? ZDOMan.instance.NrOfObjects() : 0) + " (" + sw.ElapsedMilliseconds + " ms)");
                // 07.12. abends: die Zahl der Netze (Meshes) waechst von Test zu Test und faellt nie (t2mem) -> welche Netze sind das?
                var byName = new Dictionary<string, int>();
                int noParentRenderer = 0;
                foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
                {
                    string nm = m.name;
                    if (string.IsNullOrEmpty(nm)) nm = "(ohne Namen)";
                    else { int c = nm.IndexOf(" ("); if (c > 0) nm = nm.Substring(0, c); if (nm.Length > 40) nm = nm.Substring(0, 40); }
                    if (m.isReadable && (m.hideFlags & HideFlags.DontSave) == 0 && nm == "(ohne Namen)") noParentRenderer++;
                    byName.TryGetValue(nm, out int k); byName[nm] = k + 1;
                }
                var diffs = new List<KeyValuePair<string, int>>();
                foreach (var kv in byName) { s_meshPrev.TryGetValue(kv.Key, out int pv); if (kv.Value - pv != 0) diffs.Add(new KeyValuePair<string, int>(kv.Key, kv.Value - pv)); }
                diffs.Sort((x, y) => y.Value.CompareTo(x.Value));
                var sb2 = new System.Text.StringBuilder();
                for (int i = 0; i < diffs.Count && i < 12; i++) sb2.Append(diffs[i].Key).Append(' ').Append(diffs[i].Value >= 0 ? "+" : "").Append(diffs[i].Value).Append(" (").Append(byName[diffs[i].Key]).Append("), ");
                var top = new List<KeyValuePair<string, int>>(byName); top.Sort((x, y) => y.Value.CompareTo(x.Value));
                var sb3 = new System.Text.StringBuilder();
                for (int i = 0; i < top.Count && i < 10; i++) sb3.Append(top[i].Key).Append(' ').Append(top[i].Value).Append(", ");
                CrowdPlugin.Log.LogInfo("Speichertest Netze nach \"" + name + "\": Zuwachs " + sb2.ToString() + "| meiste: " + sb3.ToString() + "| verschiedene Namen " + byName.Count + " | " + TrailMeshFix.Status() + " | Impostor-Teile " + (ImpostorSystem.I != null ? ImpostorSystem.I.PartCount : -1) + " (Kopien zusammengelegt " + ImpostorSystem.PartKeyShared + ")");
                s_meshPrev.Clear(); foreach (var kv in byName) s_meshPrev[kv.Key] = kv.Value;
            }
            catch (System.Exception e) { CrowdPlugin.Log.LogWarning("Speichertest: " + e.Message); }
        }
        private static readonly Dictionary<string, int> s_meshPrev = new Dictionary<string, int>();

        // Zeitverlauf fuer lange Tests (07.12.): alle 30 s FPS (Schnitt + schlechtestes Bild), Grabsteine, Objekte, Treffer auf mich, Speicher
        public static long HitsOnMe;
        private IEnumerator Verlauf(string name)
        {
            int gen = TestGen;
            float t0 = Time.unscaledTime, w0 = t0; int f0 = Time.frameCount; float worst = 0f; long h0 = HitsOnMe, g0 = GhostHitPatch.Counted;
            var ci = CultureInfo.InvariantCulture;
            while (gen == TestGen)
            {
                yield return null;
                float dt = Time.unscaledDeltaTime; if (dt > worst) worst = dt;
                float el = Time.unscaledTime - w0;
                if (el < 30f) continue;
                int fr = Time.frameCount - f0;
                int tombs = 0, tombsNear = 0, objs = 0;
                try
                {
                    var me = Player.m_localPlayer;
                    foreach (var ts in UnityEngine.Object.FindObjectsByType<TombStone>(FindObjectsSortMode.None))
                    {
                        tombs++;
                        if (me != null && (ts.transform.position - me.transform.position).sqrMagnitude < 40f * 40f) tombsNear++;
                    }
                    if (ZNetScene.instance != null) objs = ZNetScene.instance.NrOfInstances();
                }
                catch { }
                int snd = 0, sndFar = 0; float sndMax = 0f;
                try
                {
                    var me2 = Player.m_localPlayer;
                    foreach (var z in ZSFX.Instances)
                    {
                        if (z == null) continue;
                        snd++;
                        if (me2 != null) { float dd = Vector3.Distance(((Component)z).transform.position, me2.transform.position); if (dd > 100f) sndFar++; if (dd > sndMax) sndMax = dd; }
                    }
                }
                catch { }
                long mono = 0, gc = System.GC.GetTotalMemory(false);
                try { mono = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong(); } catch { }
                long hits = HitsOnMe - h0, gh = GhostHitPatch.Counted - g0;
                CrowdPlugin.Log.LogInfo("Verlauf: " + name + " | " + (Time.unscaledTime - t0).ToString("0", ci) + " s: FPS " + (fr / el).ToString("0.0", ci)
                    + ", schlechtestes Bild " + (worst * 1000f).ToString("0", ci) + " ms, Grabsteine " + tombs + " (davon <40 m " + tombsNear + "), Schilder an " + CrowdTombs.TextsOn + ", ohne Physik " + CrowdTombs.FrozenCount + " (wieder an " + CrowdTombs.Unfrozen + ")"
                    + ", Objekte " + objs + ", Treffer auf mich " + (hits / el).ToString("0.0", ci) + "/s (von Geistern " + (gh / el).ToString("0.0", ci) + "/s, Schutz geblockt " + SpawnGuard.Blocked + ")"
                    + ", Toene " + snd + " (ueber 100 m weg " + sndFar + ", weitester " + sndMax.ToString("0", ci) + " m)" + ", Speicher Unity " + (mono >> 20) + " MB, verwaltet " + (gc >> 20) + " MB");
                yield return null;      // das Bild mit dem Zaehlen selbst nicht mitmessen
                w0 = Time.unscaledTime; f0 = Time.frameCount; worst = 0f; h0 = HitsOnMe; g0 = GhostHitPatch.Counted;
            }
        }

        // Wie weit stecken die sichtbaren Figuren im Boden? (Messung fuer den Selbsttest)
        private string SinkStats()
        {
            var lod = CrowdLod.I; var me = Player.m_localPlayer;
            if (lod == null || me == null) return "-";
            int n = 0, deep = 0; float worst = 0f;
            foreach (var p in lod.AllPositions())
            {
                if ((p - me.transform.position).sqrMagnitude > 120f * 120f) continue;
                if (!CrowdGround.Height(p.x, p.z, out float g)) continue;
                float d = g - p.y;
                n++;
                if (d > 0.3f) deep++;
                if (d > worst) worst = d;
            }
            return deep + "/" + n + " >0,3 m, tiefster " + worst.ToString("0.0", CultureInfo.InvariantCulture) + " m";
        }

        private Coroutine m_keepClear;
        private static int ClearScene(Setup kind, Vector3 spot, float yaw)
        {
            if (kind == Setup.Hill) return CrowdScenes.ClearRect(spot, yaw, 90f, 330f, 92f);
            if (kind == Setup.Battle) return CrowdScenes.ClearRect(spot, yaw, 15f, 110f, 62f);
            if (kind == Setup.Mobs) return CrowdScenes.ClearRect(spot, yaw, 40f, 90f, 70f);
            if (kind != Setup.Explore) return CrowdScenes.ClearCircle(spot, 70f);
            return -1;
        }
        private IEnumerator KeepClear(Setup kind, Vector3 spot, float yaw)
        {
            int total = 0;
            for (int k = 0; k < 20; k++)
            {
                yield return new WaitForSecondsRealtime(2f);
                bool dbg = CrowdScenes.Debug; CrowdScenes.Debug = false;
                // beim Bau-Test die frisch gebauten Waende der Bots stehen lassen (sonst raeumt der Test genau das weg, was er zeigen soll)
                // Holzfaeller: den gepflanzten Wald nicht wieder wegraeumen (nur Bot-Kram)
                try { total += (kind == Setup.Forest ? 0 : Math.Max(0, ClearScene(kind, spot, yaw))) + (kind == Setup.Build ? 0 : CrowdScenes.ClearBotJunk(spot, 400f)); }
                catch (Exception e) { CrowdPlugin.Log.LogWarning("Szene: nachraeumen: " + e.Message); }
                CrowdScenes.Debug = dbg;
            }
            CrowdPlugin.Log.LogInfo("Szene: nachgeraeumt " + total);
            CrowdScenes.LastCleared += total;
            m_keepClear = null;
        }

        // Prueft die Bodenformel der Bots (gleich wie im Bot-Starter) gegen das echte Gelaende hier
        private static float BotGround(float x, float z)
        {
            var wg = WorldGenerator.instance;
            int zx = Mathf.FloorToInt((x + 32f) / 64f), zz = Mathf.FloorToInt((z + 32f) / 64f);
            float x0 = zx * 64f - 32f, z0 = zz * 64f - 32f;
            var b0 = wg.GetBiome(x0, z0); var b1 = wg.GetBiome(x0 + 64f, z0); var b2 = wg.GetBiome(x0, z0 + 64f); var b3 = wg.GetBiome(x0 + 64f, z0 + 64f);
            Color m;
            if (b1 == b0 && b2 == b0 && b3 == b0) return wg.GetBiomeHeight(b0, x, z, out m);
            float tx = Mathf.SmoothStep(0f, 1f, (x - x0) / 64f), tz = Mathf.SmoothStep(0f, 1f, (z - z0) / 64f);
            float h0 = wg.GetBiomeHeight(b0, x, z, out m), h1 = wg.GetBiomeHeight(b1, x, z, out m), h2 = wg.GetBiomeHeight(b2, x, z, out m), h3 = wg.GetBiomeHeight(b3, x, z, out m);
            return Mathf.Lerp(Mathf.Lerp(h0, h1, tx), Mathf.Lerp(h2, h3, tx), tz);
        }
        private void CheckBotGround()
        {
            var me = Player.m_localPlayer;
            if (me == null || WorldGenerator.instance == null) return;
            var rng = new System.Random(5);
            int n = 0, big = 0; double sum = 0; float mn = 99f, mx = -99f; string ex = "";
            for (int k = 0; k < 600; k++)
            {
                float x = me.transform.position.x + (float)(rng.NextDouble() * 300 - 150), z = me.transform.position.z + (float)(rng.NextDouble() * 300 - 150);
                if (!CrowdGround.Height(x, z, out float g)) continue;
                float d = BotGround(x, z) - g;
                n++; sum += d; if (d < mn) mn = d; if (d > mx) mx = d;
                if (Mathf.Abs(d) > 0.5f) { big++; if (ex.Length < 300) ex += " (" + x.ToString("0") + "," + z.ToString("0") + ": " + d.ToString("0.00", CultureInfo.InvariantCulture) + ")"; }
            }
            CrowdPlugin.Log.LogInfo("Autotest: Bot-Bodenformel minus Gelaende an " + n + " Punkten: Ø " + (n > 0 ? (sum / n).ToString("0.00", CultureInfo.InvariantCulture) : "-") + " m, min " + mn.ToString("0.00", CultureInfo.InvariantCulture) + ", max " + mx.ToString("0.00", CultureInfo.InvariantCulture) + ", > 0,5 m: " + big + ex);
        }

        private string FloatWorst()
        {
            var lod = CrowdLod.I; var me = Player.m_localPlayer;
            if (lod == null || me == null) return "";
            var sb = new StringBuilder(); int shown = 0;
            foreach (var kv in CrowdNetClient.States)
            {
                var c = kv.Value;
                if (Time.time - c.Time > 8f) continue;
                Vector3 p = c.Predict(Time.time);
                if ((p - me.transform.position).sqrMagnitude > 200f * 200f) continue;
                if (!CrowdGround.Height(p.x, p.z, out float g, out bool coarse)) continue;
                float d = p.y - g - (c.Mounted ? CrowdMounts.SeatHeight : 0f);
                if (d < 0.8f || shown >= 4) continue;
                shown++;
                if (coarse) sb.Append(" grob");
                sb.Append(" [d=" + d.ToString("0.0", CultureInfo.InvariantCulture) + " dist " + (p - me.transform.position).magnitude.ToString("0") + " recY " + c.Pos.y.ToString("0.0", CultureInfo.InvariantCulture)
                    + " G0 " + c.G0.ToString("0.0", CultureInfo.InvariantCulture) + " g " + g.ToString("0.0", CultureInfo.InvariantCulture) + " alt " + (Time.time - c.Time).ToString("0.0", CultureInfo.InvariantCulture)
                    + " v " + new Vector2(c.Vel.x, c.Vel.z).magnitude.ToString("0.0", CultureInfo.InvariantCulture) + " fl " + c.Flags + (c.Mounted ? " Reiter" : "") + "]");
            }
            return sb.ToString();
        }

        // Schweben: wie viele sichtbare Figuren (ohne Reiter) haengen > 0,5 m ueber dem Boden, bis 300 m
        private string FloatStats()
        {
            var lod = CrowdLod.I; var me = Player.m_localPlayer;
            if (lod == null || me == null) return "";
            int n = 0, high = 0, nf = 0, hf = 0; float worst = 0f, worstF = 0f;
            foreach (var p in lod.AllPositions())
            {
                if ((p - me.transform.position).sqrMagnitude > 400f * 400f) continue;
                if (!CrowdGround.Height(p.x, p.z, out float g, out bool coarse)) continue;
                float d = p.y - g;
                if (d > 2.6f) continue;               // Reiter (Sattel 3,4 m) nicht mitzaehlen
                if (coarse) { nf++; if (d > 0.5f) hf++; if (d > worstF) worstF = d; continue; }
                n++;
                if (d > 0.5f) high++;
                if (d > worst) worst = d;
            }
            return ", Schweben nah " + high + "/" + n + " > 0,5 m (max " + worst.ToString("0.0", CultureInfo.InvariantCulture) + "), fern " + hf + "/" + nf + " (max " + worstF.ToString("0.0", CultureInfo.InvariantCulture) + ")";
        }

        private int CountNear(float r)
        {
            var me = Player.m_localPlayer;
            if (me == null) return 0;
            if (CrowdLod.I != null && CrowdLod.I.S.Any) return CrowdLod.I.CountNear(me.transform.position, r);
            int n = 0;
            foreach (var pl in Player.GetAllPlayers()) if (pl != null && pl != me && Vector3.Distance(pl.transform.position, me.transform.position) < r) n++;
            return n;
        }

        private void StopMobs()
        {
            m_keepMobs = false;
            int n = 0;
            foreach (var c in m_mobs)
            {
                if (c == null) continue;
                try { var nv = c.GetComponent<ZNetView>(); if (nv != null && nv.IsValid()) { nv.ClaimOwnership(); ZNetScene.instance.Destroy(c.gameObject); n++; } } catch { }
            }
            m_mobs.Clear();
            if (n > 0) Msg(n + " Mobs entfernt");
        }

        private void TickMobs()
        {
            if (!m_keepMobs || ZNetScene.instance == null || ZoneSystem.instance == null) return;
            for (int k = m_mobs.Count - 1; k >= 0; k--) if (m_mobs[k] == null || m_mobs[k].IsDead()) m_mobs.RemoveAt(k);
            if (m_mobs.Count >= MobCount || Time.unscaledTime < m_nextMob) return;
            m_nextMob = Time.unscaledTime + (m_mobSpawned < MobCount ? 0.05f : 0.5f);
            var pf = ZNetScene.instance.GetPrefab(s_mobTypes[m_mobSpawned % s_mobTypes.Length]);
            m_mobSpawned++;
            if (pf == null) return;
            float ang = m_mobYaw + UnityEngine.Random.Range(-40f, 40f);
            float dist = UnityEngine.Random.Range(25f, 60f);
            Vector3 pos = m_mobCenter + Quaternion.Euler(0f, ang, 0f) * Vector3.forward * dist;
            if (ZoneSystem.instance.GetGroundHeight(pos, out float h)) pos.y = h + 0.3f;
            var go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.Euler(0f, m_mobYaw + 180f, 0f));
            var c = go.GetComponent<Character>();
            if (c != null) m_mobs.Add(c);
        }

        private string Measure()
        {
            if (m_ft.Count < 30) return "";
            var a = m_ft.ToArray();
            double sum = 0; foreach (var f in a) sum += f;
            Array.Sort(a);
            float p99 = a[Mathf.Clamp((int)(a.Length * 0.99f), 0, a.Length - 1)];
            float worst = a[a.Length - 1];
            int over33 = a.Count(f => f > 33.4f);
            var inv = CultureInfo.InvariantCulture;
            string ph = "";
            if (s_phases && PhaseTimer.Installed)
            {
                // wo bleibt die Zeit im Bild? (Unity-Abschnitte, ms pro Frame)
                try { foreach (var kv in PhaseTimer.Top(a.Length, int.Parse(CrowdBench.Arg("-crowd_phases_n", "9")))) ph += (ph == "" ? " | Abschnitte: " : ", ") + kv.Key.Replace("PlayerLoop.", "") + " " + kv.Value.ToString("0.0", inv); } catch { }
                // eigene Teilsysteme (Stufen, Impostor parallel/Abschicken, Netz, Erzeugen): Durchschnitt/schlimmster Frame in ms
                try
                {
                    string pr = "";
                    for (int pi = 0; pi < Prof.Names.Length; pi++)
                        if (Prof.AvgMs(pi) >= 0.05 || Prof.MaxMs(pi) >= 5) pr += (pr == "" ? " | Eigene: " : ", ") + Prof.Names[pi] + " " + Prof.AvgMs(pi).ToString("0.00", inv) + "/" + Prof.MaxMs(pi).ToString("0", inv);
                    if (PhaseTimer.Slow.Count > 0)
                    {
                        CrowdPlugin.Log.LogInfo("Ruckler (> " + PhaseTimer.SlowMs + " ms, bis 40): " + PhaseTimer.Slow.Count);
                        foreach (var sl in PhaseTimer.Slow) CrowdPlugin.Log.LogInfo("  Ruckler " + sl);
                        PhaseTimer.Slow.Clear();
                    }
                    var im = ImpostorSystem.I;
                    if (im != null) pr += " | Impostor jetzt: " + im.DrawnPlayers + " Figuren, " + im.Instances + " Teile, " + im.DrawCalls + " Zeichenaufrufe (Haut " + im.StatSkinCalls + "/" + im.StatSkinInst + ", starr " + im.StatRigidCalls + "/" + im.StatRigidInst + "), Looks " + im.StatLooks + ", Materialien " + im.StatMats;
                    if (im != null && CrowdBench.Arg("-crowd_lookstats", "0") == "1") CrowdPlugin.Log.LogInfo("Impostor-Looks: " + im.LookStats());
                    if (CrowdLod.I != null) pr += " | Wechsel " + CrowdLod.I.ImpSwitches + ", verschoben " + CrowdLod.I.SwitchDeferred + " (Deckel " + CrowdLod.I.SwitchesPerTick + ")";
                    pr += " | Effekte gebremst " + CrowdBase.FxSkipped;
                    pr += " | Leichen echt/geparkt: " + CrowdRagdolls.Simulated + "/" + CrowdRagdolls.Parked + " | Grabsteine " + CrowdTombs.Tracked + ", Schilder an " + CrowdTombs.TextsOn + ", Sync aus " + CrowdTombs.SyncOff;
                    ph += pr;
                }
                catch { }
            }
            return ph == "" ? MeasureCore(a, sum, p99, worst, over33) : MeasureCore(a, sum, p99, worst, over33) + ph;
        }
        private static readonly bool s_phases = CrowdBench.Arg("-crowd_phases", "0") != "0";
        private static readonly float s_phaseEvery = float.Parse(CrowdBench.Arg("-crowd_phaseevery", "0"), CultureInfo.InvariantCulture);
        private string MeasureCore(float[] a, double sum, float p99, float worst, int over33)
        {
            var inv = CultureInfo.InvariantCulture;
            return "Ø " + (a.Length / (sum / 1000.0)).ToString("0", inv) + " FPS, 1 % langsamste " + (1000f / p99).ToString("0", inv)
                + " FPS, schlimmster Frame " + worst.ToString("0", inv) + " ms, Frames ueber 33 ms: " + over33 + " von " + a.Length
                + " (" + (sum / 1000.0).ToString("0", inv) + " s)";
        }

        private void Mark(int i, string verdict)
        {
            var t = m_tests[i];
            t.Result = verdict;
            if (m_active == i) t.Stats = Measure();
            Save();
            Msg(t.Name + ": " + verdict + " gespeichert");
        }

        private void Save()
        {
            if (m_file == null) return;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine((ShowMode ? "# Spieltest Event-Show " : "# Spieltest 1000 Spieler ") + DateTime.Now.ToString("dd.MM.yyyy HH:mm"));
                sb.AppendLine();
                sb.AppendLine("Spieler geladen: " + (CrowdLod.I != null ? CrowdLod.I.Remote : 0));
                sb.AppendLine();
                foreach (var t in m_tests)
                {
                    sb.AppendLine("## " + t.Name + ": " + (t.Result == "" ? "(offen)" : t.Result));
                    if (t.Note.Trim() != "") sb.AppendLine("Notiz: " + t.Note.Trim());
                    if (t.Stats != "") sb.AppendLine("Gemessen: " + t.Stats);
                    sb.AppendLine();
                }
                File.WriteAllText(m_file, sb.ToString());
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Spieltest: speichern: " + e.Message); }
        }

        private void OnGUI()
        {
            if (CrowdDirector.Clean) return;
            if (!On) return;
            if (m_small == null)
            {
                m_small = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
                m_hintStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
                m_bold = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, richText = true };
            }
            if (Time.unscaledTime < m_msgUntil)
                GUI.Label(new Rect(20, 40, 900, 26), m_msg, m_bold);
            if (!Open)
            {
                GUI.Label(new Rect(12, Screen.height - 28, 700, 24), "F10: Testliste  |  FPS " + m_fpsShow.ToString("0") + "  |  schlimmster Frame " + m_worstShow.ToString("0") + " ms", m_small);
                return;
            }
            m_win = GUILayout.Window(918273, m_win, DrawWin, "Spieltest 1000 Spieler (F10 zu)");
        }

        private void DrawWin(int id)
        {
            int players = CrowdLod.I != null ? CrowdLod.I.Remote : 0;
            GUILayout.Label("FPS " + m_fpsShow.ToString("0") + "   |   schlimmster Frame (5 s) " + m_worstShow.ToString("0") + " ms   |   Spieler geladen " + players, m_bold);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Anzahl Bots:", GUILayout.Width(90));
            foreach (int n in new[] { 100, 300, 500, 1000 })
                if (GUILayout.Button(n.ToString(), GUILayout.Width(60))) { Control("bots " + n); Msg(n + " Bots bestellt"); }
            GUILayout.EndHorizontal();
            if (m_status != "") GUILayout.Label("Stand: " + m_status, m_hintStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Mobs weg", GUILayout.Width(100))) { StopMobs(); Control("killmobs"); }
            if (GUILayout.Button("Bauen aus", GUILayout.Width(100))) { Control("build 0"); Msg("Bauen aus"); }
            if (GUILayout.Button("Bots um mich", GUILayout.Width(120))) { Control("zonegen 0"); Control("formation ring"); Msg("Bots kommen zu dir"); }
            if (GUILayout.Button("Bot-Felsen weg", GUILayout.Width(130)) && Player.m_localPlayer != null) Msg(CrowdScenes.ClearBotJunk(Player.m_localPlayer.transform.position, 400f) + " Baeume/Felsen der Bots entfernt");
            GUILayout.EndHorizontal();
            m_scroll = GUILayout.BeginScrollView(m_scroll, GUILayout.Height(Mathf.Min(560f, Screen.height - 260f)));
            for (int i = 0; i < m_tests.Count; i++)
            {
                var t = m_tests[i];
                GUILayout.BeginVertical("box");
                string res = t.Result == "" ? "" : (t.Result == "passt" ? "  <color=#7CFC00>passt</color>" : "  <color=#FF6347>Problem</color>");
                GUILayout.Label((m_active == i ? "▶ " : "") + t.Name + res, m_bold);
                GUILayout.Label(t.Hint, m_hintStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Hinbringen", GUILayout.Width(110))) Bring(i);
                if (GUILayout.Button("Passt", GUILayout.Width(80))) Mark(i, "passt");
                if (GUILayout.Button("Problem", GUILayout.Width(80))) Mark(i, "Problem");
                GUILayout.Label("Notiz:", GUILayout.Width(40));
                string note = GUILayout.TextField(t.Note, GUILayout.MinWidth(150));
                if (note != t.Note) { t.Note = note; }
                GUILayout.EndHorizontal();
                if (t.Stats != "") GUILayout.Label("Gemessen: " + t.Stats, m_small);
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();
            if (GUILayout.Button("Notizen speichern")) { Save(); Msg("gespeichert"); }
            if (m_file != null) GUILayout.Label("Ergebnisse: " + m_file, m_small);
            GUI.DragWindow();
        }
    }

    // Nur im Spieltest: Testfigur anlegen, Maus frei und Spieler-Eingabe aus, solange die Testliste offen ist
    internal static class CrowdPlayPatches
    {
        [HarmonyPatch(typeof(FejdStartup), "ParseArguments")]
        [HarmonyPrefix]
        private static void ParseArgsPrefix()
        {
            try
            {
                string name = CrowdBench.Arg("-crowd_char", "spieltest").ToLowerInvariant();
                if (PlayerProfile.HaveProfile(name)) return;
                var prof = new PlayerProfile(name, FileHelpers.FileSource.Local);
                prof.SetName(CrowdBench.Arg("-crowd_charname", "Wikinger"));
                prof.m_firstSpawn = false;
                prof.Save();
                CrowdPlugin.Log.LogInfo("Spieltest: Testfigur angelegt: " + name);
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("Spieltest: Testfigur: " + e); }
        }

        [HarmonyPatch(typeof(GameCamera), "UpdateMouseCapture")]
        [HarmonyPrefix]
        private static bool MousePrefix()
        {
            if (!CrowdPlay.Open && !CrowdPlay.Auto) return true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            return false;
        }

        [HarmonyPatch(typeof(Character), "RPC_Damage")]
        [HarmonyPrefix]
        private static void CountHitOnMe(Character __instance)
        {
            if ((object)__instance != Player.m_localPlayer) return;
            CrowdPlay.HitsOnMe++;
            try { if (ShowFx.SeatLocked) ShowFx.SeatFree("getroffen"); } catch { }      // 19.12.: wer auf dem Sitzplatz angegriffen wird, kann sich wehren
        }

        [HarmonyPatch(typeof(PlayerController), "TakeInput")]
        [HarmonyPostfix]
        private static void ControllerInput(ref bool __result) { if (CrowdPlay.Open || CrowdPlay.Auto) __result = false; }

        // 19.12.: Sitzplatz-Sperre der Event-Show - laufen/springen/angreifen aus, umschauen (look) bleibt
        [HarmonyPatch(typeof(PlayerController), "TakeInput")]
        [HarmonyPostfix]
        private static void SeatLockInput(bool look, ref bool __result) { if (!look && ShowFx.SeatLocked) __result = false; }

        [HarmonyPatch(typeof(Player), "TakeInput")]
        [HarmonyPostfix]
        private static void PlayerInput(ref bool __result) { if (CrowdPlay.Open || CrowdPlay.Auto) __result = false; }
    }
}
