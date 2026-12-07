using UnityEngine;

namespace RustyCrowd
{
    // Test-Werkzeug: schwachen PC nachstellen (nur mit -crowd_fpscap N): jedes Bild wird kuenstlich auf mindestens 1/N s gestreckt
    // (Thread schlaeft den Rest). Funktioniert unabhaengig von Valheims eigener Bildraten-Begrenzung.
    internal class FpsCap : MonoBehaviour
    {
        public static int Cap;
        private float m_last;
        private void LateUpdate()
        {
            if (Cap <= 0) return;
            float frame = 1f / Cap;
            float now = Time.realtimeSinceStartup;
            float used = now - m_last;
            if (m_last > 0f && used < frame) System.Threading.Thread.Sleep(Mathf.Clamp((int)((frame - used) * 1000f), 0, 1000));
            m_last = Time.realtimeSinceStartup;
        }
    }
}
