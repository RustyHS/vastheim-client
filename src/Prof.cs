using System.Diagnostics;

namespace RustyCrowd
{
    // Billige Zeitmessung pro Teilsystem: Durchschnitt und schlimmster Frame (fuer Ruckler-Suche)
    internal static class Prof
    {
        public const int Tiers = 0, Refresh = 1, ImpBake = 2, Budget = 3, LatePre = 4, Par = 5, Submit = 6, Coll = 7, Net = 8, Create = 9;
        public static readonly string[] Names = { "tiers", "refresh", "impbake", "budget", "latepre", "par", "submit", "coll", "net", "create" };
        private static readonly long[] s_start = new long[Names.Length], s_frame = new long[Names.Length], s_total = new long[Names.Length], s_max = new long[Names.Length];
        private static readonly int[] s_count = new int[Names.Length];
        public static int Frames;
        private static int s_lastFrame = -1;

        public static void B(int i) { s_start[i] = Stopwatch.GetTimestamp(); }
        public static void E(int i) { s_frame[i] += Stopwatch.GetTimestamp() - s_start[i]; s_count[i]++; }

        public static void FrameEnd(int frame)
        {
            if (frame == s_lastFrame) return;
            s_lastFrame = frame;
            for (int i = 0; i < Names.Length; i++)
            {
                s_total[i] += s_frame[i];
                if (s_frame[i] > s_max[i]) s_max[i] = s_frame[i];
                s_frame[i] = 0;
            }
            Frames++;
        }

        // Werte des laufenden Frames (fuer die Ruckler-Liste)
        public static string Current()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < Names.Length; i++)
            {
                double ms = Ms(s_frame[i]);
                if (ms >= 0.5) sb.Append(Names[i]).Append('=').Append(ms.ToString("0.0")).Append(' ');
            }
            return sb.ToString();
        }

        public static void Reset()
        {
            for (int i = 0; i < Names.Length; i++) { s_total[i] = 0; s_max[i] = 0; s_count[i] = 0; }
            Frames = 0;
        }

        private static double Ms(long t) => t * 1000.0 / Stopwatch.Frequency;
        public static double AvgMs(int i) => Frames > 0 ? Ms(s_total[i]) / Frames : 0;
        public static double MaxMs(int i) => Ms(s_max[i]);
        public static int Count(int i) => s_count[i];
    }
}
