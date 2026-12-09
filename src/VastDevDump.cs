using System;
using System.IO;
using System.Text;
using BepInEx;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RustyCrowd
{
    // nur mit -vastui_dev: Menue-Aufbau und Bilder auslesen (fuer das Vastheim-Logo)
    public static class VastDevDump
    {
        static string Dir => Path.Combine(Paths.BepInExRootPath, "vastui_dump");

        public static void Ui(Transform root, int maxDepth)
        {
            var sb = new StringBuilder();
            Walk(root, 0, maxDepth, "", sb);
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, "ui_" + root.name + ".txt"), sb.ToString());
            CrowdPlugin.Log.LogInfo("vastui_dev: UI-Liste " + root.name + " geschrieben (" + sb.Length + " Zeichen)");
        }

        static void Walk(Transform t, int d, int max, string path, StringBuilder sb)
        {
            string p = path.Length == 0 ? t.name : path + "/" + t.name;
            sb.Append(new string(' ', d * 2)).Append(t.name).Append(t.gameObject.activeSelf ? "" : " [aus]");
            var rt = t as RectTransform;
            if (rt != null) sb.Append("  size=").Append(rt.rect.width.ToString("0")).Append("x").Append(rt.rect.height.ToString("0"))
                               .Append(" pos=").Append(rt.anchoredPosition.x.ToString("0")).Append(",").Append(rt.anchoredPosition.y.ToString("0"))
                               .Append(" anch=").Append(rt.anchorMin.x.ToString("0.##")).Append(",").Append(rt.anchorMin.y.ToString("0.##")).Append("-").Append(rt.anchorMax.x.ToString("0.##")).Append(",").Append(rt.anchorMax.y.ToString("0.##"))
                               .Append(" piv=").Append(rt.pivot.x.ToString("0.##")).Append(",").Append(rt.pivot.y.ToString("0.##"))
                               .Append(" scale=").Append(t.localScale.x.ToString("0.##"));
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                sb.Append(" | ").Append(c.GetType().Name);
                if (c is Image im && im.sprite != null)
                    sb.Append("(sprite=").Append(im.sprite.name).Append(" tex=").Append(im.sprite.texture != null ? im.sprite.texture.name + " " + im.sprite.texture.width + "x" + im.sprite.texture.height + " " + im.sprite.texture.format : "-")
                      .Append(" rect=").Append(im.sprite.textureRect.x.ToString("0")).Append(",").Append(im.sprite.textureRect.y.ToString("0")).Append(",").Append(im.sprite.textureRect.width.ToString("0")).Append(",").Append(im.sprite.textureRect.height.ToString("0"))
                      .Append(" mat=").Append(im.material != null ? im.material.name + "/" + (im.material.shader != null ? im.material.shader.name : "-") : "-")
                      .Append(" col=").Append(ColorUtility.ToHtmlStringRGBA(im.color)).Append(")");
                else if (c is RawImage ri) sb.Append("(tex=").Append(ri.texture != null ? ri.texture.name : "-").Append(")");
                else if (c is TMP_Text tx) sb.Append("(\"").Append((tx.text ?? "").Replace("\n", "\\n")).Append("\" font=").Append(tx.font != null ? tx.font.name : "-").Append(" size=").Append(tx.fontSize.ToString("0.#")).Append(" mat=").Append(tx.fontSharedMaterial != null ? tx.fontSharedMaterial.name : "-").Append(" col=").Append(ColorUtility.ToHtmlStringRGBA(tx.color)).Append(")");
                else if (c is Text ut) sb.Append("(\"").Append(ut.text).Append("\")");
                else if (c is Animator an) sb.Append("(ctrl=").Append(an.runtimeAnimatorController != null ? an.runtimeAnimatorController.name : "-").Append(")");
                else if (c is LayoutGroup lg) sb.Append("(spacing=").Append(lg is HorizontalOrVerticalLayoutGroup hv ? hv.spacing.ToString("0") : "-").Append(")");
            }
            sb.Append("   <").Append(p).Append(">\n");
            if (d >= max) return;
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), d + 1, max, p, sb);
        }

        // Alle Bilder unter root, deren Name 'part' enthaelt, als PNG (ganzer Sprite-Ausschnitt)
        public static void Images(Transform root, string part)
        {
            Directory.CreateDirectory(Dir); int n = 0;
            foreach (var im in root.GetComponentsInChildren<Image>(true))
            {
                if (im.sprite == null || im.sprite.texture == null) continue;
                if (part.Length > 0 && im.gameObject.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0 && im.sprite.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var r = im.sprite.textureRect;
                var png = Read(im.sprite.texture, (int)r.x, (int)r.y, (int)r.width, (int)r.height, false);
                if (png == null) continue;
                File.WriteAllBytes(Path.Combine(Dir, "img_" + Clean(im.gameObject.name) + "_" + Clean(im.sprite.name) + ".png"), png); n++;
            }
            CrowdPlugin.Log.LogInfo("vastui_dev: " + n + " Bilder geschrieben");
        }

        // Schrift-Atlas (SDF) plus Glyphen-Rechtecke der gewuenschten Zeichen
        public static void Font(string name, string chars)
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f == null || f.name != name) continue;
                var tex = f.atlasTexture; if (tex == null) continue;
                var png = Read(tex, 0, 0, tex.width, tex.height, true);
                if (png != null) File.WriteAllBytes(Path.Combine(Dir, "font_" + Clean(name) + ".png"), png);
                var sb = new StringBuilder();
                sb.Append("atlas ").Append(tex.width).Append("x").Append(tex.height).Append(" padding ").Append(f.atlasPadding)
                  .Append(" pointSize ").Append(f.faceInfo.pointSize).Append(" ascent ").Append(f.faceInfo.ascentLine).Append(" baseline ").Append(f.faceInfo.baseline).Append(" capHeight ").Append(f.faceInfo.capLine).Append("\n");
                foreach (char ch in chars)
                {
                    if (f.characterLookupTable != null && f.characterLookupTable.TryGetValue(ch, out var c) && c.glyph != null)
                    {
                        var g = c.glyph; var gr = g.glyphRect; var m = g.metrics;
                        sb.Append(ch).Append(" rect ").Append(gr.x).Append(" ").Append(gr.y).Append(" ").Append(gr.width).Append(" ").Append(gr.height)
                          .Append(" metrics w ").Append(m.width).Append(" h ").Append(m.height).Append(" bx ").Append(m.horizontalBearingX).Append(" by ").Append(m.horizontalBearingY).Append(" adv ").Append(m.horizontalAdvance).Append("\n");
                    }
                    else sb.Append(ch).Append(" fehlt\n");
                }
                File.WriteAllText(Path.Combine(Dir, "font_" + Clean(name) + ".txt"), sb.ToString());
                CrowdPlugin.Log.LogInfo("vastui_dev: Schrift " + name + " geschrieben");
                return;
            }
            CrowdPlugin.Log.LogInfo("vastui_dev: Schrift " + name + " nicht gefunden");
        }

        static byte[] Read(Texture tex, int x, int y, int w, int h, bool alphaToGray)
        {
            RenderTexture rt = null, prev = RenderTexture.active;
            try
            {
                rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var o = new Texture2D(w, h, TextureFormat.RGBA32, false);
                o.ReadPixels(new Rect(x, y, w, h), 0, 0); o.Apply();
                if (alphaToGray)
                {
                    var px = o.GetPixels32();
                    for (int i = 0; i < px.Length; i++) { byte a = px[i].a; px[i] = new Color32(a, a, a, 255); }
                    o.SetPixels32(px); o.Apply();
                }
                var png = o.EncodeToPNG(); UnityEngine.Object.Destroy(o);
                return png;
            }
            catch (Exception e) { CrowdPlugin.Log.LogWarning("vastui_dev Bild lesen: " + e.Message); return null; }
            finally { RenderTexture.active = prev; if (rt != null) RenderTexture.ReleaseTemporary(rt); }
        }

        static string Clean(string s) { var sb = new StringBuilder(); foreach (char c in s ?? "") sb.Append(char.IsLetterOrDigit(c) ? c : '_'); return sb.ToString(); }
    }
}
