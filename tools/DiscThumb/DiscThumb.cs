// DiscThumb - per-user Explorer thumbnail provider for DiscImageStudio files
//   .discproj      -> embedded thumbnailPngBase64 (256x256 PNG)
//   .iso           -> thumbnail of sibling <name>.discproj (+ RGBK / NRZI badge)
//   *.iso.json     -> small info card rendered from the metadata JSON
// Compiled with: csc /target:library /codepage:65001 /r:System.dll /r:System.Drawing.dll DiscThumb.cs

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

[assembly: AssemblyTitle("DiscThumb")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: ComVisible(false)]

namespace DiscThumb
{
    [ComImport, ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    public interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841")]
    public interface IInitializeWithItem
    {
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint grfMode);
    }

    [ComImport, ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("b7d14566-0509-4cce-a71b-8db0d8cccb5a")]
    public interface IInitializeWithFile
    {
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STATSTG
    {
        public IntPtr pwcsName;
        public uint type;
        public long cbSize;
        public long mtime;
        public long ctime;
        public long atime;
        public uint grfMode;
        public uint grfLocksSupported;
        public Guid clsid;
        public uint grfStateBits;
        public uint reserved;
    }

    [ComImport, ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000000c-0000-0000-C000-000000000046")]
    public interface IStream
    {
        [PreserveSig] int Read(IntPtr pv, int cb, out int pcbRead);
        [PreserveSig] int Write(IntPtr pv, int cb, out int pcbWritten);
        [PreserveSig] int Seek(long dlibMove, int dwOrigin, out long plibNewPosition);
        [PreserveSig] int SetSize(long libNewSize);
        [PreserveSig] int CopyTo(IStream pstm, long cb, out long pcbRead, out long pcbWritten);
        [PreserveSig] int Commit(int grfCommitFlags);
        [PreserveSig] int Revert();
        [PreserveSig] int LockRegion(long libOffset, long cb, int dwLockType);
        [PreserveSig] int UnlockRegion(long libOffset, long cb, int dwLockType);
        [PreserveSig] int Stat(out STATSTG pstatstg, int grfStatFlag);
        [PreserveSig] int Clone(out IStream ppstm);
    }

    [ComImport, ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
    public interface IInitializeWithStream
    {
        [PreserveSig] int Initialize(IStream pstream, uint grfMode);
    }

    [ComImport, ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("e357fccd-a995-4576-b01f-234630154e96")]
    public interface IThumbnailProvider
    {
        [PreserveSig] int GetThumbnail(uint cx, out IntPtr phbmp, out uint pdwAlpha);
    }

    [ComVisible(true), Guid("7C4E5B2A-9F1D-4D3B-8A6E-1B2C3D4E5F60"), ClassInterface(ClassInterfaceType.None)]
    public sealed class DiscThumbProvider : IThumbnailProvider, IInitializeWithItem, IInitializeWithFile
    {
        private const int E_FAIL = unchecked((int)0x80004005);
        private const uint SIGDN_FILESYSPATH = 0x80058000;
        private string _path;
        private byte[] _bytes;

        static DiscThumbProvider()
        {
            Log("static ctor");
        }

        public DiscThumbProvider()
        {
            Log("ctor");
        }

        public int Initialize(IShellItem psi, uint grfMode)
        {
            Log("Initialize(item) called");
            try
            {
                if (psi == null) { Log("Initialize(item): psi is null"); return E_FAIL; }
                string p;
                int hr = psi.GetDisplayName(SIGDN_FILESYSPATH, out p);
                Log("Initialize(item): GetDisplayName hr=0x" + hr.ToString("X8") + " path=" + p);
                if (hr != 0 || string.IsNullOrEmpty(p)) return E_FAIL;
                _path = p;
                return 0;
            }
            catch (Exception ex) { Log("Initialize(item) EX: " + ex); return E_FAIL; }
        }

        public int Initialize(string pszFilePath, uint grfMode)
        {
            Log("Initialize(file) called path=" + pszFilePath);
            try
            {
                if (string.IsNullOrEmpty(pszFilePath)) return E_FAIL;
                _path = pszFilePath;
                return 0;
            }
            catch (Exception ex) { Log("Initialize(file) EX: " + ex); return E_FAIL; }
        }

        public int Initialize(IStream pstream, uint grfMode)
        {
            Log("Initialize(stream) called");
            try
            {
                if (pstream == null) { Log("Initialize(stream): null stream"); return E_FAIL; }
                string name = null;
                long cbSize = -1;
                STATSTG st;
                int hr = pstream.Stat(out st, 1); // STATFLAG_NONAME
                if (hr == 0)
                {
                    cbSize = st.cbSize;
                    if (st.pwcsName != IntPtr.Zero)
                    {
                        name = Marshal.PtrToStringUni(st.pwcsName);
                        Marshal.FreeCoTaskMem(st.pwcsName);
                    }
                }
                Log("Initialize(stream): stat hr=0x" + hr.ToString("X8") + " cbSize=" + cbSize + " name=[" + (name ?? "") + "]");
                if (!string.IsNullOrEmpty(name) && Path.IsPathRooted(name) && File.Exists(name))
                {
                    _path = name;
                    return 0;
                }
                if (cbSize > 32L * 1024 * 1024) { Log("Initialize(stream): too large and no path, giving up"); return E_FAIL; }
                _bytes = ReadStreamAll(pstream);
                Log("Initialize(stream): read bytes=" + (_bytes == null ? -1 : _bytes.Length));
                if (_bytes == null || _bytes.Length == 0) return E_FAIL;
                return 0;
            }
            catch (Exception ex) { Log("Initialize(stream) EX: " + ex); return E_FAIL; }
        }

        private static byte[] ReadStreamAll(IStream s)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    GCHandle h = GCHandle.Alloc(buf, GCHandleType.Pinned);
                    try
                    {
                        IntPtr p = h.AddrOfPinnedObject();
                        while (ms.Length < 32L * 1024 * 1024)
                        {
                            int read;
                            int hr = s.Read(p, buf.Length, out read);
                            if (hr != 0 || read <= 0) break;
                            ms.Write(buf, 0, read);
                        }
                    }
                    finally { h.Free(); }
                    return ms.ToArray();
                }
            }
            catch (Exception ex) { Log("ReadStreamAll EX: " + ex); return null; }
        }

