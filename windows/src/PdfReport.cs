using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CamFinder
{
    /// <summary>
    /// Writes the device report straight to a PDF file — no printer, browser or extra software needed.
    /// Letter landscape, standard Helvetica (so text is selectable / searchable), camera snapshots embedded
    /// as JPEG as-is, header row repeated on every page, "page X of Y" footer.
    /// </summary>
    public static class PdfReport
    {
        private const float PW = 792f, PH = 612f, M = 36f;          // Letter landscape, ½" margins
        private const float FS = 8.5f, LH = 10.5f, PADX = 4f, PADY = 4f;
        private const float THUMB_W = 120f, THUMB_MAX_H = 90f;      // one picture per camera
        private const float MULTI_W = 58f, GAP = 4f;                // several heads: 2 per row
        private const float FOOTER = 18f;

        private class Img { public byte[] Jpeg; public int W, H, Comps; public int Obj; public string Name; }

        public static byte[] Build(List<string> cols, List<Device> devs, IDictionary<string, List<string>> snaps)
        {
            return Build(cols, devs, new ReportData { SnapOf = d => { List<string> l; return snaps != null && snaps.TryGetValue(d.Key, out l) ? l : null; } });
        }

        public static byte[] Build(List<string> cols, List<Device> devs, ReportData data)
        {
            // ---- images ----
            var imgs = new List<Img>();
            var devImgs = new Dictionary<Device, List<Img>>();      // per device, per head (null = no picture)
            bool anyMulti = false;
            bool snapCol = cols.Contains(ExportForm.SnapCol);
            foreach (var d in devs)
            {
                List<string> list = snapCol ? data.SnapOf(d) : null;
                if (list == null || list.Count == 0) continue;
                var row = new List<Img>();
                foreach (var b64 in list)
                {
                    Img im = null;
                    if (b64 != null)
                    {
                        try
                        {
                            byte[] j = Convert.FromBase64String(b64);
                            int w, h, c;
                            if (JpegSize(j, out w, out h, out c)) { im = new Img { Jpeg = j, W = w, H = h, Comps = c }; imgs.Add(im); }
                        }
                        catch { }
                    }
                    row.Add(im);
                }
                if (row.Exists(x => x != null)) { devImgs[d] = row; if (row.Count > 1) anyMulti = true; }
            }

            // ---- column widths ----
            int nc = cols.Count;
            var widths = new float[nc];
            float avail = PW - 2 * M;
            float snapW = anyMulti ? 2 * MULTI_W + GAP + 2 * PADX : THUMB_W + 2 * PADX;
            float textNatural = 0, fixedW = 0;
            for (int i = 0; i < nc; i++)
            {
                if (cols[i] == ExportForm.SnapCol) { widths[i] = snapW; fixedW += snapW; continue; }
                float w = Width(Header(cols[i]), true, FS);
                foreach (var d in devs) w = Math.Max(w, Width(data.Cell(d, cols[i]), false, FS));
                widths[i] = Math.Max(28f, w + 2 * PADX + 1f);
                textNatural += widths[i];
            }
            float textAvail = avail - fixedW;
            if (textNatural > textAvail)
            {
                // Too wide: short columns (IP, MAC, serial, brand…) keep their full width; only the longest
                // ones are capped and wrap. Find the cap C where sum(min(natural, C)) fits the page.
                float lo = 36f, hi = 0;
                for (int i = 0; i < nc; i++) if (cols[i] != ExportForm.SnapCol) hi = Math.Max(hi, widths[i]);
                for (int it = 0; it < 40; it++)
                {
                    float mid = (lo + hi) / 2f, sum = 0;
                    for (int i = 0; i < nc; i++) if (cols[i] != ExportForm.SnapCol) sum += Math.Min(widths[i], mid);
                    if (sum > textAvail) hi = mid; else lo = mid;
                }
                for (int i = 0; i < nc; i++) if (cols[i] != ExportForm.SnapCol) widths[i] = Math.Min(widths[i], lo);
            }
            else if (textNatural > 0)
            {
                float scale = textAvail / textNatural;            // room to spare: spread it to fill the width
                for (int i = 0; i < nc; i++)
                    if (cols[i] != ExportForm.SnapCol) widths[i] = widths[i] * scale;
            }

            // ---- row heights ----
            var hdrLines = new List<string>[nc];
            float hdrH = 0;
            for (int i = 0; i < nc; i++)
            {
                hdrLines[i] = Wrap(Header(cols[i]), widths[i] - 2 * PADX, true);
                hdrH = Math.Max(hdrH, hdrLines[i].Count * LH);
            }
            hdrH += 2 * PADY;

            var rowLines = new List<List<string>[]>();
            var rowH = new List<float>();
            foreach (var d in devs)
            {
                var lines = new List<string>[nc];
                float h = LH;
                for (int i = 0; i < nc; i++)
                {
                    if (cols[i] == ExportForm.SnapCol) { h = Math.Max(h, SnapHeight(devImgs, d)); continue; }
                    lines[i] = Wrap(data.Cell(d, cols[i]), widths[i] - 2 * PADX, false);
                    h = Math.Max(h, lines[i].Count * LH);
                }
                rowLines.Add(lines);
                rowH.Add(h + 2 * PADY);
            }

            // ---- pagination ----
            float titleH = 34f;
            var pages = new List<List<int>>();
            var cur = new List<int>();
            float y = PH - M - titleH - hdrH;
            float bottom = M + FOOTER;
            for (int r = 0; r < devs.Count; r++)
            {
                if (y - rowH[r] < bottom && cur.Count > 0) { pages.Add(cur); cur = new List<int>(); y = PH - M - hdrH; }
                cur.Add(r); y -= rowH[r];
            }
            pages.Add(cur);

            // ---- assemble the PDF ----
            var pdf = new PdfWriter();
            int catalog = pdf.Reserve(), pagesObj = pdf.Reserve(), f1 = pdf.Reserve(), f2 = pdf.Reserve();
            pdf.Set(f1, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
            pdf.Set(f2, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
            int k = 0;
            foreach (var im in imgs)
            {
                im.Obj = pdf.Reserve(); im.Name = "Im" + (++k);
                string cs = im.Comps == 1 ? "/DeviceGray" : im.Comps == 4 ? "/DeviceCMYK" : "/DeviceRGB";
                pdf.SetStream(im.Obj, "<< /Type /XObject /Subtype /Image /Width " + im.W + " /Height " + im.H +
                              " /ColorSpace " + cs + " /BitsPerComponent 8 /Filter /DCTDecode" +
                              (im.Comps == 4 ? " /Decode [1 0 1 0 1 0 1 0]" : "") + " /Length " + im.Jpeg.Length + " >>", im.Jpeg);
            }
            var xobj = new StringBuilder();
            foreach (var im in imgs) xobj.Append("/" + im.Name + " " + im.Obj + " 0 R ");
            string resources = "<< /Font << /F1 " + f1 + " 0 R /F2 " + f2 + " 0 R >>" +
                               (imgs.Count > 0 ? " /XObject << " + xobj + ">>" : "") + " >>";

            string date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var kids = new List<int>();
            for (int p = 0; p < pages.Count; p++)
            {
                var c = new StringBuilder();
                float top = PH - M;
                if (p == 0)
                {
                    Text(c, M, top - 15, data.Title, true, 15f, 0f);
                    Text(c, M, top - 28, date + "  ·  " + devs.Count + " " + (devs.Count == 1 ? L.T("device") : L.T("devices")) +
                                         (string.IsNullOrEmpty(data.Subtitle) ? "" : "  ·  " + data.Subtitle), false, 9f, 0.4f);
                    top -= titleH;
                }
                // header row
                float x = M;
                c.Append("0.94 g\n").Append(F(M)).Append(' ').Append(F(top - hdrH)).Append(' ').Append(F(avail)).Append(' ').Append(F(hdrH)).Append(" re f\n");
                for (int i = 0; i < nc; i++)
                {
                    CellBorder(c, x, top - hdrH, widths[i], hdrH);
                    float by = top - PADY - FS;
                    foreach (var ln in hdrLines[i]) { Text(c, x + PADX, by, ln, true, FS, 0f); by -= LH; }
                    x += widths[i];
                }
                top -= hdrH;
                // rows
                int zebra = 0;
                foreach (int r in pages[p])
                {
                    var d = devs[r]; float h = rowH[r];
                    bool bad = data.IsConflict(d), chg = !bad && data.IsChanged(d);
                    if (bad || chg)       // red = same IP on two devices, yellow = IP changed between parts
                        c.Append(bad ? "1 0.84 0.84 rg\n" : "1 0.957 0.8 rg\n").Append(F(M)).Append(' ').Append(F(top - h)).Append(' ').Append(F(avail)).Append(' ').Append(F(h)).Append(" re f\n");
                    else if ((zebra & 1) == 1)
                        c.Append("0.985 g\n").Append(F(M)).Append(' ').Append(F(top - h)).Append(' ').Append(F(avail)).Append(' ').Append(F(h)).Append(" re f\n");
                    zebra++;
                    x = M;
                    for (int i = 0; i < nc; i++)
                    {
                        CellBorder(c, x, top - h, widths[i], h);
                        if (cols[i] == ExportForm.SnapCol) DrawSnap(c, devImgs, d, x, top, widths[i], h);
                        else
                        {
                            var lines = rowLines[r][i];
                            float block = lines.Count * LH;
                            float by = top - PADY - (h - 2 * PADY - block) / 2f - FS;   // vertically centred
                            foreach (var ln in lines) { Text(c, x + PADX, by, ln, false, FS, 0f); by -= LH; }
                        }
                        x += widths[i];
                    }
                    top -= h;
                }
                // footer
                string foot = L.T("TotalCamFinder report  ·  page {0} of {1}", p + 1, pages.Count);
                Text(c, PW - M - Width(foot, false, 8f), M - 2, foot, false, 8f, 0.5f);

                int content = pdf.Reserve();
                byte[] cb = Encoding.ASCII.GetBytes(c.ToString());
                pdf.SetStream(content, "<< /Length " + cb.Length + " >>", cb);
                int page = pdf.Reserve();
                pdf.Set(page, "<< /Type /Page /Parent " + pagesObj + " 0 R /MediaBox [0 0 " + F(PW) + " " + F(PH) + "] /Resources " +
                              resources + " /Contents " + content + " 0 R >>");
                kids.Add(page);
            }
            var kb = new StringBuilder();
            foreach (var kd in kids) kb.Append(kd).Append(" 0 R ");
            pdf.Set(pagesObj, "<< /Type /Pages /Kids [" + kb + "] /Count " + kids.Count + " >>");
            pdf.Set(catalog, "<< /Type /Catalog /Pages " + pagesObj + " 0 R >>");
            return pdf.Finish(catalog, "TotalCamFinder report " + date);
        }

        private static string Header(string col) { return L.T(col == ExportForm.SnapCol ? "Snapshot" : col); }

        // ---- snapshot cell -------------------------------------------------------------------------

        private static float SnapHeight(Dictionary<Device, List<Img>> devImgs, Device d)
        {
            List<Img> row;
            if (!devImgs.TryGetValue(d, out row)) return LH;
            if (row.Count == 1) { var im = row[0]; return Math.Min(THUMB_MAX_H, THUMB_W * im.H / Math.Max(1f, im.W)); }
            float th = 0;
            foreach (var im in row) th = Math.Max(th, im == null ? MULTI_W * 9f / 16f : MULTI_W * im.H / Math.Max(1f, im.W));
            th = Math.Min(th, MULTI_W);
            int rows = (row.Count + 1) / 2;
            return rows * th + (rows - 1) * GAP;
        }

        private static void DrawSnap(StringBuilder c, Dictionary<Device, List<Img>> devImgs, Device d, float x, float top, float w, float h)
        {
            List<Img> row;
            if (!devImgs.TryGetValue(d, out row))
            {
                string dash = "—";
                Text(c, x + (w - Width(dash, false, FS)) / 2f, top - h / 2f - FS / 2f + 1, dash, false, FS, 0.6f);
                return;
            }
            float innerH = h - 2 * PADY;
            if (row.Count == 1)
            {
                var im = row[0];
                float iw = THUMB_W, ih = THUMB_W * im.H / Math.Max(1f, im.W);
                if (ih > THUMB_MAX_H) { iw = iw * THUMB_MAX_H / ih; ih = THUMB_MAX_H; }
                float ix = x + PADX + (w - 2 * PADX - iw) / 2f, iy = top - PADY - (innerH - ih) / 2f - ih;
                c.Append("q ").Append(F(iw)).Append(" 0 0 ").Append(F(ih)).Append(' ').Append(F(ix)).Append(' ').Append(F(iy)).Append(" cm /").Append(im.Name).Append(" Do Q\n");
                return;
            }
            float th = SnapHeight(devImgs, d);
            int rows = (row.Count + 1) / 2;
            float cellH = (th - (rows - 1) * GAP) / rows;
            float y0 = top - PADY - (innerH - th) / 2f;
            for (int i = 0; i < row.Count; i++)
            {
                float cx = x + PADX + (i % 2) * (MULTI_W + GAP);
                float cy = y0 - (i / 2) * (cellH + GAP) - cellH;
                var im = row[i];
                if (im == null)
                {
                    c.Append("0.92 g ").Append(F(cx)).Append(' ').Append(F(cy)).Append(' ').Append(F(MULTI_W)).Append(' ').Append(F(cellH)).Append(" re f\n");
                    string t = L.T("head {0} —", i + 1);
                    Text(c, cx + (MULTI_W - Width(t, false, 7f)) / 2f, cy + cellH / 2f - 2.5f, t, false, 7f, 0.55f);
                    continue;
                }
                float iw = MULTI_W, ih = MULTI_W * im.H / Math.Max(1f, im.W);
                if (ih > cellH) { iw = iw * cellH / ih; ih = cellH; }
                float ix = cx + (MULTI_W - iw) / 2f, iy = cy + (cellH - ih) / 2f;
                c.Append("q ").Append(F(iw)).Append(" 0 0 ").Append(F(ih)).Append(' ').Append(F(ix)).Append(' ').Append(F(iy)).Append(" cm /").Append(im.Name).Append(" Do Q\n");
            }
        }

        private static void CellBorder(StringBuilder c, float x, float y, float w, float h)
        {
            c.Append("0.5 w 0.78 G ").Append(F(x)).Append(' ').Append(F(y)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re S\n");
        }

        // ---- text ----------------------------------------------------------------------------------

        private static void Text(StringBuilder c, float x, float y, string s, bool bold, float size, float gray)
        {
            if (string.IsNullOrEmpty(s)) return;
            c.Append(F(gray)).Append(" g BT /").Append(bold ? "F2 " : "F1 ").Append(F(size)).Append(" Tf ")
             .Append(F(x)).Append(' ').Append(F(y)).Append(" Td (").Append(PdfString(s)).Append(") Tj ET\n");
        }

        private static List<string> Wrap(string s, float maxW, bool bold)
        {
            var lines = new List<string>();
            s = (s ?? "").Replace("\r", "");
            foreach (var para in s.Split('\n'))
            {
                string line = "";
                foreach (var word in para.Split(' '))
                {
                    string cand = line.Length == 0 ? word : line + " " + word;
                    if (Width(cand, bold, FS) <= maxW) { line = cand; continue; }
                    if (line.Length > 0) { lines.Add(line); line = ""; }
                    // a single word wider than the cell: break it by characters
                    string w = word;
                    while (Width(w, bold, FS) > maxW && w.Length > 1)
                    {
                        int n = w.Length - 1;
                        while (n > 1 && Width(w.Substring(0, n), bold, FS) > maxW) n--;
                        lines.Add(w.Substring(0, n)); w = w.Substring(n);
                    }
                    line = w;
                }
                lines.Add(line);
            }
            if (lines.Count == 0) lines.Add("");
            return lines;
        }

        internal static float Width(string s, bool bold, float size)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int[] t = bold ? HelvB : Helv;
            int sum = 0;
            foreach (byte b in WinAnsi(s))
            {
                if (b >= 32 && b <= 126) sum += t[b - 32];
                else if (b == 0x97 || b == 0x85) sum += 1000;
                else if (b == 0xB7) sum += 278;
                else if (b == 0x95) sum += 350;
                else sum += 556;
            }
            return sum * size / 1000f;
        }

        private static byte[] WinAnsi(string s)
        {
            var o = new List<byte>(s.Length);
            foreach (char ch in s)
            {
                int c = ch;
                if (c < 128) o.Add((byte)c);
                else if (c >= 0xA0 && c <= 0xFF) o.Add((byte)c);
                else if (c == 0x2014) o.Add(0x97); else if (c == 0x2013) o.Add(0x96);
                else if (c == 0x2026) o.Add(0x85); else if (c == 0x2019) o.Add(0x92);
                else if (c == 0x2018) o.Add(0x91); else if (c == 0x201C) o.Add(0x93);
                else if (c == 0x201D) o.Add(0x94); else if (c == 0x2022) o.Add(0x95);
                else if (c == 0x20AC) o.Add(0x80);
                else if (c == 0x2192) { o.Add((byte)'-'); o.Add((byte)'>'); }
                else if (c == 0x0219 || c == 0x015F) o.Add((byte)'s'); else if (c == 0x0218 || c == 0x015E) o.Add((byte)'S');
                else if (c == 0x021B || c == 0x0163) o.Add((byte)'t'); else if (c == 0x021A || c == 0x0162) o.Add((byte)'T');
                else if (c == 0x0103) o.Add((byte)'a'); else if (c == 0x0102) o.Add((byte)'A');
                else o.Add((byte)'?');
            }
            return o.ToArray();
        }

        private static string PdfString(string s)
        {
            var sb = new StringBuilder();
            foreach (byte b in WinAnsi(s))
            {
                if (b == (byte)'(' || b == (byte)')' || b == (byte)'\\') sb.Append('\\').Append((char)b);
                else if (b < 32 || b > 126) sb.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
                else sb.Append((char)b);
            }
            return sb.ToString();
        }

        private static string F(float v) { return Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture); }

        // ---- JPEG size (from the SOF marker; the picture itself is embedded untouched) -----------

        internal static bool JpegSize(byte[] j, out int w, out int h, out int comps)
        {
            w = h = comps = 0;
            if (j.Length < 4 || j[0] != 0xFF || j[1] != 0xD8) return false;
            int i = 2;
            while (i + 9 < j.Length)
            {
                if (j[i] != 0xFF) { i++; continue; }
                byte m = j[i + 1];
                if (m == 0xFF) { i++; continue; }
                if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
                int len = (j[i + 2] << 8) | j[i + 3];
                bool sof = m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC;
                if (sof)
                {
                    h = (j[i + 5] << 8) | j[i + 6];
                    w = (j[i + 7] << 8) | j[i + 8];
                    comps = j[i + 9];
                    return w > 0 && h > 0;
                }
                i += 2 + len;
            }
            return false;
        }

        // ---- tiny PDF object writer ------------------------------------------------------------

        private class PdfWriter
        {
            private readonly List<byte[]> _objs = new List<byte[]>();
            public int Reserve() { _objs.Add(null); return _objs.Count; }
            public void Set(int id, string dict) { _objs[id - 1] = Encoding.ASCII.GetBytes(dict); }
            public void SetStream(int id, string dict, byte[] data)
            {
                var ms = new MemoryStream();
                var a = Encoding.ASCII.GetBytes(dict + "\nstream\n"); ms.Write(a, 0, a.Length);
                ms.Write(data, 0, data.Length);
                var b = Encoding.ASCII.GetBytes("\nendstream"); ms.Write(b, 0, b.Length);
                _objs[id - 1] = ms.ToArray();
            }
            public byte[] Finish(int catalog, string title)
            {
                int info = Reserve();
                Set(info, "<< /Title (" + PdfString(title) + ") /Producer (TotalCamFinder) >>");
                var ms = new MemoryStream();
                Action<string> w = s => { var b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); };
                w("%PDF-1.4\n");
                ms.Write(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' }, 0, 6);
                var offs = new long[_objs.Count];
                for (int i = 0; i < _objs.Count; i++)
                {
                    offs[i] = ms.Position;
                    w((i + 1) + " 0 obj\n");
                    var o = _objs[i] ?? Encoding.ASCII.GetBytes("null");
                    ms.Write(o, 0, o.Length);
                    w("\nendobj\n");
                }
                long xref = ms.Position;
                w("xref\n0 " + (_objs.Count + 1) + "\n0000000000 65535 f \n");
                foreach (var o in offs) w(o.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
                w("trailer\n<< /Size " + (_objs.Count + 1) + " /Root " + catalog + " 0 R /Info " + info + " 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                return ms.ToArray();
            }
        }

        // Helvetica / Helvetica-Bold advance widths (1/1000 em) for ASCII 32..126 — standard Adobe metrics.
        private static readonly int[] Helv = {
            278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,
            556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
            1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,
            667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
            333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,
            556,556,333,500,278,556,500,722,500,500,500,334,260,334,584 };
        private static readonly int[] HelvB = {
            278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,
            556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,
            975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,
            667,778,722,667,611,722,667,944,667,667,611,333,278,333,584,556,
            333,556,611,556,611,556,333,611,611,278,278,556,278,889,611,611,
            611,611,389,556,333,611,556,778,556,556,500,389,280,389,584 };
    }
}