        internal static void Log(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + SafeProc() + "] " + s;
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscThumb");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "log.txt"), line + "\r\n", Encoding.UTF8);
            }
            catch { }
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Software\\DiscThumb"))
                {
                    if (k != null)
                    {
                        object n = k.GetValue("count");
                        int c = (n is int) ? ((int)n + 1) : 1;
                        k.SetValue("count", c, Microsoft.Win32.RegistryValueKind.DWord);
                        k.SetValue("last", line, Microsoft.Win32.RegistryValueKind.String);
                    }
                }
            }
            catch { }
        }

        private static string SafeProc()
        {
            try
            {
                Process pr = Process.GetCurrentProcess();
                return pr.ProcessName + "/" + (IntPtr.Size * 8) + "pid" + pr.Id;
            }
            catch { return "?"; }
        }

        public int GetThumbnail(uint cx, out IntPtr phbmp, out uint pdwAlpha)
        {
            phbmp = IntPtr.Zero;
            pdwAlpha = 2; // WTSAT_ARGB
            Log("GetThumbnail cx=" + cx + " path=" + _path);
            try
            {
                if (string.IsNullOrEmpty(_path) && (_bytes == null || _bytes.Length == 0)) { Log("GetThumbnail: no path and no bytes"); return E_FAIL; }
                int size = (int)(cx == 0 ? 256u : cx);
                if (size < 16) size = 16;
                if (size > 1024) size = 1024;

                string ext = string.IsNullOrEmpty(_path) ? string.Empty : (Path.GetExtension(_path) ?? string.Empty).ToLowerInvariant();
                string fileName = string.IsNullOrEmpty(_path) ? string.Empty : Path.GetFileName(_path);

                using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                        bool ok = false;
                        if (string.IsNullOrEmpty(_path))
                        {
                            string text = null;
                            try { text = Encoding.UTF8.GetString(_bytes); } catch { }
                            Log("GetThumbnail(bytes): text chars=" + (text == null ? -1 : text.Length));
                            if (text != null && text.IndexOf("thumbnailPngBase64", StringComparison.Ordinal) >= 0)
                                ok = DrawProjectText(g, text, size);
                            else if (text != null && text.IndexOf("\"format\"", StringComparison.Ordinal) >= 0)
                                ok = DrawIsoJsonCardText(g, text, size);
                        }
                        else if (ext == ".discproj") ok = DrawProject(g, _path, size);
                        else if (ext == ".iso") ok = DrawIso(g, _path, size);
                        else if (ext == ".json") ok = fileName.EndsWith(".iso.json", StringComparison.OrdinalIgnoreCase) && DrawIsoJsonCard(g, _path, size);
                        else ok = false;

                        Log("GetThumbnail: ext=" + ext + " ok=" + ok + " size=" + size);
                        if (!ok) return E_FAIL;
                    }

                    IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0, 0, 0, 0));
                    if (hb == IntPtr.Zero) { Log("GetThumbnail: GetHbitmap returned null"); return E_FAIL; }
                    phbmp = hb;
                    return 0;
                }
            }
            catch (Exception ex)
            {
                Log("GetThumbnail EX: " + ex);
                phbmp = IntPtr.Zero;
                return E_FAIL;
            }
        }

        // ---------- drawing ----------

        private static bool DrawProject(Graphics g, string path, int size)
        {
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception ex) { Log("DrawProject read EX: " + ex); return false; }
            return DrawProjectText(g, text, size);
        }

        private static bool DrawProjectText(Graphics g, string text, int size)
        {
            using (Bitmap src = ParseProjectBitmap(text))
            {
                if (src == null) return false;
                g.DrawImage(src, new Rectangle(0, 0, size, size));
                return true;
            }
        }

        private static bool DrawIso(Graphics g, string isoPath, int size)
        {
            string dir = Path.GetDirectoryName(isoPath);
            string baseName = Path.GetFileNameWithoutExtension(isoPath);
            string proj = Path.Combine(dir, baseName + ".discproj");
            if (!File.Exists(proj)) { Log("DrawIso: project not found: " + proj); return false; }

            string metaPath = isoPath + ".json";
            bool hasMeta = File.Exists(metaPath);
            bool nrzi = false;
            if (hasMeta)
            {
                try
                {
                    string meta = File.ReadAllText(metaPath, Encoding.UTF8);
                    nrzi = Regex.IsMatch(meta, "\"format\"\\s*:\\s*\"[^\"]*nrzi", RegexOptions.IgnoreCase);
                }
                catch { hasMeta = false; }
            }

            using (Bitmap src = LoadProjectBitmap(proj))
            {
                if (src == null) return false;
                Rectangle r = new Rectangle(0, 0, size, size);
                if (nrzi)
                {
                    ColorMatrix cm = new ColorMatrix(new float[][]
                    {
                        new float[] { 0.299f, 0.299f, 0.299f, 0f, 0f },
                        new float[] { 0.587f, 0.587f, 0.587f, 0f, 0f },
                        new float[] { 0.114f, 0.114f, 0.114f, 0f, 0f },
                        new float[] { 0f, 0f, 0f, 1f, 0f },
                        new float[] { 0f, 0f, 0f, 0f, 1f }
                    });
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(cm);
                        g.DrawImage(src, r, 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                    }
                    DrawBadge(g, size, "\u9ED1\u767D NRZI", Color.FromArgb(232, 62, 70, 84));
                }
                else
                {
                    g.DrawImage(src, r);
                    if (hasMeta) DrawBadge(g, size, "\u5F69\u8272 RGBK", Color.FromArgb(232, 30, 112, 222));
                }
            }
            return true;
        }

        private static bool DrawIsoJsonCard(Graphics g, string path, int size)
        {
            string json;
            try { json = File.ReadAllText(path, Encoding.UTF8); }
            catch { return false; }
            return DrawIsoJsonCardText(g, json, size);
        }

        private static bool DrawIsoJsonCardText(Graphics g, string json, int size)
        {
            string format = GetJsonString(json, "format");
            if (string.IsNullOrEmpty(format)) return false;

            bool nrzi = format.IndexOf("nrzi", StringComparison.OrdinalIgnoreCase) >= 0;
            string media = GetJsonString(json, "replayMedia");
            string algorithm = GetJsonString(json, "algorithm");
            double inner = GetJsonNumber(json, "innerRadiusMm", double.NaN);
            double outer = GetJsonNumber(json, "outerRadiusMm", double.NaN);
            double sectors = GetJsonNumber(json, "fillSectors", double.NaN);

            Color accent = nrzi ? Color.FromArgb(255, 205, 213, 225) : Color.FromArgb(255, 86, 158, 255);
            Color bgFill = Color.FromArgb(255, 22, 28, 40);
            Color primary = Color.FromArgb(255, 232, 238, 248);
            Color secondary = Color.FromArgb(255, 140, 152, 172);
            Color lineCol = Color.FromArgb(255, 48, 58, 76);

            string geo = null;
            if (!double.IsNaN(inner) && !double.IsNaN(outer))
                geo = inner.ToString("0.##", CultureInfo.InvariantCulture) + " - " + outer.ToString("0.##", CultureInfo.InvariantCulture) + " mm";

            string secLine = null;
            if (!double.IsNaN(sectors))
            {
                double gib = sectors * 2048.0 / 1073741824.0;
                secLine = ((long)sectors).ToString("N0", CultureInfo.InvariantCulture) + " \u6247\u533A  \u00B7  " + gib.ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
            }

            string mediaLine = null;
            if (!string.IsNullOrEmpty(media)) mediaLine = "\u56DE\u653E\u4ECB\u8D28  " + media.ToUpperInvariant();
            else if (!string.IsNullOrEmpty(algorithm)) mediaLine = "\u7B97\u6CD5  " + algorithm;

            using (Bitmap card = new Bitmap(256, 256, PixelFormat.Format32bppArgb))
            {
                using (Graphics cg = Graphics.FromImage(card))
                {
                    cg.Clear(Color.Transparent);
                    cg.SmoothingMode = SmoothingMode.AntiAlias;
                    cg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    using (GraphicsPath p = new GraphicsPath())
                    {
                        AddRoundRect(p, 7f, 7f, 242f, 242f, 26f);
                        using (SolidBrush b = new SolidBrush(bgFill)) cg.FillPath(b, p);
                    }

                    // accent tab
                    using (SolidBrush ab = new SolidBrush(accent))
                    using (GraphicsPath p2 = new GraphicsPath())
                    {
                        AddRoundRect(p2, 26f, 31f, 6f, 26f, 3f);
                        cg.FillPath(ab, p2);
                    }

                    // headline
                    using (Font f = MakeFont(30f, FontStyle.Bold))
                    using (SolidBrush b = new SolidBrush(accent))
                        cg.DrawString(nrzi ? "\u9ED1\u767D\u955C\u50CF" : "\u5F69\u8272\u955C\u50CF", f, b, 41f, 26f, StringFormat.GenericTypographic);

                    // format line
                    using (Font f = MakeFont(13f, FontStyle.Regular))
                    using (SolidBrush b = new SolidBrush(primary))
                        cg.DrawString(format, f, b, 27f, 72f, StringFormat.GenericTypographic);

                    // divider
                    using (Pen pen = new Pen(lineCol, 1f))
                        cg.DrawLine(pen, 27f, 100f, 229f, 100f);

                    float y = 112f;
                    if (geo != null) { DrawLine(cg, "\u5185\u5916\u5F84  " + geo, y, primary); y += 26f; }
                    if (secLine != null) { DrawLine(cg, secLine, y, primary); y += 26f; }
                    if (mediaLine != null) { DrawLine(cg, mediaLine, y, primary); y += 26f; }

                    // footer
                    using (Font f = MakeFont(11f, FontStyle.Regular))
                    using (SolidBrush b = new SolidBrush(secondary))
                        cg.DrawString("DiscImageStudio  \u00B7  ISO metadata", f, b, 27f, 214f, StringFormat.GenericTypographic);
                }

                g.DrawImage(card, new Rectangle(0, 0, size, size));
            }
            return true;
        }

        private static void DrawLine(Graphics g, string text, float y, Color color)
        {
            using (Font f = MakeFont(13f, FontStyle.Regular))
            using (SolidBrush b = new SolidBrush(color))
                g.DrawString(text, f, b, 27f, y, StringFormat.GenericTypographic);
        }

        private static void DrawBadge(Graphics g, int size, string text, Color bg)
        {
            if (size < 64) return;
            try
            {
                float px = Math.Max(11f, size * 0.085f);
                using (Font f = MakeFont(px, FontStyle.Bold))
                {
                    SizeF ts = g.MeasureString(text, f);
                    float w = ts.Width + px * 0.7f;
                    float h = px * 1.8f;
                    if (w > size * 0.92f) w = size * 0.92f;
                    float x = (size - w) / 2f;
                    float y = size - h - size * 0.05f;
                    using (GraphicsPath path = new GraphicsPath())
                    {
                        AddRoundRect(path, x, y, w, h, h / 2f);
                        using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, path);
                    }
                    using (SolidBrush tb = new SolidBrush(Color.White))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        sf.FormatFlags = StringFormatFlags.NoWrap;
                        g.DrawString(text, f, tb, new RectangleF(x, y, w, h), sf);
                    }
                }
            }
            catch { }
        }

        private static Font MakeFont(float px, FontStyle style)
        {
            FontFamily ff;
            try { ff = new FontFamily("Microsoft YaHei UI"); }
            catch { ff = FontFamily.GenericSansSerif; }
            return new Font(ff, px * 0.75f, style, GraphicsUnit.Point);
        }

        private static void AddRoundRect(GraphicsPath path, float x, float y, float w, float h, float r)
        {
            if (r < 0.5f) r = 0.5f;
            if (r > w / 2f) r = w / 2f;
            if (r > h / 2f) r = h / 2f;
            float d = r * 2f;
            path.AddArc(x, y, d, d, 180f, 90f);
            path.AddArc(x + w - d, y, d, d, 270f, 90f);
            path.AddArc(x + w - d, y + h - d, d, d, 0f, 90f);
            path.AddArc(x, y + h - d, d, d, 90f, 90f);
            path.CloseFigure();
        }

        // ---------- data helpers ----------

        private static Bitmap LoadProjectBitmap(string projPath)
        {
            try
            {
                return ParseProjectBitmap(File.ReadAllText(projPath, Encoding.UTF8));
            }
            catch (Exception ex) { Log("LoadProjectBitmap EX: " + ex); return null; }
        }

        private static Bitmap ParseProjectBitmap(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return null;
                Match m = Regex.Match(text, "\"thumbnailPngBase64\"\\s*:\\s*\"([^\"]+)\"");
                if (!m.Success) return null;
                string b64 = m.Groups[1].Value;
                int comma = b64.IndexOf(',');
                if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0) b64 = b64.Substring(comma + 1);
                byte[] raw = Convert.FromBase64String(b64);
                if (raw.Length < 32) return null;
                using (MemoryStream ms = new MemoryStream(raw))
                using (Image img = Image.FromStream(ms))
                {
                    return new Bitmap(img);
                }
            }
            catch (Exception ex) { Log("ParseProjectBitmap EX: " + ex); return null; }
        }

        private static string GetJsonString(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static double GetJsonNumber(string json, string key, double fallback)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?[0-9]+(?:\\.[0-9]+)?(?:[eE][-+]?[0-9]+)?)");
            if (!m.Success) return fallback;
            double v;
            return double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }
    }
}
