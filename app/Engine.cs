// PCleaner - Motor
// Wird beim Start von PowerShell (Add-Type) kompiliert. Bewusst C# 5 ohne LINQ,
// damit es auf jedem Windows 10/11 ohne Zusatz-Installation laeuft.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace PCleaner
{
    // Eigene Menge statt HashSet (damit keine Zusatz-Bibliothek noetig ist)
    public class StrSet : IEnumerable<string>
    {
        readonly Dictionary<string, bool> d;
        public StrSet() : this(true) { }
        public StrSet(bool ignoreCase)
        {
            d = ignoreCase ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, bool>();
        }
        public bool Add(string s) { if (s == null || d.ContainsKey(s)) return false; d[s] = true; return true; }
        public bool Contains(string s) { return s != null && d.ContainsKey(s); }
        public int Count { get { return d.Count; } }
        public IEnumerator<string> GetEnumerator() { return d.Keys.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }

    // ------------------------------------------------------------------ Daten

    public class DirNode
    {
        public string Name;
        public DirNode Parent;
        public List<DirNode> Children;
        public long Size;      // inkl. Unterordner
        public long Own;       // nur Dateien direkt in diesem Ordner
        public long Files;
        public DateTime Newest;
        public byte Zone;      // 0 = deine Dateien, 1 = System/Programme, 2 = Spiele
        public bool Denied;
        public bool Dll;       // irgendwo darunter liegt eine .dll (= Programmordner)
        public byte Need;      // 0 = darf weg, sonst Grund, warum der PC es braucht (siehe NeedText)

        public string FullPath()
        {
            if (Parent == null) return Name;
            string p = Parent.FullPath();
            return p.EndsWith("\\") ? p + Name : p + "\\" + Name;
        }

        public bool IsUnder(DirNode anc)
        {
            DirNode n = this;
            while (n != null) { if (n == anc) return true; n = n.Parent; }
            return false;
        }
    }

    public class FileRec
    {
        public DirNode Dir;
        public string Name;
        public long Size;
        public DateTime Write;
        public DateTime Access;
        public byte Cat;
        public byte Zone;

        public string FullPath()
        {
            string p = Dir.FullPath();
            return p.EndsWith("\\") ? p + Name : p + "\\" + Name;
        }

        public DateTime LastUse() { return Access > Write ? Access : Write; }
    }

    public class Game
    {
        public string Id, Name, Platform, Path, LastSource = "", UKind = "", UArg = "", Hint = "";
        public long Size, ReportedSize;
        public bool Moved;
        public DateTime LastPlayed = DateTime.MinValue;
    }

    public class ProgItem
    {
        public string Id, Name, Publisher = "", Version = "", Path = "", Uninstall = "";
        public long Size, EstSize;
        public DateTime InstallDate = DateTime.MinValue, LastUsed = DateTime.MinValue;
        public bool Important, IsGame;
    }

    public class JunkPath { public string Path; public bool Contents; public long Size; }

    public class JunkItem
    {
        public string Id, Title, Desc, Special = "", Tool = "";
        public int Safety;
        public bool NeedsAdmin;
        public long Size;
        public List<JunkPath> Paths = new List<JunkPath>();
    }

    public class Leftover
    {
        public string Id, Title, Path, Kind, Reason;
        public int Safety;
        public long Size;
        public DateTime Newest;
    }

    // ------------------------------------------------------------------ JSON

    public static class Json
    {
        public static string Ser(object o) { var sb = new StringBuilder(); W(sb, o); return sb.ToString(); }

        static void W(StringBuilder sb, object o)
        {
            if (o == null) { sb.Append("null"); return; }
            if (o is string) { S(sb, (string)o); return; }
            if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
            if (o is int || o is long || o is short || o is byte || o is uint || o is ulong)
            { sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture)); return; }
            if (o is double || o is float || o is decimal)
            {
                double d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("0");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            var dict = o as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{'); bool first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(','); first = false;
                    S(sb, kv.Key); sb.Append(':'); W(sb, kv.Value);
                }
                sb.Append('}'); return;
            }
            var en = o as IEnumerable;
            if (en != null)
            {
                sb.Append('['); bool first = true;
                foreach (object x in en) { if (!first) sb.Append(','); first = false; W(sb, x); }
                sb.Append(']'); return;
            }
            S(sb, o.ToString());
        }

        static void S(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // Kleiner Parser fuer die Anfragen der Oberflaeche
        public static object Parse(string s) { int i = 0; return P(s, ref i); }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object P(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++;
                while (true)
                {
                    Ws(s, ref i);
                    if (i >= s.Length) break;
                    if (s[i] == '}') { i++; break; }
                    if (s[i] == ',') { i++; continue; }
                    string k = Str(s, ref i); Ws(s, ref i);
                    if (i < s.Length && s[i] == ':') i++;
                    d[k] = P(s, ref i);
                }
                return d;
            }
            if (c == '[')
            {
                var l = new List<object>(); i++;
                while (true)
                {
                    Ws(s, ref i);
                    if (i >= s.Length) break;
                    if (s[i] == ']') { i++; break; }
                    if (s[i] == ',') { i++; continue; }
                    l.Add(P(s, ref i));
                }
                return l;
            }
            if (c == '"') return Str(s, ref i);
            if (s.Length - i >= 4 && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (s.Length - i >= 5 && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (s.Length - i >= 4 && s.Substring(i, 4) == "null") { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            double v;
            double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            if (i == st) i++;
            return v;
        }

        static string Str(string s, ref int i)
        {
            var sb = new StringBuilder();
            if (i < s.Length && s[i] == '"') i++;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char n = s[i++];
                    if (n == 'n') sb.Append('\n');
                    else if (n == 't') sb.Append('\t');
                    else if (n == 'r') sb.Append('\r');
                    else if (n == 'b') sb.Append('\b');
                    else if (n == 'f') sb.Append('\f');
                    else if (n == 'u' && i + 4 <= s.Length)
                    {
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber)); i += 4;
                    }
                    else sb.Append(n);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ Steam-Dateien (VDF)

    public static class Vdf
    {
        public static Dictionary<string, object> Parse(string s)
        {
            int i = 0;
            return Obj(s, ref i);
        }

        static Dictionary<string, object> Obj(string s, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            string key = null;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '"')
                {
                    string tok = Str(s, ref i);
                    if (key == null) key = tok; else { d[key] = tok; key = null; }
                }
                else if (c == '{')
                {
                    i++;
                    var child = Obj(s, ref i);
                    if (key != null) { d[key] = child; key = null; }
                }
                else if (c == '}') { i++; return d; }
                else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
                {
                    while (i < s.Length && s[i] != '\n') i++;
                }
                else i++;
            }
            return d;
        }

        static string Str(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    if (n == '\\') sb.Append('\\');
                    else if (n == '"') sb.Append('"');
                    else if (n == 'n') sb.Append('\n');
                    else if (n == 't') sb.Append('\t');
                    else { sb.Append(c); sb.Append(n); }
                    i += 2; continue;
                }
                if (c == '"') { i++; break; }
                sb.Append(c); i++;
            }
            return sb.ToString();
        }

        public static object Get(Dictionary<string, object> d, params string[] keys)
        {
            object cur = d;
            foreach (string k in keys)
            {
                var dd = cur as Dictionary<string, object>;
                if (dd == null) return null;
                object next;
                if (!dd.TryGetValue(k, out next)) return null;
                cur = next;
            }
            return cur;
        }

        public static string GetS(Dictionary<string, object> d, params string[] keys)
        {
            return Get(d, keys) as string;
        }
    }

    // ------------------------------------------------------------------ Windows-Funktionen

    public static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        [StructLayout(LayoutKind.Sequential)]
        public struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSizeW(string name, out uint high);

        // Echter Platz auf der Platte (fuer "sparse" und komprimierte Dateien, z. B. Emulator-Images)
        public static long DiskSize(string path, long fallback)
        {
            try
            {
                uint hi;
                uint lo = GetCompressedFileSizeW(path, out hi);
                if (lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return fallback;
                long v = ((long)hi << 32) | lo;
                return v >= 0 && v <= fallback ? v : fallback;
            }
            catch { return fallback; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint QueryDosDevice(string device, StringBuilder target, int max);

        // Schiebt Dateien/Ordner in den Papierkorb (ohne Rueckfragen, Fehler werden uebersprungen)
        public static int Recycle(List<string> paths)
        {
            if (paths.Count == 0) return 0;
            var op = new SHFILEOPSTRUCT();
            op.wFunc = 3; // FO_DELETE
            op.pFrom = string.Join("\0", paths.ToArray()) + "\0";
            // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI | WANTNUKEWARNING
            op.fFlags = (ushort)(0x40 | 0x10 | 0x4 | 0x400 | 0x4000);
            return SHFileOperation(ref op);
        }

        public static long RecycleBinSize()
        {
            try
            {
                var info = new SHQUERYRBINFO();
                info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                if (SHQueryRecycleBin(null, ref info) == 0) return info.i64Size;
            }
            catch { }
            return 0;
        }
    }

    // ------------------------------------------------------------------ Motor

    public static class Engine
    {
        public const long MB = 1024L * 1024L;
        public const long GB = 1024L * MB;
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static readonly object Lock = new object();
        public static readonly string[] CatNames = { "Sonstiges", "Videos", "Bilder", "Musik", "Dokumente", "Archive & Installer", "Spiele", "System & Programme" };

        // Ergebnisse
        public static List<DirNode> Roots = new List<DirNode>();
        public static List<FileRec> Files = new List<FileRec>();
        public static List<FileRec> Images = new List<FileRec>();
        public static long[] CatSizes = new long[8];
        public static List<Game> Games = new List<Game>();
        public static List<ProgItem> Programs = new List<ProgItem>();
        public static List<JunkItem> Junk = new List<JunkItem>();
        public static List<Leftover> Leftovers = new List<Leftover>();
        public static List<Dictionary<string, object>> Suggestions = new List<Dictionary<string, object>>();
        public static StrSet AllowedRoots = new StrSet();
        public static List<string> SteamLibs = new List<string>();
        public static StrSet SteamAppIds = new StrSet(false);
        public static List<KeyValuePair<string, DateTime>> Usage = new List<KeyValuePair<string, DateTime>>();
        public static List<string> ScannedDrives = new List<string>();

        // Scan-Status
        public static volatile string State = "idle";
        public static volatile string Current = "";
        public static long FilesScanned, DirsScanned, BytesScanned, DeniedDirs, CloudFiles;
        public static DateTime ScanStart, ScanEnd;
        public static string Error = "";
        public static volatile bool Cancel;

        // Duplikate
        public static volatile string DupState = "idle";
        public static long DupDone, DupTotal;
        public static volatile bool DupCancel;
        public static List<List<FileRec>> DupGroups;

        // Loeschen
        public static volatile string DelState = "idle";
        public static int DelDone, DelTotal, DelSkipped;
        public static long DelFreed;
        public static volatile string DelCurrent = "";
        public static List<string> DelErrors = new List<string>();

        static readonly Dictionary<string, byte> ExtCat = BuildExt();
        static readonly StrSet ImgExt = new StrSet() { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };

        static Dictionary<string, byte> BuildExt()
        {
            var d = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            foreach (string e in "mp4 mkv avi mov wmv webm flv m4v mpg mpeg ts m2ts 3gp vob".Split(' ')) d["." + e] = 1;
            foreach (string e in "jpg jpeg png gif bmp webp heic heif raw cr2 cr3 nef arw dng psd tif tiff svg ico".Split(' ')) d["." + e] = 2;
            foreach (string e in "mp3 wav flac aac ogg m4a wma opus aiff".Split(' ')) d["." + e] = 3;
            foreach (string e in "pdf doc docx xls xlsx ppt pptx txt odt ods odp rtf csv epub md".Split(' ')) d["." + e] = 4;
            foreach (string e in "zip rar 7z iso exe msi tar gz bz2 xz cab img dmg apk".Split(' ')) d["." + e] = 5;
            return d;
        }

        static readonly StrSet SystemTop = new StrSet() {
            "windows", "program files", "program files (x86)", "programdata", "$recycle.bin", "system volume information",
            "recovery", "$windows.~bt", "$windows.~ws", "windows.old", "msocache", "perflogs", "$sysreset", "$winreagent", "config.msi", "onedrivetemp"
        };

        public static long Ms(DateTime d)
        {
            if (d == DateTime.MinValue || d.Year < 1980) return 0;
            return (long)(d.ToUniversalTime() - Epoch).TotalMilliseconds;
        }

        public static Dictionary<string, object> D(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        public static string Norm(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            p = p.Trim().Trim('"').Replace('/', '\\');
            while (p.Length > 3 && p.EndsWith("\\")) p = p.Substring(0, p.Length - 1);
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        static string Join(string a, string b) { return a.EndsWith("\\") ? a + b : a + "\\" + b; }

        static string Env(string name) { string v = Environment.GetEnvironmentVariable(name); return v ?? ""; }

        static bool IsUnderPath(string path, string root)
        {
            path = Norm(path); root = Norm(root);
            if (root.Length == 0) return false;
            if (path.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
            string r = root.EndsWith("\\") ? root : root + "\\";
            return path.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------- Laufwerke

        public static object Drives()
        {
            var list = new List<object>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    list.Add(D("name", d.Name, "label", d.VolumeLabel ?? "", "total", d.TotalSize, "free", d.TotalFreeSpace,
                        "scanned", ScannedDrives.Contains(d.Name)));
                }
                catch { }
            }
            return list;
        }

        // ---------------------------------------------------------- Scan

        public static void StartScan(List<string> drives)
        {
            if (State == "scanning" || State == "analyzing") return;
            Cancel = false;
            State = "scanning";
            var t = new Thread(delegate () { ScanWorker(drives); });
            t.IsBackground = true;
            t.Start();
        }

        static void ScanWorker(List<string> drives)
        {
            try
            {
                FilesScanned = 0; DirsScanned = 0; BytesScanned = 0; DeniedDirs = 0; CloudFiles = 0; Error = "";
                ScanStart = DateTime.Now;
                Current = "Spiele und Programme werden erkannt ...";

                var usage = LoadUsage();
                var libs = new List<string>();
                var appIds = new StrSet(false);
                var programs = DetectPrograms(usage);
                var games = DetectGames(usage, programs, libs, appIds);

                var gameRoots = new StrSet();
                foreach (Game g in games) if (g.Path.Length > 3) gameRoots.Add(Norm(g.Path));
                foreach (string lib in libs) gameRoots.Add(Norm(Join(lib, "steamapps")));

                var roots = new List<DirNode>();
                var files = new List<FileRec>(200000);
                var images = new List<FileRec>();
                var cats = new long[8];
                foreach (string dr in drives)
                {
                    if (Cancel) break;
                    DirNode r = ScanDir(Norm(dr), gameRoots, files, images, cats, true);
                    if (r != null) roots.Add(r);
                }
                if (Cancel) { State = "idle"; Current = ""; return; }

                State = "analyzing";
                Current = "Ergebnisse werden ausgewertet ...";
                lock (Lock)
                {
                    Roots = roots; Files = files; Images = images; CatSizes = cats; Usage = usage; SimGroups = null; SimState = "idle";
                    SteamLibs = libs; SteamAppIds = appIds; Programs = programs; Games = games;
                    ScannedDrives = new List<string>();
                    foreach (DirNode r in roots) ScannedDrives.Add(r.Name);
                    DupGroups = null; DupState = "idle";
                    FinishGamesAndPrograms();
                    MarkNeeded();
                    BuildUsage();
                    Images.RemoveAll(delegate (FileRec f) { return FileNeeded(f); });
                    Analyze();
                }
                ScanEnd = DateTime.Now;
                State = "done";
                Current = "";
            }
            catch (Exception ex)
            {
                Error = ex.ToString();
                State = "error";
            }
        }

        static DirNode ScanDir(string rootPath, StrSet gameRoots, List<FileRec> files, List<FileRec> images, long[] cats, bool count)
        {
            var root = new DirNode();
            root.Name = rootPath;
            root.Zone = (byte)(gameRoots.Contains(rootPath) ? 2 : 0);
            var all = new List<DirNode>();
            all.Add(root);
            var stack = new Stack<KeyValuePair<DirNode, string>>();
            stack.Push(new KeyValuePair<DirNode, string>(root, rootPath));

            while (stack.Count > 0)
            {
                if (Cancel) return null;
                var item = stack.Pop();
                DirNode node = item.Key;
                string path = item.Value;
                DirsScanned++;
                if ((DirsScanned & 127) == 0) Current = path;

                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(path).EnumerateFileSystemInfos(); }
                catch { node.Denied = true; DeniedDirs++; continue; }

                try
                {
                    foreach (FileSystemInfo e in entries)
                    {
                        FileAttributes a;
                        try { a = e.Attributes; } catch { continue; }
                        if ((a & FileAttributes.Directory) != 0)
                        {
                            if ((a & FileAttributes.ReparsePoint) != 0) continue; // Verknuepfungen nicht doppelt zaehlen
                            var child = new DirNode();
                            child.Name = e.Name;
                            child.Parent = node;
                            string cpath = Join(path, e.Name);
                            child.Zone = ZoneFor(node, cpath, e.Name, gameRoots);
                            if (node.Children == null) node.Children = new List<DirNode>();
                            node.Children.Add(child);
                            all.Add(child);
                            stack.Push(new KeyValuePair<DirNode, string>(child, cpath));
                        }
                        else
                        {
                            int ia = (int)a;
                            // OneDrive & Co.: Datei liegt nur in der Cloud, belegt keinen Platz
                            if ((ia & 0x400000) != 0 || (ia & 0x40000) != 0 || (a & FileAttributes.Offline) != 0) { CloudFiles++; continue; }
                            var fi = e as FileInfo;
                            if (fi == null) continue;
                            long len;
                            try { len = fi.Length; } catch { continue; }
                            // Sparse (0x200) oder komprimiert (0x800): nur den wirklich belegten Platz zaehlen
                            if ((ia & 0xA00) != 0) len = Native.DiskSize(Join(path, e.Name), len);
                            DateTime w = fi.LastWriteTimeUtc;
                            node.Own += len;
                            node.Files++;
                            if (w > node.Newest) node.Newest = w;
                            FilesScanned++;
                            BytesScanned += len;

                            byte zone = node.Zone;
                            string ext = SafeExt(e.Name);
                            if (!node.Dll && ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)) node.Dll = true;
                            if (node.Parent == null && zone == 0 && ext.Equals(".sys", StringComparison.OrdinalIgnoreCase)) zone = 1;
                            byte cat;
                            if (zone == 2) cat = 6;
                            else if (zone == 1) cat = 7;
                            else if (!ExtCat.TryGetValue(ext, out cat)) cat = 0;
                            cats[cat] += len;

                            if (len >= MB)
                            {
                                var fr = new FileRec();
                                fr.Dir = node; fr.Name = e.Name; fr.Size = len; fr.Write = w;
                                try { fr.Access = fi.LastAccessTimeUtc; } catch { fr.Access = w; }
                                fr.Cat = cat; fr.Zone = zone;
                                files.Add(fr);
                            }
                            if (zone == 0 && cat == 2 && len >= 30 * 1024 && images != null && ImgExt.Contains(ext))
                            {
                                var ir = new FileRec();
                                ir.Dir = node; ir.Name = e.Name; ir.Size = len; ir.Write = w; ir.Access = w; ir.Cat = cat; ir.Zone = zone;
                                images.Add(ir);
                            }
                        }
                    }
                }
                catch { node.Denied = true; DeniedDirs++; }
            }

            // Groessen von unten nach oben zusammenrechnen
            foreach (DirNode n in all) n.Size = n.Own;
            for (int i = all.Count - 1; i > 0; i--)
            {
                DirNode n = all[i];
                n.Parent.Size += n.Size;
                n.Parent.Files += n.Files;
                if (n.Dll) n.Parent.Dll = true;
                if (n.Newest > n.Parent.Newest) n.Parent.Newest = n.Newest;
            }
            return root;
        }

        static string SafeExt(string name)
        {
            int i = name.LastIndexOf('.');
            return i < 0 ? "" : name.Substring(i);
        }

        static byte ZoneFor(DirNode parent, string cpath, string name, StrSet gameRoots)
        {
            if (gameRoots.Contains(cpath)) return 2;
            if (parent.Zone != 0) return parent.Zone;
            if (parent.Parent == null && SystemTop.Contains(name)) return 1;
            if (name.Equals("AppData", StringComparison.OrdinalIgnoreCase)) return 1;
            return 0;
        }

        // Ordner im Scan-Baum finden
        public static DirNode Lookup(string path)
        {
            path = Norm(path);
            if (path.Length < 3) return null;
            string drive = path.Substring(0, 3);
            DirNode cur = null;
            foreach (DirNode r in Roots) if (r.Name.Equals(drive, StringComparison.OrdinalIgnoreCase)) { cur = r; break; }
            if (cur == null) return null;
            if (path.Length <= 3) return cur;
            string[] parts = path.Substring(3).Split('\\');
            foreach (string part in parts)
            {
                if (part.Length == 0) continue;
                if (cur.Children == null) return null;
                DirNode next = null;
                foreach (DirNode c in cur.Children) if (c.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) { next = c; break; }
                if (next == null) return null;
                cur = next;
            }
            return cur;
        }

        static bool DriveScanned(string path)
        {
            path = Norm(path);
            if (path.Length < 3) return false;
            string drive = path.Substring(0, 3);
            foreach (DirNode r in Roots) if (r.Name.Equals(drive, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static long SizeOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            DirNode n = Lookup(path);
            if (n != null) return n.Size;
            try { if (File.Exists(path)) return new FileInfo(path).Length; } catch { }
            try { if (IsJunction(path)) return QuickSize(path); } catch { }
            try
            {
                if (Directory.Exists(path) && (!DriveScanned(path) || DirParentDenied(path))) return QuickSize(path);
            }
            catch { }
            return 0;
        }

        // Ordner war im Scan nicht lesbar (z. B. ohne Adminrechte) -> direkt messen
        static bool DirParentDenied(string path)
        {
            string p = Norm(path);
            while (p.Length > 3)
            {
                int i = p.LastIndexOf('\\');
                if (i < 2) break;
                p = Norm(p.Substring(0, i));
                DirNode n = Lookup(p);
                if (n != null) return n.Denied;
            }
            return false;
        }

        public static DateTime NewestOf(string path)
        {
            DirNode n = Lookup(path);
            if (n != null) return n.Newest;
            try { if (Directory.Exists(path)) return Directory.GetLastWriteTimeUtc(path); } catch { }
            return DateTime.MinValue;
        }

        public static long QuickSize(string path)
        {
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                string p = stack.Pop();
                try
                {
                    foreach (FileSystemInfo e in new DirectoryInfo(p).EnumerateFileSystemInfos())
                    {
                        FileAttributes a = e.Attributes;
                        if ((a & FileAttributes.Directory) != 0)
                        {
                            if ((a & FileAttributes.ReparsePoint) == 0) stack.Push(e.FullName);
                        }
                        else
                        {
                            int ia = (int)a;
                            if ((ia & 0x400000) != 0 || (ia & 0x40000) != 0) continue;
                            var fi = e as FileInfo;
                            if (fi != null) total += fi.Length;
                        }
                    }
                }
                catch { }
            }
            return total;
        }

        // ---------------------------------------------------------- "Zuletzt benutzt" aus Windows-Spuren

        static List<KeyValuePair<string, DateTime>> LoadUsage()
        {
            var list = new List<KeyValuePair<string, DateTime>>();
            // 1) BAM: Windows merkt sich, wann welches Programm zuletzt lief
            try
            {
                var dev = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    string letter = d.Name.Substring(0, 2);
                    var sb = new StringBuilder(512);
                    if (Native.QueryDosDevice(letter, sb, 512) > 0) dev[sb.ToString()] = letter;
                }
                string sid = WindowsIdentity.GetCurrent().User.Value;
                string[] bases = { @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings\", @"SYSTEM\CurrentControlSet\Services\bam\UserSettings\" };
                foreach (string b in bases)
                {
                    try
                    {
                        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(b + sid))
                        {
                            if (k == null) continue;
                            foreach (string vn in k.GetValueNames())
                            {
                                var data = k.GetValue(vn) as byte[];
                                if (data == null || data.Length < 8 || !vn.StartsWith("\\Device\\")) continue;
                                int idx = vn.IndexOf('\\', "\\Device\\".Length);
                                if (idx < 0) continue;
                                string devName = vn.Substring(0, idx);
                                string letter;
                                if (!dev.TryGetValue(devName, out letter)) continue;
                                long ft = BitConverter.ToInt64(data, 0);
                                if (ft <= 0) continue;
                                list.Add(new KeyValuePair<string, DateTime>(letter + vn.Substring(idx), DateTime.FromFileTimeUtc(ft)));
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // 2) UserAssist: Programme, die du per Startmenue/Desktop gestartet hast
            try
            {
                var kf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                kf["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Env("ProgramW6432").Length > 0 ? Env("ProgramW6432") : Env("ProgramFiles");
                kf["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Env("ProgramFiles(x86)");
                kf["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Env("windir");
                kf["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Path.Combine(Env("windir"), "System32");
                using (RegistryKey ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist"))
                {
                    if (ua != null)
                    {
                        foreach (string guid in ua.GetSubKeyNames())
                        {
                            using (RegistryKey c = ua.OpenSubKey(guid + "\\Count"))
                            {
                                if (c == null) continue;
                                foreach (string vn in c.GetValueNames())
                                {
                                    var data = c.GetValue(vn) as byte[];
                                    if (data == null || data.Length < 68) continue;
                                    string name = Rot13(vn);
                                    foreach (var p in kf) if (p.Value.Length > 0 && name.StartsWith(p.Key, StringComparison.OrdinalIgnoreCase)) name = p.Value + name.Substring(p.Key.Length);
                                    if (name.Length < 3 || name[1] != ':') continue;
                                    long ft = BitConverter.ToInt64(data, 60);
                                    if (ft <= 0) continue;
                                    list.Add(new KeyValuePair<string, DateTime>(name, DateTime.FromFileTimeUtc(ft)));
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        static string Rot13(string s)
        {
            var c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
            {
                char x = c[i];
                if (x >= 'a' && x <= 'z') c[i] = (char)('a' + (x - 'a' + 13) % 26);
                else if (x >= 'A' && x <= 'Z') c[i] = (char)('A' + (x - 'A' + 13) % 26);
            }
            return new string(c);
        }

        static DateTime LastUsedUnder(List<KeyValuePair<string, DateTime>> usage, string dir)
        {
            DateTime best = DateTime.MinValue;
            dir = Norm(dir);
            if (dir.Length <= 3) return best;
            string pre = dir + "\\";
            foreach (var kv in usage)
                if (kv.Key.StartsWith(pre, StringComparison.OrdinalIgnoreCase) && kv.Value > best) best = kv.Value;
            return best;
        }

        // ---------------------------------------------------------- Programme

        static readonly string[] ImportantWords = {
            "visual c++", ".net", "directx", "windows sdk", "driver", "treiber", "nvidia", "amd software", "radeon", "realtek",
            "intel(r)", "intel ", "vulkan", "physx", "webview2", "microsoft update", "windows", "redistributable", "runtime", "framework"
        };

        static readonly string[] Launchers = {
            "steam", "epic games launcher", "ea app", "origin", "ubisoft connect", "uplay", "battle.net", "riot client",
            "gog galaxy", "rockstar games launcher", "xbox", "amazon games", "itch"
        };

        static List<ProgItem> DetectPrograms(List<KeyValuePair<string, DateTime>> usage)
        {
            var list = new List<ProgItem>();
            var seen = new StrSet();
            var sources = new List<KeyValuePair<RegistryKey, string>>();
            try { sources.Add(new KeyValuePair<RegistryKey, string>(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), "M64")); } catch { }
            try { sources.Add(new KeyValuePair<RegistryKey, string>(RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32), "M32")); } catch { }
            try { sources.Add(new KeyValuePair<RegistryKey, string>(RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default), "U")); } catch { }

            foreach (var src in sources)
            {
                try
                {
                    using (RegistryKey un = src.Key.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (un == null) continue;
                        foreach (string sub in un.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey k = un.OpenSubKey(sub))
                                {
                                    if (k == null) continue;
                                    string name = k.GetValue("DisplayName") as string;
                                    if (string.IsNullOrEmpty(name)) continue;
                                    object sc = k.GetValue("SystemComponent");
                                    if (sc is int && (int)sc == 1) continue;
                                    if (k.GetValue("ParentKeyName") != null) continue;
                                    string rt = k.GetValue("ReleaseType") as string ?? "";
                                    if (rt.IndexOf("update", StringComparison.OrdinalIgnoreCase) >= 0 || rt.IndexOf("hotfix", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                    string version = k.GetValue("DisplayVersion") as string ?? "";
                                    if (!seen.Add(name + "|" + version)) continue;

                                    var p = new ProgItem();
                                    p.Id = "p" + list.Count;
                                    p.Name = name.Trim();
                                    p.Version = version;
                                    p.Publisher = (k.GetValue("Publisher") as string ?? "").Trim();
                                    p.Path = Norm(k.GetValue("InstallLocation") as string ?? "");
                                    if (sub.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase)) p.IsGame = true;
                                    object est = k.GetValue("EstimatedSize");
                                    if (est is int) p.EstSize = (long)(int)est * 1024L;
                                    string idate = k.GetValue("InstallDate") as string ?? "";
                                    DateTime dt;
                                    if (DateTime.TryParseExact(idate, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out dt)) p.InstallDate = dt;
                                    p.Uninstall = k.GetValue("UninstallString") as string ?? "";
                                    string lower = p.Name.ToLowerInvariant();
                                    foreach (string w in ImportantWords) if (lower.Contains(w)) { p.Important = true; break; }
                                    if (p.Path.Length > 3) p.LastUsed = LastUsedUnder(usage, p.Path);
                                    if (p.LastUsed == DateTime.MinValue)
                                    {
                                        string icon = (k.GetValue("DisplayIcon") as string ?? "").Trim('"');
                                        int comma = icon.LastIndexOf(',');
                                        if (comma > 2) icon = icon.Substring(0, comma);
                                        foreach (var kv in usage) if (kv.Key.Equals(icon, StringComparison.OrdinalIgnoreCase) && kv.Value > p.LastUsed) p.LastUsed = kv.Value;
                                    }
                                    list.Add(p);
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
            foreach (var src in sources) try { src.Key.Dispose(); } catch { }
            return list;
        }

        // Ordner, die als Installationsort taugen (nicht "C:\" oder "C:\Program Files")
        static bool GoodInstallPath(string p)
        {
            p = Norm(p);
            if (p.Length <= 3) return false;
            string[] bad = { Env("ProgramFiles"), Env("ProgramFiles(x86)"), Env("ProgramW6432"), Env("windir"), Env("ProgramData"), Env("USERPROFILE"), Env("LOCALAPPDATA"), Env("APPDATA") };
            foreach (string b in bad) if (b.Length > 0 && Norm(b).Equals(p, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsUnderPath(p, Env("windir"))) return false;
            return true;
        }

        // ---------------------------------------------------------- Spiele

        static List<Game> DetectGames(List<KeyValuePair<string, DateTime>> usage, List<ProgItem> programs, List<string> libs, StrSet appIds)
        {
            var games = new List<Game>();
            var paths = new StrSet();

            // --- Steam
            try
            {
                string steam = null;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    if (k != null) steam = k.GetValue("SteamPath") as string;
                if (string.IsNullOrEmpty(steam))
                {
                    using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                    using (RegistryKey k = b.OpenSubKey(@"SOFTWARE\Valve\Steam"))
                        if (k != null) steam = k.GetValue("InstallPath") as string;
                }
                if (!string.IsNullOrEmpty(steam) && Directory.Exists(steam))
                {
                    steam = Norm(steam);
                    var libSet = new StrSet();
                    libSet.Add(steam);
                    string lf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(lf))
                    {
                        var v = Vdf.Parse(File.ReadAllText(lf));
                        var root = Vdf.Get(v, "libraryfolders") as Dictionary<string, object>;
                        if (root == null) root = Vdf.Get(v, "LibraryFolders") as Dictionary<string, object>;
                        if (root != null)
                        {
                            foreach (var kv in root)
                            {
                                string p = null;
                                var sub = kv.Value as Dictionary<string, object>;
                                if (sub != null) p = Vdf.GetS(sub, "path");
                                else if (kv.Value is string && ((string)kv.Value).Length > 2 && ((string)kv.Value)[1] == ':') p = (string)kv.Value;
                                if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) libSet.Add(Norm(p));
                            }
                        }
                    }
                    libs.AddRange(libSet);

                    // Zuletzt gespielt (aus allen Steam-Konten auf dem PC)
                    var lastPlayed = new Dictionary<string, long>();
                    try
                    {
                        string ud = Path.Combine(steam, "userdata");
                        if (Directory.Exists(ud))
                        {
                            foreach (string acc in Directory.GetDirectories(ud))
                            {
                                string lc = Path.Combine(acc, @"config\localconfig.vdf");
                                if (!File.Exists(lc)) continue;
                                try
                                {
                                    var v = Vdf.Parse(File.ReadAllText(lc));
                                    var apps = Vdf.Get(v, "UserLocalConfigStore", "Software", "Valve", "Steam", "apps") as Dictionary<string, object>;
                                    if (apps == null) continue;
                                    foreach (var kv in apps)
                                    {
                                        var a = kv.Value as Dictionary<string, object>;
                                        if (a == null) continue;
                                        long ts;
                                        if (long.TryParse(Vdf.GetS(a, "LastPlayed") ?? "", out ts) && ts > 0)
                                        {
                                            long old;
                                            if (!lastPlayed.TryGetValue(kv.Key, out old) || ts > old) lastPlayed[kv.Key] = ts;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }

                    foreach (string lib in libs)
                    {
                        string sa = Path.Combine(lib, "steamapps");
                        string[] mans;
                        try { mans = Directory.GetFiles(sa, "appmanifest_*.acf"); } catch { continue; }
                        foreach (string m in mans)
                        {
                            try
                            {
                                var v = Vdf.Parse(File.ReadAllText(m));
                                var st = Vdf.Get(v, "AppState") as Dictionary<string, object>;
                                if (st == null) continue;
                                string appid = Vdf.GetS(st, "appid") ?? "";
                                string name = Vdf.GetS(st, "name") ?? ("Steam-Spiel " + appid);
                                string dir = Vdf.GetS(st, "installdir") ?? "";
                                appIds.Add(appid);
                                if (appid == "228980") continue; // Steamworks-Zusatzdateien
                                string full = Norm(Path.Combine(Path.Combine(sa, "common"), dir));
                                var g = new Game();
                                g.Id = "steam" + appid; g.Name = name; g.Platform = "Steam"; g.Path = full;
                                long sz; if (long.TryParse(Vdf.GetS(st, "SizeOnDisk") ?? "", out sz)) g.ReportedSize = sz;
                                long ts;
                                if (lastPlayed.TryGetValue(appid, out ts)) { g.LastPlayed = Epoch.AddSeconds(ts); g.LastSource = "Steam"; }
                                else if (long.TryParse(Vdf.GetS(st, "LastPlayed") ?? "", out ts) && ts > 0) { g.LastPlayed = Epoch.AddSeconds(ts); g.LastSource = "Steam"; }
                                g.UKind = "uri"; g.UArg = "steam://uninstall/" + appid;
                                g.Hint = "Steam fragt dich gleich, ob du das Spiel deinstallieren willst.";
                                if (paths.Add(full)) games.Add(g);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            // --- Epic Games
            try
            {
                string md = Path.Combine(Env("ProgramData"), @"Epic\EpicGamesLauncher\Data\Manifests");
                if (Directory.Exists(md))
                {
                    foreach (string f in Directory.GetFiles(md, "*.item"))
                    {
                        try
                        {
                            var o = Json.Parse(File.ReadAllText(f)) as Dictionary<string, object>;
                            if (o == null) continue;
                            object nm, loc, size, app;
                            o.TryGetValue("DisplayName", out nm); o.TryGetValue("InstallLocation", out loc);
                            o.TryGetValue("InstallSize", out size); o.TryGetValue("AppName", out app);
                            string path = Norm(loc as string ?? "");
                            if (path.Length <= 3 || !Directory.Exists(path)) continue;
                            var g = new Game();
                            g.Id = "epic" + games.Count; g.Name = nm as string ?? Path.GetFileName(path); g.Platform = "Epic Games"; g.Path = path;
                            if (size is double) g.ReportedSize = (long)(double)size;
                            g.UKind = "uri"; g.UArg = "com.epicgames.launcher://";
                            g.Hint = "Der Epic Launcher geht auf. Dort in der Bibliothek beim Spiel auf \"...\" und dann \"Deinstallieren\" klicken.";
                            if (paths.Add(path)) games.Add(g);
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // --- GOG
            try
            {
                using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (RegistryKey k = b.OpenSubKey(@"SOFTWARE\GOG.com\Games"))
                {
                    if (k != null)
                        foreach (string sub in k.GetSubKeyNames())
                        {
                            using (RegistryKey g1 = k.OpenSubKey(sub))
                            {
                                if (g1 == null) continue;
                                string path = Norm(g1.GetValue("path") as string ?? "");
                                if (path.Length <= 3 || !Directory.Exists(path)) continue;
                                var g = new Game();
                                g.Id = "gog" + sub; g.Name = g1.GetValue("gameName") as string ?? Path.GetFileName(path); g.Platform = "GOG"; g.Path = path;
                                if (paths.Add(path)) games.Add(g);
                            }
                        }
                }
            }
            catch { }

            // --- Ubisoft
            try
            {
                using (RegistryKey b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                using (RegistryKey k = b.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs"))
                {
                    if (k != null)
                        foreach (string sub in k.GetSubKeyNames())
                        {
                            using (RegistryKey g1 = k.OpenSubKey(sub))
                            {
                                if (g1 == null) continue;
                                string path = Norm(g1.GetValue("InstallDir") as string ?? "");
                                if (path.Length <= 3 || !Directory.Exists(path)) continue;
                                var g = new Game();
                                g.Id = "ubi" + sub; g.Name = Path.GetFileName(path); g.Platform = "Ubisoft"; g.Path = path;
                                g.UKind = "uri"; g.UArg = "uplay://";
                                g.Hint = "Ubisoft Connect geht auf. Dort beim Spiel \"Deinstallieren\" wählen.";
                                if (paths.Add(path)) games.Add(g);
                            }
                        }
                }
            }
            catch { }

            // --- Xbox / Game Pass (Ordner XboxGames auf jedem Laufwerk)
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    foreach (string rootName in new string[] { "XboxGames", @"Program Files\ModifiableWindowsApps" })
                    {
                        string xb = Path.Combine(d.Name, rootName);
                        if (!Directory.Exists(xb)) continue;
                        string[] dirs;
                        try { dirs = Directory.GetDirectories(xb); } catch { continue; }
                        foreach (string gd in dirs)
                        {
                            string nm = Path.GetFileName(gd);
                            if (nm.Equals("GameSave", StringComparison.OrdinalIgnoreCase)) continue;
                            var g = new Game();
                            g.Id = "xbox" + games.Count; g.Name = nm; g.Platform = "Xbox"; g.Path = Norm(gd);
                            g.UKind = "uri"; g.UArg = "ms-settings:appsfeatures";
                            g.Hint = "Die Windows-Einstellungen gehen auf. Dort das Spiel suchen und \"Deinstallieren\" klicken.";
                            if (paths.Add(g.Path)) games.Add(g);
                        }
                    }
                }
            }
            catch { }

            // --- EA, Riot, Battle.net, Rockstar & Co. ueber die Liste installierter Programme
            string[][] pubs = {
                new string[] { "electronic arts", "EA" }, new string[] { "riot games", "Riot" }, new string[] { "blizzard", "Battle.net" },
                new string[] { "rockstar games", "Rockstar" }, new string[] { "ubisoft", "Ubisoft" }, new string[] { "gog.com", "GOG" },
                new string[] { "mojang", "Minecraft" }, new string[] { "bethesda", "Bethesda" }, new string[] { "activision", "Battle.net" },
                new string[] { "2k", "2K" }, new string[] { "square enix", "Square Enix" }, new string[] { "bandai namco", "Bandai Namco" },
                new string[] { "hoyoverse", "HoYoverse" }, new string[] { "mihoyo", "HoYoverse" }, new string[] { "wargaming", "Wargaming" }
            };
            string[] gameFolders = { "\\ea games\\", "\\origin games\\", "\\riot games\\", "\\epic games\\", "\\gog games\\", "\\rockstar games\\", "\\ubisoft game launcher\\games\\", "\\steamlibrary\\", "\\games\\" };
            foreach (ProgItem p in programs)
            {
                if (p.Path.Length <= 3 || !GoodInstallPath(p.Path)) continue;
                string ln = p.Name.ToLowerInvariant();
                bool isLauncher = false;
                foreach (string l in Launchers) if (ln == l || ln.StartsWith(l + " ")) { isLauncher = true; break; }
                if (isLauncher || p.Important) continue;
                string platform = null;
                string pub = p.Publisher.ToLowerInvariant();
                foreach (string[] pp in pubs) if (pub.Contains(pp[0])) { platform = pp[1]; break; }
                string lp = (p.Path + "\\").ToLowerInvariant();
                if (platform == null) foreach (string gf in gameFolders) if (lp.Contains(gf)) { platform = "Sonstige"; break; }
                if (platform == null) continue;
                if (!Directory.Exists(p.Path)) continue;
                // Bereits erkannt? Dann nur Deinstallations-Befehl ergaenzen
                Game existing = null;
                foreach (Game g0 in games) if (g0.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase)) { existing = g0; break; }
                if (existing != null)
                {
                    if (existing.UKind == "" && p.Uninstall.Length > 0) { existing.UKind = "cmd"; existing.UArg = p.Uninstall; }
                    p.IsGame = true;
                    continue;
                }
                var g = new Game();
                g.Id = "reg" + p.Id; g.Name = p.Name; g.Platform = platform; g.Path = p.Path;
                g.ReportedSize = p.EstSize;
                if (p.Uninstall.Length > 0) { g.UKind = "cmd"; g.UArg = p.Uninstall; g.Hint = "Das Deinstallationsprogramm des Spiels startet gleich."; }
                p.IsGame = true;
                if (paths.Add(g.Path)) games.Add(g);
            }

            // GOG-Spiele: Deinstallationsbefehl aus der Programmliste holen
            foreach (Game g in games)
            {
                if (g.UKind != "") continue;
                foreach (ProgItem p in programs)
                    if (p.Path.Length > 3 && p.Path.Equals(g.Path, StringComparison.OrdinalIgnoreCase) && p.Uninstall.Length > 0)
                    { g.UKind = "cmd"; g.UArg = p.Uninstall; g.Hint = "Das Deinstallationsprogramm des Spiels startet gleich."; p.IsGame = true; break; }
                if (g.UKind == "") { g.UKind = "folder"; g.Hint = "Kein Deinstallationsprogramm gefunden. Der Ordner wird geöffnet; deinstalliere das Spiel am besten über seinen Launcher."; }
            }

            // Programme, die in einem Spiele-Ordner liegen, sind Spiele
            foreach (ProgItem p in programs)
                if (p.Path.Length > 3)
                    foreach (Game g in games)
                        if (IsUnderPath(p.Path, g.Path)) { p.IsGame = true; break; }

            // Zuletzt gespielt: Windows-Spuren, wenn der Launcher es nicht weiss
            foreach (Game g in games)
            {
                if (g.LastPlayed != DateTime.MinValue) continue;
                DateTime t = LastUsedUnder(usage, g.Path);
                if (t != DateTime.MinValue) { g.LastPlayed = t; g.LastSource = "Windows"; }
            }
            return games;
        }

        static void FinishGamesAndPrograms()
        {
            foreach (Game g in Games)
            {
                g.Moved = IsJunction(g.Path);
                DirNode n = Lookup(g.Path);
                if (n != null) g.Size = n.Size;
                else if (g.ReportedSize > 0) g.Size = g.ReportedSize;
                else g.Size = SizeOf(g.Path);
            }
            foreach (ProgItem p in Programs)
            {
                long s = 0;
                if (GoodInstallPath(p.Path)) { DirNode n = Lookup(p.Path); if (n != null) s = n.Size; }
                p.Size = s > 0 ? s : p.EstSize;
            }
        }

        // ---------------------------------------------------------- Muell, Reste, Vorschlaege

        static List<string> Expand(string pattern)
        {
            string p = Environment.ExpandEnvironmentVariables(pattern);
            var res = new List<string>();
            if (p.IndexOf('%') >= 0) return res; // Variable gibt es nicht
            if (p.IndexOf('*') < 0)
            {
                if (Directory.Exists(p) || File.Exists(p)) res.Add(Norm(p));
                return res;
            }
            string[] parts = p.Split('\\');
            var cur = new List<string>();
            cur.Add(parts[0] + "\\");
            for (int i = 1; i < parts.Length; i++)
            {
                string seg = parts[i];
                if (seg.Length == 0) continue;
                bool last = i == parts.Length - 1;
                var next = new List<string>();
                foreach (string c in cur)
                {
                    if (seg.IndexOf('*') >= 0)
                    {
                        try { foreach (string d in Directory.GetDirectories(c, seg)) next.Add(d); } catch { }
                        if (last) { try { foreach (string f in Directory.GetFiles(c, seg)) next.Add(f); } catch { } }
                    }
                    else
                    {
                        string q = Path.Combine(c, seg);
                        if (Directory.Exists(q) || (last && File.Exists(q))) next.Add(q);
                    }
                }
                cur = next;
            }
            for (int i = 0; i < cur.Count; i++) cur[i] = Norm(cur[i]);
            return cur;
        }

        static JunkItem MakeJunk(string id, string title, string desc, int safety, bool admin, bool contents, List<string> patterns)
        {
            var j = new JunkItem();
            j.Id = id; j.Title = title; j.Desc = desc; j.Safety = safety; j.NeedsAdmin = admin;
            var seen = new StrSet();
            foreach (string pat in patterns)
            {
                foreach (string p in Expand(pat))
                {
                    if (!seen.Add(p)) continue;
                    long s = SizeOf(p);
                    if (s <= 0) continue;
                    var jp = new JunkPath();
                    jp.Path = p; jp.Contents = contents && Directory.Exists(p); jp.Size = s;
                    j.Paths.Add(jp);
                    j.Size += s;
                }
            }
            return j;
        }

        static List<string> L(params string[] s) { return new List<string>(s); }

        static List<string> BrowserCaches()
        {
            var l = new List<string>();
            string[] chromium = {
                @"%LOCALAPPDATA%\Google\Chrome\User Data", @"%LOCALAPPDATA%\Microsoft\Edge\User Data",
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data", @"%LOCALAPPDATA%\Vivaldi\User Data",
                @"%APPDATA%\Opera Software\Opera Stable", @"%APPDATA%\Opera Software\Opera GX Stable",
                @"%LOCALAPPDATA%\Opera Software\Opera Stable", @"%LOCALAPPDATA%\Opera Software\Opera GX Stable"
            };
            foreach (string b in chromium)
            {
                foreach (string c in new string[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
                {
                    l.Add(b + "\\*\\" + c);
                    l.Add(b + "\\" + c);
                }
                l.Add(b + "\\ShaderCache");
                l.Add(b + "\\GrShaderCache");
            }
            l.Add(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2");
            return l;
        }

        static List<JunkItem> BuildJunk()
        {
            bool admin = IsAdmin();
            string win = Env("windir");
            string pd = Env("ProgramData");
            var junk = new List<JunkItem>();

            junk.Add(MakeJunk("temp", "Temporäre Dateien",
                "Zwischendateien, die Programme beim Arbeiten anlegen und oft vergessen. Dateien, die gerade benutzt werden, bleiben automatisch stehen.",
                0, false, true, L(@"%TEMP%", win + @"\Temp")));
            junk.Add(MakeJunk("browser", "Browser-Cache",
                "Zwischengespeicherte Webseiten von Chrome, Edge, Firefox, Opera & Co. Deine Passwörter, Lesezeichen und Logins bleiben erhalten. Am besten den Browser vorher schließen.",
                0, false, true, BrowserCaches()));
            junk.Add(MakeJunk("apps", "Cache von Discord, Spotify & Co.",
                "Zwischenspeicher von Apps. Die Apps laden das bei Bedarf einfach neu.",
                0, false, true, L(@"%APPDATA%\discord\Cache", @"%APPDATA%\discord\Code Cache", @"%APPDATA%\discord\GPUCache",
                    @"%LOCALAPPDATA%\Spotify\Data", @"%APPDATA%\Microsoft\Teams\Cache", @"%APPDATA%\Microsoft\Teams\Service Worker\CacheStorage",
                    @"%APPDATA%\Code\Cache", @"%APPDATA%\Code\CachedData", @"%APPDATA%\Slack\Cache", @"%APPDATA%\WhatsApp\Cache")));

            var shader = L(@"%LOCALAPPDATA%\D3DSCache", @"%LOCALAPPDATA%\NVIDIA\DXCache", @"%LOCALAPPDATA%\NVIDIA\GLCache",
                @"%LOCALAPPDATA%\AMD\DxCache", @"%LOCALAPPDATA%\AMD\DxcCache", @"%LOCALAPPDATA%\AMD\VkCache", @"%LOCALAPPDATA%\AMD\GLCache",
                @"%LOCALAPPDATA%\Intel\ShaderCache", @"%LOCALAPPDATA%Low\Intel\ShaderCache");
            foreach (string lib in SteamLibs) shader.Add(Path.Combine(lib, @"steamapps\shadercache"));
            junk.Add(MakeJunk("shader", "Shader-Cache (Grafik)",
                "Vorberechnete Grafik-Daten für Spiele. Wird automatisch neu erstellt; der erste Spielstart danach kann etwas länger dauern.",
                0, false, true, shader));

            var steamDl = new List<string>();
            foreach (string lib in SteamLibs) { steamDl.Add(Path.Combine(lib, @"steamapps\downloading")); steamDl.Add(Path.Combine(lib, @"steamapps\temp")); }
            junk.Add(MakeJunk("steamdl", "Steam-Downloadreste",
                "Abgebrochene oder alte Steam-Downloads. Laufende Downloads in Steam vorher pausieren.",
                0, false, true, steamDl));

            junk.Add(MakeJunk("crash", "Absturzberichte",
                "Berichte von abgestürzten Programmen. Braucht man normalerweise nie wieder.",
                0, false, true, L(@"%LOCALAPPDATA%\CrashDumps", win + @"\Minidump", @"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportArchive",
                    @"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportQueue", pd + @"\Microsoft\Windows\WER\ReportArchive", pd + @"\Microsoft\Windows\WER\ReportQueue")));
            var memdmp = MakeJunk("memdump", "Großer Absturz-Speicherabzug", "Eine riesige Datei von einem Windows-Absturz (Bluescreen). Kann weg.",
                0, true, false, L(win + @"\MEMORY.DMP"));
            if (!admin) memdmp.Tool = "cleanmgr";
            junk.Add(memdmp);

            junk.Add(MakeJunk("driver", "Treiber-Installationsreste",
                "Entpackte Installationsdateien von NVIDIA- und AMD-Treibern. Der installierte Treiber bleibt erhalten.",
                0, false, false, L(@"C:\NVIDIA", @"C:\AMD")));

            var wu = MakeJunk("winupdate", "Windows-Update-Reste",
                "Bereits installierte Update-Downloads. Windows lädt sie bei Bedarf neu herunter.",
                0, true, true, L(win + @"\SoftwareDistribution\Download",
                    win + @"\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"));
            if (!admin) wu.Tool = "cleanmgr";
            junk.Add(wu);

            var rb = new JunkItem();
            rb.Id = "recycle"; rb.Title = "Papierkorb"; rb.Special = "recycle"; rb.Tool = "recycle"; rb.Safety = 0;
            rb.Desc = "Dateien, die du schon gelöscht hast, liegen noch im Papierkorb und belegen Platz.";
            rb.Size = Native.RecycleBinSize();
            junk.Add(rb);

            var wo = new JunkItem();
            wo.Id = "windowsold"; wo.Title = "Alte Windows-Installation (Windows.old)"; wo.Special = "windowsold"; wo.Tool = "cleanmgr"; wo.Safety = 1;
            wo.Desc = "Reste vom letzten großen Windows-Upgrade. Nur nötig, wenn du zur alten Windows-Version zurück willst. Entfernen geht über das Windows-Tool \"Datenträgerbereinigung\" -> \"Systemdateien bereinigen\".";
            string wop = Path.Combine(Path.GetPathRoot(win), "Windows.old");
            if (Directory.Exists(wop)) { wo.Size = SizeOf(wop); if (wo.Size == 0) wo.Size = QuickSize(wop); }
            junk.Add(wo);

            var hb = new JunkItem();
            hb.Id = "hiber"; hb.Title = "Ruhezustand-Datei (hiberfil.sys)"; hb.Special = "hiber"; hb.Tool = "hiber"; hb.Safety = 1;
            hb.Desc = "Windows speichert hier den Arbeitsspeicher für den Ruhezustand. Schaltest du den Ruhezustand aus, verschwindet die Datei. Nachteil: kein Ruhezustand mehr und \"Schnellstart\" ist aus (der PC startet minimal langsamer).";
            string hp = Path.Combine(Path.GetPathRoot(win), "hiberfil.sys");
            try { if (File.Exists(hp)) hb.Size = new FileInfo(hp).Length; } catch { }
            if (hb.Size == 0) { DirNode r = Lookup(Path.GetPathRoot(win)); if (r != null) foreach (FileRec f in Files) if (f.Dir == r && f.Name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase)) hb.Size = f.Size; }
            junk.Add(hb);

            return junk;
        }

        public static void Analyze()
        {
            Junk = BuildJunk();
            Leftovers = FindLeftovers();
            BuildAllowed();
            BuildSuggestions();
        }

        static string Key(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        static List<Leftover> FindLeftovers()
        {
            var res = new List<Leftover>();
            int n = 0;

            // Steam: Spieleordner ohne installiertes Spiel
            var installed = new StrSet();
            foreach (Game g in Games) installed.Add(g.Path);
            foreach (string lib in SteamLibs)
            {
                string common = Path.Combine(lib, @"steamapps\common");
                string[] dirs;
                try { dirs = Directory.GetDirectories(common); } catch { dirs = new string[0]; }
                foreach (string d in dirs)
                {
                    string nd = Norm(d);
                    if (installed.Contains(nd)) continue;
                    string nm = Path.GetFileName(nd);
                    if (nm.Equals("Steamworks Shared", StringComparison.OrdinalIgnoreCase) || nm.StartsWith("Steam Controller", StringComparison.OrdinalIgnoreCase)) continue;
                    long s = SizeOf(nd);
                    if (s < MB) continue;
                    var l = new Leftover();
                    l.Id = "l" + (n++); l.Title = nm; l.Path = nd; l.Kind = "Steam-Spielordner"; l.Size = s; l.Newest = NewestOf(nd); l.Safety = 0;
                    l.Reason = "Steam kennt dieses Spiel nicht mehr als installiert - der Ordner ist ein Rest.";
                    res.Add(l);
                }
                string ws = Path.Combine(lib, @"steamapps\workshop\content");
                try { dirs = Directory.GetDirectories(ws); } catch { dirs = new string[0]; }
                foreach (string d in dirs)
                {
                    string id = Path.GetFileName(d);
                    if (SteamAppIds.Contains(id)) continue;
                    long s = SizeOf(d);
                    if (s < MB) continue;
                    var l = new Leftover();
                    l.Id = "l" + (n++); l.Title = "Workshop-Mods (Spiel-ID " + id + ")"; l.Path = Norm(d); l.Kind = "Steam-Workshop"; l.Size = s; l.Newest = NewestOf(d); l.Safety = 0;
                    l.Reason = "Mods für ein Steam-Spiel, das nicht mehr installiert ist.";
                    res.Add(l);
                }
            }

            // Epic: Ordner im Epic-Spieleordner ohne installiertes Spiel
            var epicRoots = new StrSet();
            foreach (Game g in Games) if (g.Platform == "Epic Games") { string p = Path.GetDirectoryName(g.Path); if (p != null) epicRoots.Add(Norm(p)); }
            foreach (string er in epicRoots)
            {
                if (!GoodInstallPath(er)) continue;
                string[] dirs;
                try { dirs = Directory.GetDirectories(er); } catch { continue; }
                foreach (string d in dirs)
                {
                    string nd = Norm(d), nm = Path.GetFileName(nd);
                    if (installed.Contains(nd)) continue;
                    if (nm.Equals("Launcher", StringComparison.OrdinalIgnoreCase) || nm.Equals("DirectXRedist", StringComparison.OrdinalIgnoreCase) || nm.StartsWith("Epic Online", StringComparison.OrdinalIgnoreCase)) continue;
                    long s = SizeOf(nd);
                    if (s < 50 * MB) continue;
                    var l = new Leftover();
                    l.Id = "l" + (n++); l.Title = nm; l.Path = nd; l.Kind = "Epic-Spielordner"; l.Size = s; l.Newest = NewestOf(nd); l.Safety = 1;
                    l.Reason = "Liegt im Epic-Spieleordner, aber Epic kennt kein installiertes Spiel dazu.";
                    res.Add(l);
                }
            }

            // Spielstaende & App-Daten von Dingen, die nicht mehr installiert sind
            var keys = new List<string>();
            foreach (Game g in Games) { keys.Add(Key(g.Name)); keys.Add(Key(Path.GetFileName(g.Path))); }
            foreach (ProgItem p in Programs)
            {
                keys.Add(Key(p.Name)); keys.Add(Key(p.Publisher));
                if (p.Path.Length > 3) keys.Add(Key(Path.GetFileName(p.Path)));
                foreach (string w in p.Name.Split(' ', '-', '_', '.', '(', ')')) if (w.Length >= 5) keys.Add(Key(w));
            }
            keys.RemoveAll(delegate (string k) { return k.Length < 4; });

            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string up = Env("USERPROFILE");
            var roots = new List<object[]>();
            roots.Add(new object[] { Path.Combine(docs, "My Games"), 5 * MB, "Spielstand-Ordner", 0 });
            roots.Add(new object[] { Path.Combine(up, "Saved Games"), 5 * MB, "Spielstand-Ordner", 0 });
            roots.Add(new object[] { Env("LOCALAPPDATA"), 200 * MB, "App-Daten", 120 });
            roots.Add(new object[] { Env("APPDATA"), 200 * MB, "App-Daten", 120 });
            roots.Add(new object[] { Path.Combine(up, @"AppData\LocalLow"), 50 * MB, "Spiel-/App-Daten", 120 });

            var skip = new StrSet() {
                "Microsoft", "Packages", "Temp", "Google", "Mozilla", "Programs", "Comms", "ConnectedDevicesPlatform", "D3DSCache", "NVIDIA",
                "NVIDIA Corporation", "AMD", "Intel", "CrashDumps", "Publishers", "Steam", "Discord", "npm", "npm-cache", "pip", "NuGet",
                "VirtualStore", "Package Cache", "PeopleAppData", "OneDrive", "Microsoft Office", "MicrosoftEdge", "Apple", "Apple Computer",
                "History", "Low", "SquirrelTemp", "Sun", "Java", "IsolatedStorage", "Adobe", "CEF", "Battle.net", "Blizzard Entertainment",
                "EpicGamesLauncher", "Epic", "Origin", "Electronic Arts", "Ubisoft Game Launcher", "Riot Games", "GOG.com", "Rockstar Games",
                "Unity", "UnrealEngine", "Godot", "Spotify", "Code", "pypa", "Python", "Programs", "Windows", "fontconfig", "Opera Software",
                "BraveSoftware", "Vivaldi", "Chromium", "Slack", "WhatsApp", "Zoom", "Teams", "Claude", "AnthropicClaude", "obsidian", "Obsidian"
            };

            foreach (object[] r in roots)
            {
                string rp = (string)r[0];
                long min = (long)r[1];
                string kind = (string)r[2];
                int unusedDays = (int)r[3];
                if (string.IsNullOrEmpty(rp) || !Directory.Exists(rp)) continue;
                string[] dirs;
                try { dirs = Directory.GetDirectories(rp); } catch { continue; }
                foreach (string d in dirs)
                {
                    string nm = Path.GetFileName(d);
                    if (skip.Contains(nm)) continue;
                    try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    string k = Key(nm);
                    if (k.Length < 3) continue;
                    bool matched = false;
                    foreach (string kk in keys) if (kk.Contains(k) || k.Contains(kk)) { matched = true; break; }
                    if (!matched)
                        foreach (string w in nm.Split(' ', '-', '_', '.'))
                        {
                            string wk = Key(w);
                            if (wk.Length < 5) continue;
                            foreach (string kk in keys) if (kk.Contains(wk)) { matched = true; break; }
                            if (matched) break;
                        }
                    if (matched) continue;
                    long s = SizeOf(d);
                    if (s < min) continue;
                    DateTime newest = NewestOf(d);
                    if (unusedDays > 0 && newest != DateTime.MinValue && (DateTime.UtcNow - newest).TotalDays < unusedDays) continue;
                    var l = new Leftover();
                    l.Id = "l" + (n++); l.Title = nm; l.Path = Norm(d); l.Kind = kind; l.Size = s; l.Newest = newest; l.Safety = 1;
                    l.Reason = kind == "Spielstand-Ordner"
                        ? "Spielstände/Einstellungen eines Spiels, das wohl nicht mehr installiert ist. Achtung: Ohne Cloud-Speicher ist der Spielfortschritt danach weg."
                        : "Daten eines Programms oder Spiels, das wohl nicht mehr installiert ist. Bitte kurz prüfen, ob du den Namen kennst.";
                    res.Add(l);
                }
            }
            res.Sort(delegate (Leftover a, Leftover b) { return b.Size.CompareTo(a.Size); });
            return res;
        }

        static string DownloadsDir()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    if (k != null)
                    {
                        string v = k.GetValue("{374DE290-123F-4565-9164-39C4925E467B}", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (!string.IsNullOrEmpty(v)) return Norm(Environment.ExpandEnvironmentVariables(v));
                    }
                }
            }
            catch { }
            return Norm(Path.Combine(Env("USERPROFILE"), "Downloads"));
        }

        static void BuildAllowed()
        {
            var a = new StrSet();
            foreach (JunkItem j in Junk) foreach (JunkPath p in j.Paths) a.Add(p.Path);
            foreach (Leftover l in Leftovers) a.Add(l.Path);
            AllowedRoots = a;
        }

        static readonly StrSet InstallerExt = new StrSet() { ".exe", ".msi", ".iso", ".zip", ".rar", ".7z", ".img" };

        static void BuildSuggestions()
        {
            var s = new List<Dictionary<string, object>>();
            DateTime now = DateTime.UtcNow;
            var st = LoadSettings();
            double gameDays = SetNum(st, "gameDays", 90), gameMin = SetNum(st, "gameMinGB", 3);
            double oldMonths = SetNum(st, "oldMonths", 12), oldMin = SetNum(st, "oldMinMB", 500), dlDays = SetNum(st, "dlDays", 30);
            var groupsOn = new StrSet();
            var gl = st["sugGroups"] as List<object>;
            if (gl != null) foreach (object g0 in gl) if (g0 is string) groupsOn.Add((string)g0);

            foreach (JunkItem j in Junk)
            {
                if (j.Size < 20 * MB) continue;
                Dictionary<string, object> action;
                if (j.Tool.Length > 0) action = D("type", "tool", "tool", j.Tool);
                else action = D("type", "delete", "items", JunkItems(j));
                s.Add(D("id", "j_" + j.Id, "group", "Müll", "title", j.Title, "detail", j.Desc, "size", j.Size, "safety", j.Safety, "action", action));
            }
            foreach (Leftover l in Leftovers)
            {
                if (l.Size < 20 * MB) continue;
                s.Add(D("id", "l_" + l.Id, "group", "Reste", "title", l.Title + " (" + l.Kind + ")", "detail", l.Reason, "path", l.Path, "size", l.Size, "safety", l.Safety,
                    "action", D("type", "delete", "items", new List<object> { D("path", l.Path, "contents", false, "size", l.Size) })));
            }
            foreach (Game g in Games)
            {
                if (g.Size < (long)(gameMin * GB)) continue;
                bool unknown = g.LastPlayed == DateTime.MinValue;
                double days = unknown ? 9999 : (now - g.LastPlayed.ToUniversalTime()).TotalDays;
                if (days < gameDays) continue;
                string detail = unknown
                    ? "Wann du es zuletzt gespielt hast, ist nicht bekannt. Spielst du es noch?"
                    : "Zuletzt gespielt vor " + Ago(days) + ". Deine Spielstände bleiben bei den meisten Spielen in der Cloud gespeichert.";
                s.Add(D("id", "g_" + g.Id, "group", "Spiele", "title", g.Name + " (" + g.Platform + ")", "detail", detail, "size", g.Size, "safety", 2,
                    "action", D("type", "uninstall", "kind", "game", "id", g.Id)));
            }

            // Programme, die lange nicht benutzt wurden (keine Treiber/Laufzeitbibliotheken)
            foreach (ProgItem p in Programs)
            {
                if (p.IsGame || p.Important || p.Uninstall.Length == 0 || p.Size < 300 * MB) continue;
                string detail;
                if (p.LastUsed != DateTime.MinValue)
                {
                    double days = (now - p.LastUsed.ToUniversalTime()).TotalDays;
                    if (days < gameDays) continue;
                    detail = "Zuletzt benutzt vor " + Ago(days) + ". Brauchst du es noch?";
                }
                else
                {
                    // Unbekannt: nur vorschlagen, wenn es gross ist und schon lange drauf ist
                    if (p.Size < 1 * GB || p.InstallDate == DateTime.MinValue || (now - p.InstallDate.ToUniversalTime()).TotalDays < 180) continue;
                    detail = "Wann du es zuletzt benutzt hast, ist nicht bekannt. Brauchst du es noch?";
                }
                s.Add(D("id", "p_" + p.Id, "group", "Programme", "title", p.Name, "detail", detail, "size", p.Size, "safety", 2,
                    "action", D("type", "uninstall", "kind", "program", "id", p.Id)));
            }

            // Alte Installer und Archive im Download-Ordner
            string dl = DownloadsDir();
            DirNode dln = Lookup(dl);
            if (dln != null)
            {
                var items = new List<object>();
                long total = 0;
                foreach (FileRec f in Files)
                {
                    if (!f.Dir.IsUnder(dln)) continue;
                    if (!InstallerExt.Contains(SafeExt(f.Name))) continue;
                    if ((now - f.Write).TotalDays < dlDays) continue;
                    items.Add(D("path", f.FullPath(), "contents", false, "size", f.Size));
                    total += f.Size;
                }
                if (total >= 20 * MB)
                    s.Add(D("id", "dl_installer", "group", "Downloads", "title", items.Count + " alte Installer & Archive im Download-Ordner",
                        "detail", "Setup-Dateien (.exe, .msi), ISOs und ZIPs, die älter als " + (int)dlDays + " Tage sind. Die Programme sind meist schon installiert.",
                        "size", total, "safety", 1, "action", D("type", "delete", "items", items)));
            }

            // Grosse Dateien, die seit ueber einem Jahr keiner angefasst hat
            long oldTotal = 0; int oldCount = 0;
            foreach (FileRec f in Files)
            {
                if (FileNeeded(f) || f.Size < (long)(oldMin * MB)) continue;
                if ((now - f.LastUse()).TotalDays < oldMonths * 30.4) continue;
                if (dln != null && f.Dir.IsUnder(dln) && InstallerExt.Contains(SafeExt(f.Name))) continue;
                oldTotal += f.Size; oldCount++;
            }
            if (oldTotal > 0)
                s.Add(D("id", "oldfiles", "group", "Dateien", "title", oldCount + " große Dateien seit über " + (int)oldMonths + " Monaten unbenutzt",
                    "detail", "Videos, Archive und andere große Dateien, die du lange nicht geöffnet hast. Schau sie dir einzeln an.",
                    "size", oldTotal, "safety", 2, "action", D("type", "tab", "tab", "old")));

            if (DupGroups != null)
            {
                long w = 0; foreach (var g in DupGroups) w += g[0].Size * (g.Count - 1);
                if (w > 0)
                    s.Add(D("id", "dupes", "group", "Dateien", "title", "Doppelte Dateien", "detail", "Dieselbe Datei liegt mehrmals auf deinem PC. Eine Kopie reicht.",
                        "size", w, "safety", 1, "action", D("type", "tab", "tab", "dupes")));
            }

            s.RemoveAll(delegate (Dictionary<string, object> x) { return !groupsOn.Contains((string)x["group"]); });
            s.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            {
                int c = ((int)a["safety"]).CompareTo((int)b["safety"]);
                if (c != 0) return c;
                return ((long)b["size"]).CompareTo((long)a["size"]);
            });
            Suggestions = s;
        }

        static List<object> JunkItems(JunkItem j)
        {
            var l = new List<object>();
            foreach (JunkPath p in j.Paths) l.Add(D("path", p.Path, "contents", p.Contents, "size", p.Size));
            return l;
        }

        static string Ago(double days)
        {
            if (days < 60) return (int)days + " Tagen";
            if (days < 730) return (int)(days / 30) + " Monaten";
            return (int)(days / 365) + " Jahren";
        }

        // ---------------------------------------------------------- Abfragen fuer die Oberflaeche

        public static object Status()
        {
            double el = 0;
            if (State == "scanning" || State == "analyzing") el = (DateTime.Now - ScanStart).TotalSeconds;
            else if (ScanEnd > ScanStart) el = (ScanEnd - ScanStart).TotalSeconds;
            return D("state", State, "files", FilesScanned, "dirs", DirsScanned, "bytes", BytesScanned, "current", Current ?? "",
                "elapsed", el, "error", Error, "admin", IsAdmin(), "exe", App.ExePath != null, "dupState", DupState, "delState", DelState, "hasData", Roots.Count > 0);
        }

        public static object Overview()
        {
            lock (Lock)
            {
                var cats = new List<object>();
                for (int i = 0; i < CatNames.Length; i++) cats.Add(D("id", i, "name", CatNames[i], "size", CatSizes[i]));
                long sugTotal = 0, safe = 0;
                foreach (var s in Suggestions) { long v = (long)s["size"]; sugTotal += v; if ((int)s["safety"] == 0) safe += v; }
                long gamesSize = 0; foreach (Game g in Games) gamesSize += g.Size;
                long junkSize = 0; foreach (JunkItem j in Junk) if (j.Special != "hiber" && j.Special != "windowsold") junkSize += j.Size;
                long leftSize = 0; foreach (Leftover l in Leftovers) leftSize += l.Size;
                long progFree = 0; foreach (ProgItem p in Programs) if (!p.IsGame && !p.Important && p.Uninstall.Length > 0) progFree += p.Size;
                var usage = new List<object>();
                string[] uid = { "mine", "games", "programs", "appdata", "windows", "recovery" };
                for (int i = 0; i < SpaceUse.Length; i++) usage.Add(D("id", uid[i], "size", SpaceUse[i]));
                long dupW = -1;
                if (DupGroups != null) { dupW = 0; foreach (var g in DupGroups) dupW += g[0].Size * (g.Count - 1); }
                var top = new List<object>();
                foreach (DirNode r in Roots)
                {
                    if (r.Children == null) continue;
                    var ch = new List<DirNode>(r.Children);
                    ch.Sort(delegate (DirNode a, DirNode b) { return b.Size.CompareTo(a.Size); });
                    for (int i = 0; i < ch.Count && i < 6; i++) top.Add(D("name", ch[i].Name, "path", ch[i].FullPath(), "size", ch[i].Size));
                }
                return D("drives", Drives(), "categories", cats, "suggestTotal", sugTotal, "safeTotal", safe, "games", Games.Count,
                    "gamesSize", gamesSize, "programs", Programs.Count, "junkSize", junkSize, "leftoverSize", leftSize, "leftovers", Leftovers.Count,
                    "dupWasted", dupW, "denied", DeniedDirs, "cloudFiles", CloudFiles, "files", FilesScanned, "admin", IsAdmin(), "exe", App.ExePath != null,
                    "scanTime", Ms(ScanEnd), "topFolders", top, "usage", usage, "progFree", progFree,
                    "maxFree", gamesSize + progFree + SpaceUse[0] + junkSize + leftSize);
            }
        }

        static Dictionary<string, object> FileJson(FileRec f)
        {
            string hint = "";
            if (f.Dir.Parent == null)
            {
                string n = f.Name.ToLowerInvariant();
                if (n == "hiberfil.sys") hint = "Ruhezustand-Datei von Windows (siehe Müll -> Ruhezustand)";
                else if (n == "pagefile.sys") hint = "Auslagerungsdatei - Windows braucht sie";
                else if (n == "swapfile.sys") hint = "Auslagerungsdatei - Windows braucht sie";
            }
            int need = FileNeed(f);
            return D("path", f.FullPath(), "name", f.Name, "size", f.Size, "write", Ms(f.Write), "access", Ms(f.Access),
                "lastUse", Ms(f.LastUse()), "cat", (int)f.Cat, "zone", (int)f.Zone, "hint", hint, "need", need, "needWhy", NeedText((byte)need));
        }

        public static object BigFiles(bool userOnly)
        {
            lock (Lock)
            {
                var l = new List<FileRec>();
                foreach (FileRec f in Files) if (!FileNeeded(f)) l.Add(f);
                l.Sort(delegate (FileRec a, FileRec b) { return b.Size.CompareTo(a.Size); });
                var res = new List<object>();
                for (int i = 0; i < l.Count && i < 400; i++) res.Add(FileJson(l[i]));
                return res;
            }
        }

        public static object OldFiles(int months, long minBytes, bool userOnly)
        {
            lock (Lock)
            {
                DateTime limit = DateTime.UtcNow.AddMonths(-months);
                var l = new List<FileRec>();
                foreach (FileRec f in Files)
                    if (!FileNeeded(f) && f.Size >= minBytes && f.LastUse() < limit) l.Add(f);
                l.Sort(delegate (FileRec a, FileRec b) { return b.Size.CompareTo(a.Size); });
                var res = new List<object>();
                long total = 0;
                foreach (FileRec f in l) total += f.Size;
                for (int i = 0; i < l.Count && i < 500; i++) res.Add(FileJson(l[i]));
                return D("files", res, "count", l.Count, "total", total);
            }
        }

        public static object Folder(string path)
        {
            lock (Lock)
            {
                if (string.IsNullOrEmpty(path))
                {
                    var ch = new List<object>();
                    foreach (DirNode r in Roots) ch.Add(D("name", r.Name, "path", r.Name, "size", r.Size, "files", r.Files, "newest", Ms(r.Newest), "denied", r.Denied, "zone", 0));
                    return D("path", "", "name", "Dieser PC", "size", 0, "crumbs", new List<object>(), "children", ch, "files", new List<object>(), "rest", 0);
                }
                DirNode n = Lookup(path);
                if (n == null) return D("error", "Ordner nicht gefunden");
                var crumbs = new List<object>();
                DirNode c = n;
                while (c != null) { crumbs.Insert(0, D("name", c.Name, "path", c.FullPath())); c = c.Parent; }
                var kids = new List<DirNode>();
                if (n.Children != null) kids.AddRange(n.Children);
                kids.Sort(delegate (DirNode a, DirNode b) { return b.Size.CompareTo(a.Size); });
                var cj = new List<object>();
                for (int i = 0; i < kids.Count && i < 300; i++)
                    cj.Add(D("name", kids[i].Name, "path", kids[i].FullPath(), "size", kids[i].Size, "files", kids[i].Files,
                        "newest", Ms(kids[i].Newest), "denied", kids[i].Denied, "zone", (int)kids[i].Zone,
                        "need", (int)kids[i].Need, "needWhy", NeedText(kids[i].Need)));
                var fl = new List<FileRec>();
                foreach (FileRec f in Files) if (f.Dir == n) fl.Add(f);
                fl.Sort(delegate (FileRec a, FileRec b) { return b.Size.CompareTo(a.Size); });
                var fj = new List<object>();
                long listed = 0;
                for (int i = 0; i < fl.Count && i < 200; i++) { fj.Add(FileJson(fl[i])); listed += fl[i].Size; }
                return D("path", n.FullPath(), "name", n.Name, "size", n.Size, "files", fj, "children", cj, "crumbs", crumbs,
                    "rest", Math.Max(0, n.Own - listed), "zone", (int)n.Zone, "denied", n.Denied);
            }
        }

        public static object GamesJson()
        {
            lock (Lock)
            {
                var l = new List<Game>(Games);
                l.Sort(delegate (Game a, Game b) { return b.Size.CompareTo(a.Size); });
                var res = new List<object>();
                foreach (Game g in l)
                    res.Add(D("id", g.Id, "name", g.Name, "platform", g.Platform, "path", g.Path, "size", g.Size,
                        "lastPlayed", Ms(g.LastPlayed), "lastSource", g.LastSource, "hint", g.Hint, "canUninstall", g.UKind != "", "moved", g.Moved, "canMove", g.Platform != "Xbox" && !g.Moved));
                return res;
            }
        }

        public static object ProgramsJson()
        {
            lock (Lock)
            {
                var l = new List<ProgItem>();
                foreach (ProgItem p in Programs) if (!p.IsGame) l.Add(p);
                l.Sort(delegate (ProgItem a, ProgItem b) { return b.Size.CompareTo(a.Size); });
                var res = new List<object>();
                foreach (ProgItem p in l)
                    res.Add(D("id", p.Id, "name", p.Name, "publisher", p.Publisher, "version", p.Version, "path", p.Path, "size", p.Size,
                        "installDate", Ms(p.InstallDate), "lastUsed", Ms(p.LastUsed), "important", p.Important, "canUninstall", p.Uninstall.Length > 0));
                return res;
            }
        }

        public static object JunkJson()
        {
            lock (Lock)
            {
                bool admin = IsAdmin();
                var res = new List<object>();
                foreach (JunkItem j in Junk)
                {
                    var paths = new List<object>();
                    foreach (JunkPath p in j.Paths) paths.Add(D("path", p.Path, "contents", p.Contents, "size", p.Size));
                    res.Add(D("id", j.Id, "title", j.Title, "desc", j.Desc, "size", j.Size, "safety", j.Safety, "needsAdmin", j.NeedsAdmin && !admin,
                        "tool", j.Tool, "special", j.Special, "paths", paths));
                }
                return res;
            }
        }

        public static object LeftoversJson()
        {
            lock (Lock)
            {
                var res = new List<object>();
                foreach (Leftover l in Leftovers)
                    res.Add(D("id", l.Id, "title", l.Title, "path", l.Path, "kind", l.Kind, "reason", l.Reason, "size", l.Size, "safety", l.Safety, "newest", Ms(l.Newest)));
                return res;
            }
        }

        public static object SuggestionsJson() { lock (Lock) { return Suggestions; } }

        // ---------------------------------------------------------- Doppelte Dateien

        public static void StartDupes()
        {
            if (DupState == "running" || Roots.Count == 0) return;
            DupCancel = false; DupState = "running"; DupDone = 0; DupTotal = 0;
            var t = new Thread(DupWorker);
            t.IsBackground = true;
            t.Start();
        }

        static void DupWorker()
        {
            try
            {
                var bySize = new Dictionary<long, List<FileRec>>();
                lock (Lock)
                {
                    foreach (FileRec f in Files)
                    {
                        if (FileNeeded(f)) continue;
                        List<FileRec> l;
                        if (!bySize.TryGetValue(f.Size, out l)) { l = new List<FileRec>(); bySize[f.Size] = l; }
                        l.Add(f);
                    }
                }
                var cand = new List<List<FileRec>>();
                foreach (var kv in bySize) if (kv.Value.Count > 1) cand.Add(kv.Value);

                // Schritt 1: Anfang + Ende vergleichen (schnell)
                var stage2 = new List<List<FileRec>>();
                foreach (var grp in cand)
                {
                    if (DupCancel) { DupState = "idle"; return; }
                    var byHash = new Dictionary<string, List<FileRec>>();
                    foreach (FileRec f in grp)
                    {
                        string h = PartialHash(f.FullPath(), f.Size);
                        if (h == null) continue;
                        List<FileRec> l;
                        if (!byHash.TryGetValue(h, out l)) { l = new List<FileRec>(); byHash[h] = l; }
                        l.Add(f);
                    }
                    foreach (var kv in byHash) if (kv.Value.Count > 1) stage2.Add(kv.Value);
                }
                long total = 0;
                foreach (var g in stage2) total += g[0].Size * g.Count;
                DupTotal = total;

                // Schritt 2: ganze Datei vergleichen (sicher)
                var result = new List<List<FileRec>>();
                foreach (var grp in stage2)
                {
                    var byHash = new Dictionary<string, List<FileRec>>();
                    foreach (FileRec f in grp)
                    {
                        if (DupCancel) { DupState = "idle"; return; }
                        string h = FullHash(f.FullPath());
                        if (h == null) continue;
                        List<FileRec> l;
                        if (!byHash.TryGetValue(h, out l)) { l = new List<FileRec>(); byHash[h] = l; }
                        l.Add(f);
                    }
                    foreach (var kv in byHash) if (kv.Value.Count > 1) result.Add(kv.Value);
                }
                result.Sort(delegate (List<FileRec> a, List<FileRec> b) { return (b[0].Size * (b.Count - 1)).CompareTo(a[0].Size * (a.Count - 1)); });
                lock (Lock) { DupGroups = result; BuildSuggestions(); }
                DupState = "done";
            }
            catch (Exception ex) { Error = ex.Message; DupState = "error"; }
        }

        static string PartialHash(string path, long size)
        {
            try
            {
                using (var md5 = MD5.Create())
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buf = new byte[65536];
                    int n = fs.Read(buf, 0, buf.Length);
                    md5.TransformBlock(buf, 0, n, null, 0);
                    if (size > 131072) { fs.Seek(-65536, SeekOrigin.End); n = fs.Read(buf, 0, buf.Length); }
                    md5.TransformFinalBlock(buf, 0, n);
                    return Convert.ToBase64String(md5.Hash);
                }
            }
            catch { return null; }
        }

        static string FullHash(string path)
        {
            try
            {
                using (var md5 = MD5.Create())
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                {
                    var buf = new byte[1 << 20];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (DupCancel) return null;
                        md5.TransformBlock(buf, 0, n, null, 0);
                        DupDone += n;
                    }
                    md5.TransformFinalBlock(buf, 0, 0);
                    return Convert.ToBase64String(md5.Hash);
                }
            }
            catch { return null; }
        }

        public static object DupesJson()
        {
            lock (Lock)
            {
                var groups = new List<object>();
                long wasted = 0;
                if (DupGroups != null)
                {
                    foreach (var g in DupGroups) wasted += g[0].Size * (g.Count - 1);
                    for (int i = 0; i < DupGroups.Count && i < 400; i++)
                    {
                        var g = DupGroups[i];
                        var fl = new List<object>();
                        foreach (FileRec f in g) fl.Add(FileJson(f));
                        groups.Add(D("size", g[0].Size, "wasted", g[0].Size * (g.Count - 1), "files", fl));
                    }
                }
                return D("state", DupState, "done", DupDone, "total", DupTotal, "groups", groups, "wasted", wasted, "count", DupGroups == null ? 0 : DupGroups.Count);
            }
        }


        // ---------------------------------------------------------- Was der PC braucht (wird nie zum Loeschen angezeigt)

        public static string NeedText(byte n)
        {
            switch (n)
            {
                case 1: return "Wird von Windows gebraucht";
                case 2: return "Gehört zu einem Spiel";
                case 3: return "Gehört zu einem Programm";
                case 4: return "Daten & Einstellungen von Apps";
                case 5: return "Spielstände";
                case 6: return "Wiederherstellung & Start von Windows";
                case 7: return "Gehört zu PCleaner";
                default: return "";
            }
        }

        // Ordner im Benutzerprofil, in denen deine eigenen Dateien liegen. Alles andere im Profil gehört zu Apps.
        static readonly StrSet PersonalTop = new StrSet() {
            "desktop", "documents", "dokumente", "downloads", "pictures", "bilder", "videos", "music", "musik", "favorites", "favoriten",
            "contacts", "kontakte", "links", "searches", "3d objects", "onedrive", "dropbox", "google drive", "icloud drive", "icloudphotos", "mega", "nextcloud"
        };
        static readonly StrSet RecoveryTop = new StrSet() {
            "recover", "recovery", "recoveryimage", "boot", "efi", "oem", "drivers", "swsetup", "system.sav", "$sysreset", "$winreagent", "perflogs"
        };
        static readonly StrSet NeededFiles = new StrSet() {
            "install.wim", "install.esd", "install.swm", "winre.wim", "boot.wim", "boot.sdi", "bootmgr", "bootnxt", "pagefile.sys", "hiberfil.sys", "swapfile.sys"
        };
        static readonly string[] SaveWords = { "game", "save", "spielst", "rockstar", "electronic arts", "ubisoft", "paradox", "klei", "bioware",
            "bethesda", "cd projekt", "witcher", "simulator", "battlefield", "call of duty", "fifa", "ea sports", "2k", "sims", "minecraft", "steam", "riot", "epic" };

        static bool IsSaveFolder(string name)
        {
            string n = name.ToLowerInvariant();
            foreach (string w in SaveWords) if (n.Contains(w)) return true;
            return false;
        }

        public static int FileNeed(FileRec f)
        {
            if (f.Dir.Need != 0) return f.Dir.Need;
            if (NeededFiles.Contains(f.Name)) return 6;
            if (f.Dir.Parent == null && SafeExt(f.Name).Equals(".sys", StringComparison.OrdinalIgnoreCase)) return 1;
            return 0;
        }
        public static bool FileNeeded(FileRec f) { return FileNeed(f) != 0; }

        static void Seed(string path, byte code)
        {
            if (string.IsNullOrEmpty(path) || path.Length <= 3) return;
            DirNode n = Lookup(path);
            if (n != null && n.Parent != null && n.Need == 0) n.Need = code;
        }

        static long[] SpaceUse = new long[6];   // 0 deine Dateien, 1 Spiele, 2 Programme, 3 App-Daten, 4 Windows, 5 Wiederherstellung

        static void BuildUsage()
        {
            var u = new long[6];
            var stack = new Stack<KeyValuePair<DirNode, int>>();
            foreach (DirNode r in Roots) { u[4] += r.Own; if (r.Children != null) foreach (DirNode c in r.Children) stack.Push(new KeyValuePair<DirNode, int>(c, -1)); }
            while (stack.Count > 0)
            {
                var kv = stack.Pop();
                DirNode n = kv.Key;
                int b;
                if (n.Zone == 2 || n.Need == 2 || n.Need == 5) b = 1;
                else if (n.Need == 4) b = 3;
                else if (n.Need == 6) b = 5;
                else if (n.Need == 3 || n.Need == 7) b = 2;
                else if (n.Need == 1)
                {
                    // Oberster Ordner entscheidet: Programme-Ordner zaehlen als Programme, der Rest als Windows
                    if (kv.Value >= 0) b = kv.Value;
                    else
                    {
                        string l = n.Name.ToLowerInvariant();
                        b = (l.StartsWith("program") ? 2 : 4);
                    }
                }
                else b = 0;
                u[b] += n.Own;
                if (n.Children != null) foreach (DirNode c in n.Children) stack.Push(new KeyValuePair<DirNode, int>(c, n.Need == 1 ? b : -1));
            }
            SpaceUse = u;
        }

        static void MarkNeeded()
        {
            // 1. Bekannte Orte vormerken: installierte Programme, Spiele und PCleaner selbst
            foreach (ProgItem p in Programs) if (GoodInstallPath(p.Path)) Seed(p.Path, (byte)(p.IsGame ? 2 : 3));
            foreach (Game g in Games) Seed(g.Path, 2);
            // Nur den Quelltext-Ordner schuetzen (nicht den Ordner, in dem die .exe zufaellig liegt, z. B. Downloads)
            try { if (App.ExePath == null && App.Dir != null) Seed(App.Dir, 7); } catch { }
            try { if (App.ExePath == null && App.Dir != null && File.Exists(Path.Combine(Path.GetDirectoryName(App.Dir) ?? "", "PCleaner starten.cmd"))) Seed(Path.GetDirectoryName(App.Dir), 7); } catch { }

            string usersDir = Norm(Path.Combine(Path.GetPathRoot(Env("windir")) ?? "C:\\", "Users"));
            DirNode users = Lookup(usersDir);

            // 2. Von oben nach unten durchgehen
            var stack = new Stack<DirNode>();
            foreach (DirNode r in Roots) stack.Push(r);
            while (stack.Count > 0)
            {
                DirNode n = stack.Pop();
                if (n.Children == null) continue;
                foreach (DirNode c in n.Children)
                {
                    if (n.Need != 0) c.Need = n.Need;
                    else if (c.Need == 0) c.Need = DecideNeed(n, c, users);
                    stack.Push(c);
                }
            }
        }

        static byte DecideNeed(DirNode parent, DirNode c, DirNode users)
        {
            if (c.Zone == 2) return 2;
            if (c.Zone == 1) return (byte)(c.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase) ? 4 : 1);
            string name = c.Name;
            if (parent.Parent == null)
            {
                // Ordner direkt auf dem Laufwerk (C:\..., D:\...)
                if (c == users) return 0;
                if (RecoveryTop.Contains(name)) return 6;
                if (c.Dll) return 3;          // eigener Programm- oder Spielordner, z. B. C:\pinokio
                return 0;
            }
            if (users != null && parent == users)
            {
                string l = name.ToLowerInvariant();
                return (byte)(l == "default" || l == "default user" || l == "all users" ? 4 : 0);
            }
            if (users != null && parent.Parent == users)
            {
                // Im Benutzerprofil: nur die bekannten eigenen Ordner zaehlen als "deine Dateien"
                string l = name.ToLowerInvariant();
                if (l == "saved games" || l == "gespeicherte spiele") return 5;
                if (PersonalTop.Contains(name) || l.StartsWith("onedrive")) return 0;
                return 4;                     // .minecraft, curseforge, Zomboid usw. = Daten von Apps & Spielen
            }
            // Spielstaende in "Dokumente"
            string pl = parent.Name.ToLowerInvariant();
            if ((pl == "documents" || pl == "dokumente") && IsSaveFolder(name)) return 5;
            return 0;
        }


        // ---------------------------------------------------------- Live-Stand: nach Loeschen/Deinstallieren sofort aktuell

        public static volatile int DataVersion = 0;   // zaehlt hoch, sobald sich die Daten geaendert haben

        static bool UnderAny(string path, List<string> roots)
        {
            foreach (string r in roots)
                if (path.Equals(r, StringComparison.OrdinalIgnoreCase) ||
                    (path.Length > r.Length && path.StartsWith(r, StringComparison.OrdinalIgnoreCase) && path[r.Length] == '\\')) return true;
            return false;
        }

        // Nach dem Loeschen: alle Listen bereinigen und neu auswerten (muss unter Lock laufen)
        static void AfterChange(List<string> changed)
        {
            Predicate<FileRec> gone = delegate (FileRec f)
            {
                string fp = f.FullPath();
                return UnderAny(fp, changed) && !File.Exists(fp);
            };
            Images.RemoveAll(gone);
            if (DupGroups != null)
            {
                foreach (var g in DupGroups) g.RemoveAll(gone);
                DupGroups.RemoveAll(delegate (List<FileRec> g) { return g.Count < 2; });
            }
            if (SimGroups != null)
            {
                foreach (var g in SimGroups) g.RemoveAll(gone);
                SimGroups.RemoveAll(delegate (List<FileRec> g) { return g.Count < 2; });
            }
            FinishGamesAndPrograms();
            BuildUsage();
            Analyze();
            DataVersion++;
        }

        // Programme und Spiele neu einlesen (z. B. nach einer Deinstallation) – ohne neuen Scan
        public static object RefreshInstalled()
        {
            if (Roots.Count == 0 || State == "scanning" || State == "analyzing") return D("ok", false);
            try
            {
                var usage = LoadUsage();
                var libs = new List<string>();
                var appIds = new StrSet(false);
                var programs = DetectPrograms(usage);
                var games = DetectGames(usage, programs, libs, appIds);
                int removed = 0;
                lock (Lock)
                {
                    var now = new StrSet();
                    foreach (ProgItem p in programs) now.Add(p.Id);
                    foreach (Game g in games) now.Add(g.Id);
                    var changed = new List<string>();
                    foreach (ProgItem p in Programs) if (!now.Contains(p.Id)) { removed++; if (GoodInstallPath(p.Path)) changed.Add(Norm(p.Path)); }
                    foreach (Game g in Games) if (!now.Contains(g.Id)) { removed++; if (g.Path.Length > 3) changed.Add(Norm(g.Path)); }
                    foreach (string c in changed) UpdateTree(c, false);
                    Usage = usage; SteamLibs = libs; SteamAppIds = appIds; Programs = programs; Games = games;
                    if (changed.Count > 0) { AfterChange(changed); }
                    else if (removed > 0) { FinishGamesAndPrograms(); Analyze(); DataVersion++; }
                }
                return D("ok", true, "removed", removed);
            }
            catch (Exception ex) { return D("ok", false, "error", ex.Message); }
        }

        // Zaehlt die Eintraege, an denen man Installationen erkennt – aendert sich die Zahl, wurde etwas (de)installiert
        static int InstallFingerprint()
        {
            int n = 0;
            string[] keys = { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
            foreach (string k in keys)
            {
                try { using (RegistryKey r = Registry.LocalMachine.OpenSubKey(k)) if (r != null) n += r.SubKeyCount; } catch { }
                try { using (RegistryKey r = Registry.CurrentUser.OpenSubKey(k)) if (r != null) n += r.SubKeyCount * 1000; } catch { }
            }
            try { foreach (string lib in SteamLibs) n += Directory.GetFiles(Path.Combine(lib, "steamapps"), "appmanifest_*.acf").Length * 100000; } catch { }
            return n;
        }

        static volatile bool Watching = false;
        // Nach dem Start einer Deinstallation 20 Minuten lang im Hintergrund schauen, ob sie fertig ist
        public static void WatchInstalls()
        {
            if (Watching) return;
            Watching = true;
            var t = new Thread(delegate ()
            {
                try
                {
                    int last = InstallFingerprint();
                    for (int i = 0; i < 240; i++)
                    {
                        Thread.Sleep(5000);
                        int now = InstallFingerprint();
                        if (now != last) { last = now; Thread.Sleep(2000); RefreshInstalled(); }
                    }
                }
                catch { }
                Watching = false;
            });
            t.IsBackground = true; t.Start();
        }

        // Ganz leichter Status fuer die Oberflaeche (alle paar Sekunden)
        public static object Live()
        {
            var drives = new List<object>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    drives.Add(D("name", d.Name, "free", d.AvailableFreeSpace, "total", d.TotalSize));
                }
                catch { }
            }
            long rb = 0; try { rb = Native.RecycleBinSize(); } catch { }
            return D("version", DataVersion, "drives", drives, "recycleBin", rb, "busy", DelState == "running" || State == "scanning" || State == "analyzing");
        }

        // ---------------------------------------------------------- Loeschen (mit Schutz)

        public static string ProtectReason(string path)
        {
            string p;
            try { p = Norm(Path.GetFullPath(path)); } catch { return "Ungültiger Pfad"; }
            if (p.Length <= 3) return "Ein ganzes Laufwerk kann nicht gelöscht werden.";
            string win = Env("windir");
            string sysRoot = Path.GetPathRoot(win);
            string up = Env("USERPROFILE");
            var exact = new List<string> {
                win, Env("ProgramFiles"), Env("ProgramFiles(x86)"), Env("ProgramW6432"), Env("ProgramData"), Path.Combine(sysRoot, "Users"),
                up, Env("APPDATA"), Env("LOCALAPPDATA"), Path.Combine(up, @"AppData\LocalLow"), Path.Combine(up, "AppData"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), DownloadsDir(), Path.Combine(up, "OneDrive")
            };
            foreach (string e in exact)
            {
                if (string.IsNullOrEmpty(e)) continue;
                string ne = Norm(e);
                if (p.Equals(ne, StringComparison.OrdinalIgnoreCase)) return "Wichtiger Systemordner - wird geschützt.";
                if (IsUnderPath(ne, p)) return "Dieser Ordner enthält wichtige Systemordner - wird geschützt.";
            }
            if (Path.GetDirectoryName(p) != null && Norm(Path.GetDirectoryName(p)).Length <= 3 && p.EndsWith(".sys", StringComparison.OrdinalIgnoreCase))
                return "Systemdatei von Windows - wird geschützt.";

            bool allowed = false;
            foreach (string a in AllowedRoots) if (IsUnderPath(p, a)) { allowed = true; break; }
            if (!allowed)
            {
                string[] guarded = { win, Env("ProgramFiles"), Env("ProgramFiles(x86)"), Env("ProgramW6432"), Env("ProgramData"), Path.Combine(sysRoot, "System Volume Information"), Path.Combine(sysRoot, "$Recycle.Bin") };
                foreach (string g in guarded)
                    if (!string.IsNullOrEmpty(g) && IsUnderPath(p, g)) return "Liegt in einem System- oder Programmordner. Programme bitte über \"Programme\" deinstallieren.";
                foreach (Game g in Games)
                    if (IsUnderPath(p, g.Path)) return "Gehört zu einem installierten Spiel. Bitte über \"Spiele\" deinstallieren.";
            }
            return null;
        }

        public static object StartDelete(List<object> items, bool recycle, string label)
        {
            if (DelState == "running") return D("ok", false, "error", "Es wird gerade schon gelöscht.");
            var list = new List<KeyValuePair<string, bool>>();
            var blocked = new List<object>();
            lock (Lock)
            {
                foreach (object o in items)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    object pth, cont;
                    d.TryGetValue("path", out pth); d.TryGetValue("contents", out cont);
                    string p = pth as string;
                    if (string.IsNullOrEmpty(p)) continue;
                    bool contents = cont is bool && (bool)cont;
                    string why = ProtectReason(p);
                    if (why != null) { blocked.Add(D("path", p, "reason", why)); continue; }
                    list.Add(new KeyValuePair<string, bool>(Norm(p), contents));
                }
            }
            if (list.Count == 0) return D("ok", false, "error", "Nichts zum Löschen (geschützt oder nicht gefunden).", "blocked", blocked);
            DelState = "running"; DelDone = 0; DelTotal = list.Count; DelSkipped = 0; DelFreed = 0; DelErrors = new List<string>();
            var t = new Thread(delegate () { DeleteWorker(list, recycle, label); });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return D("ok", true, "blocked", blocked);
        }

        static void DeleteWorker(List<KeyValuePair<string, bool>> list, bool recycle, string label)
        {
            try
            {
                var freeBefore = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (DriveInfo d in DriveInfo.GetDrives()) try { if (d.IsReady) freeBefore[d.Name] = d.TotalFreeSpace; } catch { }
                var record = new List<KeyValuePair<string, long>>();
                long recSum = 0;
                var changedPaths = new List<string>();

                foreach (var it in list)
                {
                    string p = it.Key;
                    DelCurrent = p;
                    var targets = new List<string>();
                    if (it.Value)
                    {
                        try { foreach (string e in Directory.GetFileSystemEntries(p)) targets.Add(e); } catch { }
                    }
                    else if (File.Exists(p) || Directory.Exists(p)) targets.Add(p);
                    foreach (string tg in targets)
                    {
                        long sz = 0;
                        try { lock (Lock) { sz = SizeOf(tg); } } catch { }
                        record.Add(new KeyValuePair<string, long>(tg, sz));
                        recSum += sz;
                    }

                    if (recycle)
                    {
                        for (int i = 0; i < targets.Count; i += 100)
                        {
                            var batch = targets.GetRange(i, Math.Min(100, targets.Count - i));
                            int rc = Native.Recycle(batch);
                            if (rc != 0)
                            {
                                foreach (string b in batch) if (File.Exists(b) || Directory.Exists(b)) DelSkipped++;
                            }
                        }
                    }
                    else
                    {
                        foreach (string tgt in targets) DeleteTree(tgt);
                    }
                    lock (Lock) { UpdateTree(p, it.Value); }
                    changedPaths.Add(p);
                    DelDone++;
                }

                long freed = 0;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try
                    {
                        long b;
                        if (d.IsReady && freeBefore.TryGetValue(d.Name, out b)) freed += Math.Max(0, d.TotalFreeSpace - b);
                    }
                    catch { }
                }
                DelFreed = freed;
                if (string.IsNullOrEmpty(label)) label = record.Count == 1 ? Path.GetFileName(record[0].Key) : record.Count + " Einträge";
                AddHistory(recycle ? "recycle" : "permanent", label, recycle ? recSum : freed, record, recycle);
                lock (Lock) { AfterChange(changedPaths); }
                DelCurrent = "";
                DelState = "done";
            }
            catch (Exception ex) { DelErrors.Add(ex.Message); DelState = "done"; }
        }

        static void DeleteTree(string p)
        {
            try
            {
                if (File.Exists(p))
                {
                    try { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); } catch { DelSkipped++; }
                    return;
                }
                if (!Directory.Exists(p)) return;
                var di = new DirectoryInfo(p);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) { try { di.Delete(false); } catch { DelSkipped++; } return; }
                try { foreach (FileInfo f in di.GetFiles()) { try { f.Attributes = FileAttributes.Normal; f.Delete(); } catch { DelSkipped++; } } } catch { }
                try { foreach (DirectoryInfo d in di.GetDirectories()) DeleteTree(d.FullName); } catch { }
                try { di.Attributes = FileAttributes.Normal; di.Delete(false); } catch { }
            }
            catch { DelSkipped++; }
        }

        // Scan-Baum nach dem Loeschen anpassen, damit die Zahlen stimmen
        static void UpdateTree(string path, bool contents)
        {
            DirNode n = Lookup(path);
            if (n != null)
            {
                bool exists = Directory.Exists(path);
                long newSize = exists ? QuickSize(path) : 0;
                long delta = newSize - n.Size;
                if (!exists && n.Parent != null && n.Parent.Children != null) n.Parent.Children.Remove(n);
                else { n.Children = null; n.Own = newSize; }
                n.Size = newSize;
                Files.RemoveAll(delegate (FileRec f) { return f.Dir.IsUnder(n); });
                DirNode a = n.Parent;
                while (a != null) { a.Size += delta; a = a.Parent; }
                return;
            }
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            DirNode pn = dir == null ? null : Lookup(dir);
            if (pn == null || File.Exists(path)) return;
            long removed = 0;
            Files.RemoveAll(delegate (FileRec f)
            {
                if (f.Dir == pn && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { removed += f.Size; return true; }
                return false;
            });
            if (removed == 0) return;
            pn.Own -= removed;
            DirNode x = pn;
            while (x != null) { x.Size -= removed; x = x.Parent; }
        }

        public static object DeleteStatus()
        {
            return D("state", DelState, "done", DelDone, "total", DelTotal, "freed", DelFreed, "skipped", DelSkipped,
                "current", DelCurrent ?? "", "errors", DelErrors);
        }

        // ---------------------------------------------------------- Deinstallieren & Werkzeuge

        static void ShellOpen(string target, string args)
        {
            var psi = new ProcessStartInfo(target);
            if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
            psi.UseShellExecute = true;
            Process.Start(psi);
        }

        static void RunCommandLine(string cmd)
        {
            cmd = cmd.Trim();
            string exe, args = "";
            if (cmd.StartsWith("\""))
            {
                int q = cmd.IndexOf('"', 1);
                if (q < 0) { exe = cmd.Trim('"'); }
                else { exe = cmd.Substring(1, q - 1); args = cmd.Substring(q + 1).Trim(); }
            }
            else
            {
                int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (i > 0) { exe = cmd.Substring(0, i + 4); args = cmd.Substring(i + 4).Trim(); }
                else { int sp = cmd.IndexOf(' '); exe = sp > 0 ? cmd.Substring(0, sp) : cmd; args = sp > 0 ? cmd.Substring(sp + 1) : ""; }
            }
            ShellOpen(exe, args);
        }

        public static object Uninstall(string kind, string id)
        {
            WatchInstalls();
            try
            {
                lock (Lock)
                {
                    if (kind == "game")
                    {
                        foreach (Game g in Games)
                        {
                            if (g.Id != id) continue;
                            if (g.UKind == "uri") ShellOpen(g.UArg, null);
                            else if (g.UKind == "cmd") RunCommandLine(g.UArg);
                            else if (Directory.Exists(g.Path)) ShellOpen("explorer.exe", "\"" + g.Path + "\"");
                            AddHistory("uninstall", g.Name + " (" + g.Platform + ")", g.Size, new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>(g.Path, g.Size) }, false);
                            return D("ok", true, "hint", g.Hint);
                        }
                    }
                    else
                    {
                        foreach (ProgItem p in Programs)
                        {
                            if (p.Id != id) continue;
                            if (p.Uninstall.Length == 0) return D("ok", false, "error", "Kein Deinstallationsprogramm gefunden.");
                            RunCommandLine(p.Uninstall);
                            AddHistory("uninstall", p.Name, p.Size, new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>(p.Path, p.Size) }, false);
                            return D("ok", true, "hint", "Das Deinstallationsprogramm startet gleich. Folge einfach seinen Schritten.");
                        }
                    }
                }
                return D("ok", false, "error", "Nicht gefunden.");
            }
            catch (Exception ex) { return D("ok", false, "error", ex.Message); }
        }

        public static object Tool(string id)
        {
            try
            {
                if (id == "cleanmgr") { ShellOpen("cleanmgr.exe", null); return D("ok", true, "hint", "Die Datenträgerbereinigung geht auf. Klicke dort auf \"Systemdateien bereinigen\", setze Haken bei \"Windows Update-Bereinigung\" und \"Vorherige Windows-Installation(en)\" und bestätige."); }
                if (id == "storage") { ShellOpen("ms-settings:storagesense", null); return D("ok", true); }
                if (id == "apps") { ShellOpen("ms-settings:appsfeatures", null); return D("ok", true); }
                if (id == "sysprotect")
                {
                    ShellOpen("SystemPropertiesProtection.exe", null);
                    return D("ok", true, "hint", "Das Fenster \"Systemschutz\" geht auf. Laufwerk C: wählen -> \"Konfigurieren\". Dort kannst du alte Wiederherstellungspunkte löschen und einstellen, wie viel Platz sie maximal belegen dürfen (z. B. 5 %).");
                }
                if (id == "hiber")
                {
                    var psi = new ProcessStartInfo("powercfg.exe", "/hibernate off");
                    psi.UseShellExecute = true; psi.Verb = "runas"; psi.WindowStyle = ProcessWindowStyle.Hidden;
                    Process.Start(psi);
                    return D("ok", true, "hint", "Bestätige die Windows-Abfrage mit \"Ja\". Danach ist die Ruhezustand-Datei weg.");
                }
                if (id == "recycle")
                {
                    long before = Native.RecycleBinSize();
                    Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4);
                    lock (Lock) { foreach (JunkItem j in Junk) if (j.Id == "recycle") j.Size = Native.RecycleBinSize(); BuildSuggestions(); }
                    return D("ok", true, "freed", before);
                }
                return D("ok", false, "error", "Unbekannt");
            }
            catch (Exception ex) { return D("ok", false, "error", ex.Message); }
        }

        public static object Reveal(string path)
        {
            try
            {
                if (File.Exists(path)) ShellOpen("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path)) ShellOpen("explorer.exe", "\"" + path + "\"");
                else return D("ok", false, "error", "Gibt es nicht mehr.");
                return D("ok", true);
            }
            catch (Exception ex) { return D("ok", false, "error", ex.Message); }
        }

        // ========================================================== Verlauf & Rueckgaengig

        static readonly object HistLock = new object();

        public static string DataDir()
        {
            string d = Path.Combine(Env("LOCALAPPDATA"), "PCleaner");
            try { Directory.CreateDirectory(d); } catch { }
            return d;
        }

        static List<object> LoadHistory()
        {
            try
            {
                string f = Path.Combine(DataDir(), "verlauf.json");
                if (File.Exists(f))
                {
                    var o = Json.Parse(File.ReadAllText(f, Encoding.UTF8)) as List<object>;
                    if (o != null) return o;
                }
            }
            catch { }
            return new List<object>();
        }

        static void SaveHistory(List<object> h)
        {
            try { File.WriteAllText(Path.Combine(DataDir(), "verlauf.json"), Json.Ser(h), Encoding.UTF8); } catch { }
        }

        public static void AddHistory(string kind, string label, long freed, List<KeyValuePair<string, long>> items, bool restorable)
        {
            lock (HistLock)
            {
                var h = LoadHistory();
                var il = new List<object>();
                for (int i = 0; i < items.Count && i < 2000; i++) il.Add(D("path", items[i].Key, "size", items[i].Value));
                h.Insert(0, D("id", Guid.NewGuid().ToString("N"), "time", Ms(DateTime.UtcNow), "kind", kind, "label", label ?? "",
                    "freed", freed, "count", items.Count, "items", il, "restorable", restorable, "restored", false));
                while (h.Count > 400) h.RemoveAt(h.Count - 1);
                SaveHistory(h);
            }
        }

        public static object HistoryJson()
        {
            lock (HistLock)
            {
                var h = LoadHistory();
                var res = new List<object>();
                foreach (object o in h)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    var copy = new Dictionary<string, object>(d);
                    var items = d.ContainsKey("items") ? d["items"] as List<object> : null;
                    var preview = new List<object>();
                    if (items != null) for (int i = 0; i < items.Count && i < 15; i++) preview.Add(items[i]);
                    copy["items"] = preview;
                    res.Add(copy);
                }
                return res;
            }
        }

        // Papierkorb lesen: welche Datei ($R...) gehoert zu welchem Originalpfad ($I...)
        static Dictionary<string, string[]> RecycleIndex()
        {
            var res = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var times = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            string sid = WindowsIdentity.GetCurrent().User.Value;
            foreach (DriveInfo dr in DriveInfo.GetDrives())
            {
                try
                {
                    if (!dr.IsReady || dr.DriveType != DriveType.Fixed) continue;
                    string bin = Path.Combine(dr.Name, "$Recycle.Bin\\" + sid);
                    if (!Directory.Exists(bin)) continue;
                    foreach (string fI in Directory.GetFiles(bin, "$I*"))
                    {
                        try
                        {
                            byte[] b = File.ReadAllBytes(fI);
                            if (b.Length < 28) continue;
                            long ver = BitConverter.ToInt64(b, 0);
                            long ft = BitConverter.ToInt64(b, 16);
                            string orig;
                            if (ver == 2)
                            {
                                int len = BitConverter.ToInt32(b, 24);
                                orig = Encoding.Unicode.GetString(b, 28, Math.Min(len * 2, b.Length - 28)).TrimEnd('\0');
                            }
                            else orig = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24)).Split('\0')[0];
                            string fR = Path.Combine(bin, "$R" + Path.GetFileName(fI).Substring(2));
                            if (!File.Exists(fR) && !Directory.Exists(fR)) continue;
                            long old;
                            if (times.TryGetValue(orig, out old) && old > ft) continue;
                            times[orig] = ft;
                            res[orig] = new string[] { fI, fR };
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return res;
        }

        public static object Restore(string id)
        {
            Dictionary<string, object> e = null;
            List<object> h;
            lock (HistLock)
            {
                h = LoadHistory();
                foreach (object o in h)
                {
                    var d = o as Dictionary<string, object>;
                    if (d != null && (d["id"] as string) == id) { e = d; break; }
                }
            }
            if (e == null) return D("ok", false, "error", "Eintrag nicht gefunden.");
            var idx = RecycleIndex();
            int ok = 0, missing = 0, exists = 0;
            var items = e["items"] as List<object> ?? new List<object>();
            foreach (object o in items)
            {
                var it = o as Dictionary<string, object>;
                if (it == null) continue;
                string p = it["path"] as string;
                if (string.IsNullOrEmpty(p)) continue;
                string[] rec;
                if (!idx.TryGetValue(p, out rec)) { missing++; continue; }
                if (File.Exists(p) || Directory.Exists(p)) { exists++; continue; }
                try
                {
                    string parent = Path.GetDirectoryName(p);
                    if (parent != null) Directory.CreateDirectory(parent);
                    if (Directory.Exists(rec[1])) Directory.Move(rec[1], p); else File.Move(rec[1], p);
                    try { File.Delete(rec[0]); } catch { }
                    ok++;
                }
                catch { missing++; }
            }
            if (ok > 0)
            {
                lock (HistLock)
                {
                    h = LoadHistory();
                    foreach (object o in h)
                    {
                        var d = o as Dictionary<string, object>;
                        if (d != null && (d["id"] as string) == id) d["restored"] = true;
                    }
                    SaveHistory(h);
                }
            }
            return D("ok", ok > 0, "restored", ok, "missing", missing, "exists", exists,
                "error", ok == 0 ? "Nichts mehr im Papierkorb gefunden (schon geleert?)." : "");
        }

        // ========================================================== Verschieben auf ein anderes Laufwerk

        public static volatile string MoveState = "idle";
        public static long MoveDone, MoveTotal;
        public static volatile string MoveError = "", MoveCurrent = "", MoveDest = "", MoveName = "";

        public static bool IsJunction(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return false;
                return (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0;
            }
            catch { return false; }
        }

        static string CheckMovable(string src, out bool isGame)
        {
            isGame = false;
            src = Norm(src);
            if (src.Length <= 3 || !Directory.Exists(src)) return "Ordner nicht gefunden.";
            if (IsJunction(src)) return "Dieser Ordner wurde schon verschoben.";
            foreach (Game g in Games)
                if (g.Path.Equals(src, StringComparison.OrdinalIgnoreCase))
                {
                    if (g.Platform == "Xbox") return "Xbox-Spiele bitte in der Xbox-App verschieben (Spiel -> Verwalten -> Dateien -> Verschieben).";
                    isGame = true;
                }
            if (!isGame)
            {
                string why = ProtectReason(src);
                if (why != null) return why;
            }
            return null;
        }

        public static object MoveTargets(string src)
        {
            var list = new List<object>();
            long size;
            lock (Lock) { size = SizeOf(src); }
            string root = Norm(src).Length >= 3 ? Norm(src).Substring(0, 3) : "";
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    if (d.Name.Equals(root, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(D("name", d.Name, "label", d.VolumeLabel ?? "", "free", d.AvailableFreeSpace, "total", d.TotalSize,
                        "enough", d.AvailableFreeSpace > size + GB));
                }
                catch { }
            }
            bool isGame;
            string why;
            lock (Lock) { why = CheckMovable(src, out isGame); }
            return D("size", size, "drives", list, "error", why ?? "", "isGame", isGame);
        }

        public static object StartMove(string src, string drive)
        {
            if (MoveState == "running") return D("ok", false, "error", "Es wird gerade schon etwas verschoben.");
            src = Norm(src); drive = Norm(drive);
            bool isGame;
            long size;
            lock (Lock)
            {
                string why = CheckMovable(src, out isGame);
                if (why != null) return D("ok", false, "error", why);
                size = SizeOf(src);
            }
            if (size <= 0) size = QuickSize(src);
            if (drive.Length != 3 || src.StartsWith(drive, StringComparison.OrdinalIgnoreCase)) return D("ok", false, "error", "Bitte ein anderes Laufwerk wählen.");
            try
            {
                var di = new DriveInfo(drive);
                if (di.AvailableFreeSpace < size + GB) return D("ok", false, "error", "Auf " + drive + " ist nicht genug Platz.");
            }
            catch { return D("ok", false, "error", "Laufwerk nicht gefunden."); }
            string baseDir = Path.Combine(drive, "Verschoben (PCleaner)");
            string name = Path.GetFileName(src);
            string dest = Path.Combine(baseDir, name);
            int n = 2;
            while (Directory.Exists(dest) || File.Exists(dest)) dest = Path.Combine(baseDir, name + " (" + (n++) + ")");
            MoveState = "running"; MoveDone = 0; MoveTotal = size; MoveError = ""; MoveDest = dest; MoveName = name; MoveCurrent = "";
            var t = new Thread(delegate () { MoveWorker(src, dest, size); });
            t.IsBackground = true;
            t.Start();
            return D("ok", true, "dest", dest);
        }

        static void MoveWorker(string src, string dest, long size)
        {
            string tmp = src + ".pcaufr-verschieben";
            try
            {
                // 1) Umbenennen klappt nur, wenn nichts davon gerade benutzt wird
                try { Directory.Move(src, tmp); }
                catch
                {
                    MoveError = "Der Ordner wird gerade benutzt. Bitte das Spiel/Programm und seinen Launcher (Steam, Epic ...) komplett schließen und nochmal versuchen.";
                    MoveState = "error"; return;
                }
                // 2) Kopieren
                try { CopyDir(tmp, dest); }
                catch (Exception ex)
                {
                    try { DeleteTree(dest); } catch { }
                    try { Directory.Move(tmp, src); } catch { }
                    MoveError = "Kopieren hat nicht geklappt (" + ex.Message + "). Es wurde nichts verändert.";
                    MoveState = "error"; return;
                }
                // 3) Verknuepfung am alten Ort anlegen, damit Launcher & Spiel alles wiederfinden
                if (!MakeJunction(src, dest))
                {
                    try { Directory.Move(tmp, src); } catch { }
                    try { DeleteTree(dest); } catch { }
                    MoveError = "Die Verknüpfung am alten Ort konnte nicht erstellt werden. Es wurde nichts verändert.";
                    MoveState = "error"; return;
                }
                // 4) Alte Kopie entfernen
                MoveCurrent = "Alte Dateien werden entfernt ...";
                DeleteTree(tmp);
                lock (Lock)
                {
                    DetachNode(src);
                    foreach (Game g in Games) if (g.Path.Equals(src, StringComparison.OrdinalIgnoreCase)) g.Moved = true;
                    Analyze();
                }
                AddHistory("move", Path.GetFileName(src) + " → " + dest.Substring(0, 2), size,
                    new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>(src + "  →  " + dest, size) }, false);
                MoveState = "done";
            }
            catch (Exception ex)
            {
                MoveError = ex.Message;
                MoveState = "error";
            }
        }

        static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            var di = new DirectoryInfo(src);
            var buf = new byte[4 << 20];
            foreach (FileInfo f in di.GetFiles())
            {
                MoveCurrent = f.FullName;
                string target = Path.Combine(dst, f.Name);
                using (var fin = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                using (var fout = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    int r;
                    while ((r = fin.Read(buf, 0, buf.Length)) > 0) { fout.Write(buf, 0, r); MoveDone += r; }
                }
                File.SetLastWriteTimeUtc(target, f.LastWriteTimeUtc);
                File.SetCreationTimeUtc(target, f.CreationTimeUtc);
                FileAttributes a = f.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive);
                if (a != 0) File.SetAttributes(target, a);
            }
            foreach (DirectoryInfo d in di.GetDirectories())
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Ordner enthält eine Verknüpfung: " + d.Name);
                CopyDir(d.FullName, Path.Combine(dst, d.Name));
            }
        }

        static bool MakeJunction(string link, string target)
        {
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit(20000);
                    return p.ExitCode == 0 && Directory.Exists(link);
                }
            }
            catch { return false; }
        }

        static void DetachNode(string path)
        {
            DirNode n = Lookup(path);
            if (n == null || n.Parent == null) return;
            long delta = n.Size;
            if (n.Parent.Children != null) n.Parent.Children.Remove(n);
            Files.RemoveAll(delegate (FileRec f) { return f.Dir.IsUnder(n); });
            Images.RemoveAll(delegate (FileRec f) { return f.Dir.IsUnder(n); });
            DirNode a = n.Parent;
            while (a != null) { a.Size -= delta; a = a.Parent; }
        }

        public static object MoveStatus()
        {
            return D("state", MoveState, "done", MoveDone, "total", MoveTotal, "error", MoveError ?? "", "current", MoveCurrent ?? "",
                "dest", MoveDest ?? "", "name", MoveName ?? "");
        }

        // ========================================================== Autostart

        static readonly string[] StartOff = { "steam", "epic", "eadesktop", "ea app", "origin", "ubisoft", "uplay", "battle.net", "riot", "discord", "spotify",
            "teams", "skype", "zoom", "opera", "brave", "edge", "chrome", "adobe", "ccleaner", "utorrent", "qbittorrent", "whatsapp", "telegram",
            "gog galaxy", "rockstar", "overwolf", "medal", "itunes", "icloud", "dropbox", "google drive", "wallpaper engine", "msi afterburner", "nzxt", "razer", "logitech g hub", "corsair" };
        static readonly string[] StartKeep = { "securityhealth", "windows security", "defender", "realtek", "rtkaud", "nvidia", "amd", "radeon", "intel", "igfx",
            "synaptics", "elan", "onedrive", "audio", "bluetooth", "touchpad", "pcleaner" };

        class StartSrc { public RegistryHive Hive; public RegistryView View; public string Key; public string Approved; public bool Folder; public string Dir; public string Scope; }

        static List<StartSrc> StartSources()
        {
            const string ap = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
            var l = new List<StartSrc>();
            var s1 = new StartSrc(); s1.Hive = RegistryHive.CurrentUser; s1.View = RegistryView.Default; s1.Key = @"Software\Microsoft\Windows\CurrentVersion\Run"; s1.Approved = ap + "Run"; s1.Scope = "Nur du"; l.Add(s1);
            var s2 = new StartSrc(); s2.Hive = RegistryHive.LocalMachine; s2.View = RegistryView.Registry64; s2.Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; s2.Approved = ap + "Run"; s2.Scope = "Alle Benutzer"; l.Add(s2);
            var s3 = new StartSrc(); s3.Hive = RegistryHive.LocalMachine; s3.View = RegistryView.Registry32; s3.Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; s3.Approved = ap + "Run32"; s3.Scope = "Alle Benutzer"; l.Add(s3);
            var s4 = new StartSrc(); s4.Hive = RegistryHive.CurrentUser; s4.Folder = true; s4.Dir = Environment.GetFolderPath(Environment.SpecialFolder.Startup); s4.Approved = ap + "StartupFolder"; s4.Scope = "Nur du"; l.Add(s4);
            var s5 = new StartSrc(); s5.Hive = RegistryHive.LocalMachine; s5.Folder = true; s5.Dir = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup); s5.Approved = ap + "StartupFolder"; s5.Scope = "Alle Benutzer"; l.Add(s5);
            return l;
        }

        static string ExeFromCommand(string cmd)
        {
            cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
            if (cmd.StartsWith("\"")) { int q = cmd.IndexOf('"', 1); return q > 1 ? cmd.Substring(1, q - 1) : cmd.Trim('"'); }
            int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return i > 0 ? cmd.Substring(0, i + 4) : cmd;
        }

        public static object Autostart()
        {
            var res = new List<object>();
            bool admin = IsAdmin();
            int n = 0;
            foreach (StartSrc s in StartSources())
            {
                try
                {
                    var entries = new List<string[]>(); // name, befehl
                    if (s.Folder)
                    {
                        if (string.IsNullOrEmpty(s.Dir) || !Directory.Exists(s.Dir)) continue;
                        foreach (string f in Directory.GetFiles(s.Dir))
                        {
                            string fn = Path.GetFileName(f);
                            if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                            entries.Add(new string[] { fn, f });
                        }
                    }
                    else
                    {
                        using (RegistryKey b = RegistryKey.OpenBaseKey(s.Hive, s.View))
                        using (RegistryKey k = b.OpenSubKey(s.Key))
                        {
                            if (k == null) continue;
                            foreach (string vn in k.GetValueNames())
                            {
                                if (vn.Length == 0) continue;
                                entries.Add(new string[] { vn, Convert.ToString(k.GetValue(vn)) });
                            }
                        }
                    }
                    foreach (string[] en in entries)
                    {
                        bool enabled = true;
                        try
                        {
                            using (RegistryKey b = RegistryKey.OpenBaseKey(s.Hive, RegistryView.Default))
                            using (RegistryKey k = b.OpenSubKey(s.Approved))
                            {
                                if (k != null)
                                {
                                    var data = k.GetValue(en[0]) as byte[];
                                    if (data != null && data.Length > 0 && (data[0] & 1) == 1) enabled = false;
                                }
                            }
                        }
                        catch { }
                        string exe = s.Folder ? en[1] : ExeFromCommand(en[1]);
                        string company = "";
                        try { if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe)) company = FileVersionInfo.GetVersionInfo(exe).CompanyName ?? ""; } catch { }
                        string low = (en[0] + " " + exe + " " + company).ToLowerInvariant();
                        string advice = "";
                        foreach (string w in StartKeep) if (low.Contains(w)) { advice = "keep"; break; }
                        if (advice == "") foreach (string w in StartOff) if (low.Contains(w)) { advice = "off"; break; }
                        string display = s.Folder ? Path.GetFileNameWithoutExtension(en[0]) : en[0];
                        string id = "a" + (n++);
                        res.Add(D("id", id, "name", display, "rawName", en[0], "command", en[1], "company", company, "scope", s.Scope,
                            "source", s.Folder ? "Autostart-Ordner" : "Registry", "enabled", enabled, "advice", advice,
                            "needsAdmin", s.Hive == RegistryHive.LocalMachine && !admin,
                            "hive", s.Hive == RegistryHive.LocalMachine ? "M" : "U", "approved", s.Approved));
                    }
                }
                catch { }
            }
            return res;
        }

        public static object SetAutostart(string hive, string approved, string name, bool enable)
        {
            try
            {
                if (!approved.StartsWith(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\", StringComparison.OrdinalIgnoreCase))
                    return D("ok", false, "error", "Ungültig.");
                RegistryKey root = hive == "M" ? Registry.LocalMachine : Registry.CurrentUser;
                using (RegistryKey k = root.CreateSubKey(approved))
                {
                    var data = new byte[12];
                    data[0] = (byte)(enable ? 2 : 3);
                    if (!enable) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
                    k.SetValue(name, data, RegistryValueKind.Binary);
                }
                return D("ok", true);
            }
            catch (UnauthorizedAccessException) { return D("ok", false, "error", "Dafür braucht die App Admin-Rechte („als Admin starten“)."); }
            catch (Exception ex) { return D("ok", false, "error", ex.Message); }
        }

        // ========================================================== Aehnliche Bilder

        public static volatile string SimState = "idle";
        public static int SimDone, SimTotal;
        public static volatile bool SimCancel;
        public static List<List<FileRec>> SimGroups;
        static Func<string, long> HashFn;
        static Func<string, int, byte[]> ThumbFn;
        static StrSet ThumbAllowed = new StrSet();

        public static bool ImageToolsReady()
        {
            if (HashFn != null) return true;
            try
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = null;
                    try { t = asm.GetType("PCleaner.ImageTools"); } catch { }
                    if (t == null) continue;
                    MethodInfo m1 = t.GetMethod("DHash"), m2 = t.GetMethod("Thumb");
                    if (m1 == null || m2 == null) continue;
                    ThumbFn = (Func<string, int, byte[]>)Delegate.CreateDelegate(typeof(Func<string, int, byte[]>), m2);
                    HashFn = (Func<string, long>)Delegate.CreateDelegate(typeof(Func<string, long>), m1);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static void StartSimilar()
        {
            if (SimState == "running" || Roots.Count == 0 || !ImageToolsReady()) return;
            SimCancel = false; SimState = "running"; SimDone = 0; SimTotal = 0;
            var t = new Thread(SimWorker);
            t.IsBackground = true;
            t.Start();
        }

        static int Pop(ulong x)
        {
            x -= (x >> 1) & 0x5555555555555555UL;
            x = (x & 0x3333333333333333UL) + ((x >> 2) & 0x3333333333333333UL);
            x = (x + (x >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((x * 0x0101010101010101UL) >> 56);
        }

        static int Find(int[] p, int i) { while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; } return i; }

        static void SimWorker()
        {
            try
            {
                List<FileRec> imgs;
                lock (Lock) { imgs = new List<FileRec>(Images); }
                imgs.Sort(delegate (FileRec a, FileRec b) { return b.Size.CompareTo(a.Size); });
                if (imgs.Count > 30000) imgs.RemoveRange(30000, imgs.Count - 30000);
                SimTotal = imgs.Count;

                // Zwischenspeicher: schon berechnete Bilder nicht nochmal lesen
                var cache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                string cf = Path.Combine(DataDir(), "bildhash.txt");
                try
                {
                    if (File.Exists(cf))
                        foreach (string line in File.ReadAllLines(cf, Encoding.UTF8))
                        {
                            string[] pp = line.Split('\t');
                            long hv;
                            if (pp.Length == 2 && long.TryParse(pp[0], out hv)) cache[pp[1]] = hv;
                        }
                }
                catch { }

                var hashes = new List<ulong>();
                var recs = new List<FileRec>();
                var newCache = new List<string>();
                foreach (FileRec f in imgs)
                {
                    if (SimCancel) { SimState = "idle"; return; }
                    string path = f.FullPath();
                    string key = f.Size + "|" + f.Write.Ticks + "|" + path;
                    long h;
                    if (!cache.TryGetValue(key, out h))
                    {
                        try { h = HashFn(path); } catch { h = 0; }
                    }
                    newCache.Add(h + "\t" + key);
                    SimDone++;
                    if (h == 0 || h == -1) continue; // einfarbig oder nicht lesbar
                    hashes.Add((ulong)h);
                    recs.Add(f);
                }
                try { File.WriteAllLines(cf, newCache.ToArray(), Encoding.UTF8); } catch { }

                int n = hashes.Count;
                var parent = new int[n];
                for (int i = 0; i < n; i++) parent[i] = i;
                for (int i = 0; i < n; i++)
                {
                    if (SimCancel) { SimState = "idle"; return; }
                    ulong hi = hashes[i];
                    for (int j = i + 1; j < n; j++)
                        if (Pop(hi ^ hashes[j]) <= 6)
                        {
                            int a = Find(parent, i), b = Find(parent, j);
                            if (a != b) parent[b] = a;
                        }
                }
                var groups = new Dictionary<int, List<FileRec>>();
                for (int i = 0; i < n; i++)
                {
                    int r = Find(parent, i);
                    List<FileRec> l;
                    if (!groups.TryGetValue(r, out l)) { l = new List<FileRec>(); groups[r] = l; }
                    l.Add(recs[i]);
                }
                var result = new List<List<FileRec>>();
                foreach (var kv in groups)
                    if (kv.Value.Count > 1 && kv.Value.Count <= 40)
                    {
                        kv.Value.Sort(delegate (FileRec a, FileRec b) { return b.Size.CompareTo(a.Size); });
                        result.Add(kv.Value);
                    }
                result.Sort(delegate (List<FileRec> a, List<FileRec> b)
                {
                    long sa = 0, sb = 0;
                    for (int i = 1; i < a.Count; i++) sa += a[i].Size;
                    for (int i = 1; i < b.Count; i++) sb += b[i].Size;
                    return sb.CompareTo(sa);
                });
                lock (Lock) { SimGroups = result; }
                SimState = "done";
            }
            catch (Exception ex) { Error = ex.Message; SimState = "error"; }
        }

        public static object SimilarJson()
        {
            lock (Lock)
            {
                var groups = new List<object>();
                long saving = 0;
                if (SimGroups != null)
                {
                    for (int g = 0; g < SimGroups.Count; g++)
                    {
                        var grp = SimGroups[g];
                        for (int i = 1; i < grp.Count; i++) saving += grp[i].Size;
                        if (g >= 300) continue;
                        var fl = new List<object>();
                        foreach (FileRec f in grp) { ThumbAllowed.Add(f.FullPath()); fl.Add(FileJson(f)); }
                        groups.Add(D("files", fl));
                    }
                }
                return D("state", SimState, "done", SimDone, "total", SimTotal, "groups", groups, "saving", saving,
                    "count", SimGroups == null ? 0 : SimGroups.Count, "available", ImageToolsReady(), "images", Images.Count);
            }
        }

        public static byte[] Thumb(string path)
        {
            if (!ThumbAllowed.Contains(path) || !ImageToolsReady()) return null;
            try { return ThumbFn(path, 220); } catch { return null; }
        }

        // ========================================================== Automatisch aufraeumen

        static readonly string[] AutoCats = { "temp", "browser", "apps", "shader", "crash", "steamdl", "driver" };

        public static Dictionary<string, object> LoadSettings()
        {
            Dictionary<string, object> s = null;
            try
            {
                string f = Path.Combine(DataDir(), "einstellungen.json");
                if (File.Exists(f)) s = Json.Parse(File.ReadAllText(f, Encoding.UTF8)) as Dictionary<string, object>;
            }
            catch { }
            if (s == null) s = new Dictionary<string, object>();
            // Standardwerte: nichts passiert von alleine
            Def(s, "autoEnabled", false);
            Def(s, "autoMode", "remind");          // remind = nur erinnern, clean = selbst aufraeumen
            Def(s, "autoDays", 7.0);
            Def(s, "autoCats", new List<object> { "temp", "browser", "apps", "shader", "crash", "steamdl" });
            Def(s, "lastRun", 0.0);
            Def(s, "deleteMode", "ask");           // ask | recycle | permanent
            Def(s, "gameDays", 90.0);              // Spiel gilt als "lange nicht gespielt" ab ...
            Def(s, "gameMinGB", 3.0);
            Def(s, "oldMonths", 12.0);             // Datei gilt als "lange nicht benutzt" ab ...
            Def(s, "oldMinMB", 500.0);
            Def(s, "dlDays", 30.0);                // alte Installer im Download-Ordner ab ...
            Def(s, "sugGroups", new List<object> { "Müll", "Reste", "Spiele", "Programme", "Downloads", "Dateien" });
            if (!s.ContainsKey("sugV2"))
            {
                // Neu in Version 2: "Programme" als Vorschlag – bei alten Einstellungen einmal dazunehmen
                var gl0 = s["sugGroups"] as List<object>;
                if (gl0 != null && !gl0.Contains("Programme")) gl0.Add("Programme");
                s["sugV2"] = true;
            }
            Def(s, "scanDrives", new List<object>());  // leer = alle
            Def(s, "theme", "light");               // dark | light | system
            Def(s, "accent", "wine");
            Def(s, "backdrop", "scene");           // scene = warmer Raum | wallpaper = dein Windows-Hintergrund | plain = nur Farbe              // wine | green | blue | violet | orange
            Def(s, "style", "glass");              // glass | flat
            Def(s, "motion", "on");                // on | off (Animationen)
            Def(s, "lang", "");                    // de | en | ru | es | fr ("" = noch nicht gewaehlt)
            Def(s, "warnFull", false);             // Warnung, wenn eine Festplatte fast voll ist
            Def(s, "warnPercent", 90.0);
            Def(s, "lastWarn", 0.0);
            return s;
        }

        static void Def(Dictionary<string, object> s, string k, object v) { if (!s.ContainsKey(k) || s[k] == null) s[k] = v; }

        static double SetNum(Dictionary<string, object> s, string k, double def)
        {
            object v;
            if (s.TryGetValue(k, out v) && v is double) return (double)v;
            return def;
        }

        static void SaveSettings(Dictionary<string, object> s)
        {
            try { File.WriteAllText(Path.Combine(DataDir(), "einstellungen.json"), Json.Ser(s), Encoding.UTF8); } catch { }
        }

        public static object SettingsJson()
        {
            var s = LoadSettings();
            s["autoAvailable"] = AutoCats;
            return s;
        }

        // Uebernimmt die Einstellungen aus der Oberflaeche (nur bekannte Schluessel, mit Grenzen)
        public static object SetSettings(Dictionary<string, object> body, string appDir)
        {
            try
            {
                var s = LoadSettings();
                object v;
                if (body.TryGetValue("autoEnabled", out v) && v is bool) s["autoEnabled"] = v;
                if (body.TryGetValue("autoMode", out v) && (v as string == "remind" || v as string == "clean")) s["autoMode"] = v;
                if (body.TryGetValue("lang", out v) && v is string && Array.IndexOf(new string[] { "de", "en", "ru", "es", "fr" }, (string)v) >= 0) s["lang"] = v;
                if (body.TryGetValue("accent", out v) && v is string && Array.IndexOf(new string[] { "wine", "green", "blue", "violet", "orange" }, (string)v) >= 0) s["accent"] = v;
                if (body.TryGetValue("motion", out v) && (v as string == "on" || v as string == "off")) s["motion"] = v;
                if (body.TryGetValue("backdrop", out v) && (v as string == "scene" || v as string == "wallpaper" || v as string == "plain")) s["backdrop"] = v;
                if (body.TryGetValue("style", out v) && (v as string == "glass" || v as string == "flat")) s["style"] = v;
                if (body.TryGetValue("theme", out v) && (v as string == "dark" || v as string == "light" || v as string == "system")) s["theme"] = v;
                if (body.TryGetValue("warnFull", out v) && v is bool) s["warnFull"] = v;
                if (body.TryGetValue("warnPercent", out v) && v is double) s["warnPercent"] = Math.Max(50, Math.Min(99, (double)v));
                if (body.TryGetValue("deleteMode", out v) && (v as string == "ask" || v as string == "recycle" || v as string == "permanent")) s["deleteMode"] = v;
                string[] nums = { "autoDays", "gameDays", "gameMinGB", "oldMonths", "oldMinMB", "dlDays" };
                double[] min = { 1, 7, 0.1, 1, 10, 1 }, max = { 90, 3650, 500, 120, 100000, 3650 };
                for (int i = 0; i < nums.Length; i++)
                    if (body.TryGetValue(nums[i], out v) && v is double) s[nums[i]] = Math.Max(min[i], Math.Min(max[i], (double)v));
                if (body.TryGetValue("autoCats", out v) && v is List<object>)
                {
                    var cl = new List<object>();
                    foreach (object c in (List<object>)v) if (c is string && Array.IndexOf(AutoCats, (string)c) >= 0) cl.Add(c);
                    s["autoCats"] = cl;
                }
                if (body.TryGetValue("sugGroups", out v) && v is List<object>)
                {
                    var gl = new List<object>();
                    foreach (object c in (List<object>)v) if (c is string) gl.Add(c);
                    s["sugGroups"] = gl;
                }
                if (body.TryGetValue("scanDrives", out v) && v is List<object>)
                {
                    var dl = new List<object>();
                    foreach (object c in (List<object>)v) if (c is string && ((string)c).Length <= 3) dl.Add(c);
                    s["scanDrives"] = dl;
                }
                SaveSettings(s);
                bool en = (bool)s["autoEnabled"] || (s["warnFull"] is bool && (bool)s["warnFull"]);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (en)
                    {
                        if (App.ExePath != null) k.SetValue("PCleaner Automatik", "\"" + App.ExePath + "\" --autoclean");
                        else
                        {
                            string script = Path.Combine(appDir, "start.ps1");
                            k.SetValue("PCleaner Automatik", "powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + script + "\" -AutoClean");
                        }
                    }
                    else if (k.GetValue("PCleaner Automatik") != null) k.DeleteValue("PCleaner Automatik");
                }
                lock (Lock) { if (Roots.Count > 0) BuildSuggestions(); }
                return D("ok", true);
            }
            catch (Exception ex) { return D("ok", false, "error", ex.Message); }
        }

        // Ist es wieder Zeit? (fuer Erinnern und Aufraeumen)
        public static string AutoDue()
        {
            var s = LoadSettings();
            if (!(s["autoEnabled"] is bool) || !(bool)s["autoEnabled"]) return "";
            double last = SetNum(s, "lastRun", 0), days = SetNum(s, "autoDays", 7);
            if (last > 0 && (Ms(DateTime.UtcNow) - last) < days * 86400000.0) return "";
            return s["autoMode"] as string ?? "remind";
        }

        public static void MarkAutoRun()
        {
            var s = LoadSettings();
            s["lastRun"] = (double)Ms(DateTime.UtcNow);
            SaveSettings(s);
        }

        // Raeumt nur die Bereiche auf, die du in den Einstellungen angehakt hast
        public static void AutoClean()
        {
            var s = LoadSettings();
            var cats = new StrSet();
            var cl = s["autoCats"] as List<object>;
            if (cl != null) foreach (object c in cl) if (c is string) cats.Add((string)c);

            var libs = new List<string>();
            try { DetectGames(new List<KeyValuePair<string, DateTime>>(), new List<ProgItem>(), libs, new StrSet(false)); } catch { }
            List<JunkItem> junk;
            lock (Lock) { SteamLibs = libs; junk = BuildJunk(); }

            var freeBefore = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (DriveInfo d in DriveInfo.GetDrives()) try { if (d.IsReady) freeBefore[d.Name] = d.TotalFreeSpace; } catch { }
            var record = new List<KeyValuePair<string, long>>();
            foreach (JunkItem j in junk)
            {
                if (!cats.Contains(j.Id) || j.Tool.Length > 0) continue;
                foreach (JunkPath p in j.Paths)
                {
                    record.Add(new KeyValuePair<string, long>(p.Path, p.Size));
                    if (p.Contents)
                    {
                        try { foreach (string e in Directory.GetFileSystemEntries(p.Path)) DeleteTree(e); } catch { }
                    }
                    else DeleteTree(p.Path);
                }
            }
            long freed = 0;
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try { long b; if (d.IsReady && freeBefore.TryGetValue(d.Name, out b)) freed += Math.Max(0, d.TotalFreeSpace - b); } catch { }
            }
            if (record.Count > 0) AddHistory("auto", "Automatisch aufgeräumt", freed, record, false);
            MarkAutoRun();
        }


        // ========================================================== Warnung bei voller Festplatte

        public static string FullWarning()
        {
            var s = LoadSettings();
            if (!(s["warnFull"] is bool) || !(bool)s["warnFull"]) return "";
            double pct = SetNum(s, "warnPercent", 90), last = SetNum(s, "lastWarn", 0);
            if (Ms(DateTime.UtcNow) - last < 86400000.0) return "";
            var sb = new StringBuilder();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                    double used = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize;
                    if (used >= pct)
                        sb.AppendLine(string.Format(Pick("{0} ist zu {1} % voll (nur noch {2} GB frei).", "{0} is {1}% full (only {2} GB free).",
                            "{0} заполнен на {1}% (свободно всего {2} ГБ).", "{0} está lleno al {1} % (solo quedan {2} GB libres).", "{0} est plein à {1} % (plus que {2} Go libres)."),
                            d.Name.Substring(0, 2), (int)used, d.TotalFreeSpace / GB));
                }
                catch { }
            }
            if (sb.Length == 0) return "";
            s["lastWarn"] = (double)Ms(DateTime.UtcNow);
            SaveSettings(s);
            return sb.ToString();
        }

        // ========================================================== Texte fuer Hinweisfenster (in der gewaehlten Sprache)

        static string Pick(string de, string en, string ru, string es, string fr)
        {
            string l = "de";
            try { l = LoadSettings()["lang"] as string ?? "de"; } catch { }
            if (l == "en") return en;
            if (l == "ru") return ru;
            if (l == "es") return es;
            if (l == "fr") return fr;
            return de;
        }

        public static string Msg(string id)
        {
            if (id == "remind") return Pick("Es ist wieder Zeit, deinen PC aufzuräumen.\n\nMöchtest du PCleaner jetzt öffnen?",
                "It's time to clean up your PC again.\n\nDo you want to open PCleaner now?",
                "Пора снова навести порядок на компьютере.\n\nОткрыть PCleaner сейчас?",
                "Es hora de volver a limpiar tu PC.\n\n¿Quieres abrir PCleaner ahora?",
                "Il est temps de refaire le ménage sur ton PC.\n\nVeux-tu ouvrir PCleaner maintenant ?");
            if (id == "warnHead") return Pick("Achtung, deine Festplatte wird voll:", "Heads up, your drive is getting full:",
                "Внимание, диск почти заполнен:", "Atención, tu disco se está llenando:", "Attention, ton disque est presque plein :");
            if (id == "warnAsk") return Pick("Möchtest du PCleaner jetzt öffnen?", "Do you want to open PCleaner now?",
                "Открыть PCleaner сейчас?", "¿Quieres abrir PCleaner ahora?", "Veux-tu ouvrir PCleaner maintenant ?");
            return "";
        }

        // ========================================================== Festplatten-Check

        public static volatile string DiskState = "idle";
        static object DiskResult;

        const string DiskScript = @"
$ErrorActionPreference = 'SilentlyContinue'
$d = foreach ($p in Get-PhysicalDisk) {
  $r = $p | Get-StorageReliabilityCounter
  [pscustomobject]@{ name = [string]$p.FriendlyName; media = [string]$p.MediaType; bus = [string]$p.BusType; health = [string]$p.HealthStatus;
    status = [string]($p.OperationalStatus -join ', '); size = [int64]$p.Size; temp = $r.Temperature; tempMax = $r.TemperatureMax;
    wear = $r.Wear; hours = $r.PowerOnHours; readErr = $r.ReadErrorsTotal; writeErr = $r.WriteErrorsTotal }
}
$used = 0; $max = 0
foreach ($x in @(Get-CimInstance Win32_ShadowStorage)) { $used += [int64]$x.UsedSpace; $max += [int64]$x.MaxSpace }
$c = @(Get-CimInstance Win32_ShadowCopy).Count
@{ disks = @($d); shadowUsed = $used; shadowMax = $max; copies = $c } | ConvertTo-Json -Depth 4 -Compress
";

        public static void StartDisks()
        {
            if (DiskState == "running") return;
            DiskState = "running";
            var t = new Thread(delegate ()
            {
                try
                {
                    string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(DiskScript));
                    var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc);
                    psi.UseShellExecute = false; psi.CreateNoWindow = true;
                    psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                    psi.StandardOutputEncoding = Encoding.UTF8;
                    string output;
                    using (var p = Process.Start(psi))
                    {
                        output = p.StandardOutput.ReadToEnd();
                        p.WaitForExit(60000);
                    }
                    int i = output.IndexOf('{');
                    object o = i >= 0 ? Json.Parse(output.Substring(i)) : null;
                    var d = o as Dictionary<string, object> ?? new Dictionary<string, object>();
                    d["admin"] = IsAdmin();
                    DiskResult = d;
                    DiskState = "done";
                }
                catch (Exception ex)
                {
                    DiskResult = D("error", ex.Message, "admin", IsAdmin());
                    DiskState = "done";
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public static object DisksJson()
        {
            return D("state", DiskState, "result", DiskResult);
        }

        public static bool Busy()
        {
            return State == "scanning" || State == "analyzing" || DupState == "running" || DelState == "running" || MoveState == "running" || SimState == "running";
        }
    }

    // ------------------------------------------------------------------ Lokaler Webserver

    public static class App
    {
        public static string Dir;
        public static string ExePath;   // gesetzt, wenn PCleaner als .exe laeuft
        static string Token;
        static int Port;

        // Oberflaeche: neben der App als Datei (Entwicklung) oder in die .exe eingebaut
        static string LoadHtml()
        {
            string f = Dir == null ? null : Path.Combine(Dir, "index.html");
            if (f != null && File.Exists(f)) return File.ReadAllText(f, Encoding.UTF8);
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            using (Stream st = asm.GetManifestResourceStream("index.html"))
            {
                if (st == null) return "<h1>index.html fehlt</h1>";
                using (var rd = new StreamReader(st, Encoding.UTF8)) return rd.ReadToEnd();
            }
        }

        static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
        }

        public static bool WaitForPort(int port, int seconds)
        {
            for (int i = 0; i < seconds * 2; i++)
            {
                try { using (var c = new System.Net.Sockets.TcpClient()) { c.Connect("127.0.0.1", port); return true; } }
                catch { Thread.Sleep(500); }
            }
            return false;
        }

        // Startet PCleaner mit Admin-Rechten neu (nur in der .exe). Das Fenster wechselt danach auf die neue Adresse.
        static object Elevate()
        {
            if (ExePath == null) return Engine.D("ok", false, "error", "Bitte \"PCleaner als Admin starten\" benutzen.");
            if (Engine.IsAdmin()) return Engine.D("ok", false, "error", "Läuft schon mit Admin-Rechten.");
            int port = FreePort();
            string tok = Guid.NewGuid().ToString("N");
            try
            {
                var psi = new ProcessStartInfo(ExePath, "--server --port " + port + " --token " + tok);
                psi.UseShellExecute = true; psi.Verb = "runas";
                Process.Start(psi);
            }
            catch { return Engine.D("ok", false, "error", "Abgebrochen."); }
            if (!WaitForPort(port, 60)) return Engine.D("ok", false, "error", "Die Admin-Version ist nicht gestartet.");
            var t = new Thread(delegate () { Thread.Sleep(4000); try { Listener.Stop(); } catch { } });
            t.IsBackground = true; t.Start();
            return Engine.D("ok", true, "url", "http://localhost:" + port + "/");
        }
        static HttpListener Listener;
        static DateTime LastPing = DateTime.UtcNow;

        public static void Run(string dir, int port, string token, bool openBrowser)
        {
            Dir = dir; Port = port; Token = token;
            Listener = new HttpListener();
            Listener.Prefixes.Add("http://localhost:" + port + "/");
            Listener.Start();
            string url = "http://localhost:" + port + "/";
            Console.WriteLine("PCleaner laeuft auf " + url);
            Console.WriteLine("Dieses Fenster bitte offen lassen. Zum Beenden in der App auf \"Beenden\" klicken.");

            var wd = new Thread(Watchdog);
            wd.IsBackground = true;
            wd.Start();

            if (openBrowser) OpenBrowser(url);

            while (Listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = Listener.GetContext(); } catch { break; }
                try { Handle(ctx); }
                catch (Exception ex)
                {
                    try { Send(ctx, 500, Json.Ser(Engine.D("ok", false, "error", ex.Message)), "application/json"); } catch { }
                }
            }
        }

        public static void OpenBrowser(string url)
        {
            try
            {
                var psi = new ProcessStartInfo("msedge", "--app=" + url + " --window-size=1400,900");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch
            {
                try { var p2 = new ProcessStartInfo(url); p2.UseShellExecute = true; Process.Start(p2); } catch { }
            }
        }

        static void Watchdog()
        {
            while (true)
            {
                Thread.Sleep(10000);
                if ((DateTime.UtcNow - LastPing).TotalMinutes > 5 && !Engine.Busy())
                {
                    try { Listener.Stop(); } catch { }
                    return;
                }
            }
        }

        static void Send(HttpListenerContext ctx, int code, string body, string type)
        {
            byte[] b = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = code;
            ctx.Response.ContentType = type + "; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = b.Length;
            ctx.Response.OutputStream.Write(b, 0, b.Length);
            ctx.Response.OutputStream.Close();
        }

        static void Ok(HttpListenerContext ctx, object o) { Send(ctx, 200, Json.Ser(o), "application/json"); }

        static void Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            string host = req.Headers["Host"] ?? "";
            if (host != "localhost:" + Port && host != "127.0.0.1:" + Port) { Send(ctx, 403, "Nicht erlaubt", "text/plain"); return; }
            string path = req.Url.AbsolutePath;

            if (path == "/" || path == "/index.html")
            {
                string html = LoadHtml().Replace("__TOKEN__", Token);
                Send(ctx, 200, html, "text/html");
                return;
            }
            if (!path.StartsWith("/api/")) { Send(ctx, 404, "Nicht gefunden", "text/plain"); return; }
            if (path == "/api/wallpaper")
            {
                // Dein Windows-Hintergrundbild – wird in der App stark verschwommen hinter das Glas gelegt
                if (req.QueryString["t"] != Token) { Send(ctx, 403, "Nicht erlaubt", "text/plain"); return; }
                byte[] wp = null;
                try
                {
                    string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                    if (!File.Exists(f))
                        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                            if (k != null) f = k.GetValue("WallPaper") as string ?? "";
                    if (!string.IsNullOrEmpty(f) && File.Exists(f) && new FileInfo(f).Length < 40L * 1024 * 1024) wp = File.ReadAllBytes(f);
                }
                catch { }
                if (wp == null) { Send(ctx, 404, "", "text/plain"); return; }
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "image/jpeg";
                ctx.Response.Headers["Cache-Control"] = "private, max-age=600";
                ctx.Response.ContentLength64 = wp.Length;
                ctx.Response.OutputStream.Write(wp, 0, wp.Length);
                ctx.Response.OutputStream.Close();
                return;
            }
            if (path == "/api/thumb")
            {
                if (req.QueryString["t"] != Token) { Send(ctx, 403, "Nicht erlaubt", "text/plain"); return; }
                byte[] img = Engine.Thumb(req.QueryString["p"] ?? "");
                if (img == null) { Send(ctx, 404, "", "text/plain"); return; }
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "image/jpeg";
                ctx.Response.Headers["Cache-Control"] = "private, max-age=3600";
                ctx.Response.ContentLength64 = img.Length;
                ctx.Response.OutputStream.Write(img, 0, img.Length);
                ctx.Response.OutputStream.Close();
                return;
            }
            if (req.Headers["X-Token"] != Token) { Send(ctx, 403, "Nicht erlaubt", "text/plain"); return; }

            LastPing = DateTime.UtcNow;
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (req.HttpMethod == "POST" && req.HasEntityBody)
            {
                using (var r = new StreamReader(req.InputStream, Encoding.UTF8))
                {
                    var o = Json.Parse(r.ReadToEnd()) as Dictionary<string, object>;
                    if (o != null) body = o;
                }
            }
            var q = req.QueryString;
            switch (path)
            {
                case "/api/ping": Ok(ctx, Engine.D("ok", true)); return;
                case "/api/status": Ok(ctx, Engine.Status()); return;
                case "/api/drives": Ok(ctx, Engine.Drives()); return;
                case "/api/scan":
                    {
                        var drives = new List<string>();
                        object dl;
                        if (body.TryGetValue("drives", out dl) && dl is List<object>) foreach (object d in (List<object>)dl) if (d is string) drives.Add((string)d);
                        if (drives.Count == 0) foreach (DriveInfo di in DriveInfo.GetDrives()) try { if (di.DriveType == DriveType.Fixed && di.IsReady) drives.Add(di.Name); } catch { }
                        Engine.StartScan(drives);
                        Ok(ctx, Engine.D("ok", true)); return;
                    }
                case "/api/scan/cancel": Engine.Cancel = true; Ok(ctx, Engine.D("ok", true)); return;
                case "/api/overview": Ok(ctx, Engine.Overview()); return;
                case "/api/suggestions": Ok(ctx, Engine.SuggestionsJson()); return;
                case "/api/games": Ok(ctx, Engine.GamesJson()); return;
                case "/api/programs": Ok(ctx, Engine.ProgramsJson()); return;
                case "/api/junk": Ok(ctx, Engine.JunkJson()); return;
                case "/api/leftovers": Ok(ctx, Engine.LeftoversJson()); return;
                case "/api/bigfiles": Ok(ctx, Engine.BigFiles(q["userOnly"] != "0")); return;
                case "/api/old":
                    {
                        int months; long minMb;
                        if (!int.TryParse(q["months"] ?? "", out months)) months = 6;
                        if (!long.TryParse(q["minMb"] ?? "", out minMb)) minMb = 50;
                        Ok(ctx, Engine.OldFiles(months, minMb * Engine.MB, q["userOnly"] != "0")); return;
                    }
                case "/api/folder": Ok(ctx, Engine.Folder(q["path"] ?? "")); return;
                case "/api/dupes/start": Engine.StartDupes(); Ok(ctx, Engine.D("ok", true)); return;
                case "/api/dupes/cancel": Engine.DupCancel = true; Ok(ctx, Engine.D("ok", true)); return;
                case "/api/dupes": Ok(ctx, Engine.DupesJson()); return;
                case "/api/delete":
                    {
                        object items, mode, label;
                        body.TryGetValue("items", out items); body.TryGetValue("mode", out mode); body.TryGetValue("label", out label);
                        var list = items as List<object> ?? new List<object>();
                        Ok(ctx, Engine.StartDelete(list, (mode as string) != "permanent", label as string)); return;
                    }
                case "/api/delete/status": Ok(ctx, Engine.DeleteStatus()); return;
                case "/api/live": Ok(ctx, Engine.Live()); return;
                case "/api/refresh-installed": Ok(ctx, Engine.RefreshInstalled()); return;
                case "/api/uninstall":
                    {
                        object kind, id;
                        body.TryGetValue("kind", out kind); body.TryGetValue("id", out id);
                        Ok(ctx, Engine.Uninstall(kind as string ?? "", id as string ?? "")); return;
                    }
                case "/api/tool":
                    {
                        object id; body.TryGetValue("id", out id);
                        Ok(ctx, Engine.Tool(id as string ?? "")); return;
                    }
                case "/api/reveal":
                    {
                        object p; body.TryGetValue("path", out p);
                        Ok(ctx, Engine.Reveal(p as string ?? "")); return;
                    }
                case "/api/history": Ok(ctx, Engine.HistoryJson()); return;
                case "/api/restore": { object id; body.TryGetValue("id", out id); Ok(ctx, Engine.Restore(id as string ?? "")); return; }
                case "/api/move/targets": Ok(ctx, Engine.MoveTargets(q["path"] ?? "")); return;
                case "/api/move":
                    {
                        object p, d; body.TryGetValue("path", out p); body.TryGetValue("drive", out d);
                        Ok(ctx, Engine.StartMove(p as string ?? "", d as string ?? "")); return;
                    }
                case "/api/move/status": Ok(ctx, Engine.MoveStatus()); return;
                case "/api/autostart": Ok(ctx, Engine.Autostart()); return;
                case "/api/autostart/set":
                    {
                        object h, a, n, en;
                        body.TryGetValue("hive", out h); body.TryGetValue("approved", out a); body.TryGetValue("name", out n); body.TryGetValue("enable", out en);
                        Ok(ctx, Engine.SetAutostart(h as string ?? "U", a as string ?? "", n as string ?? "", en is bool && (bool)en)); return;
                    }
                case "/api/similar/start": Engine.StartSimilar(); Ok(ctx, Engine.D("ok", true)); return;
                case "/api/similar/cancel": Engine.SimCancel = true; Ok(ctx, Engine.D("ok", true)); return;
                case "/api/similar": Ok(ctx, Engine.SimilarJson()); return;
                case "/api/settings":
                    if (req.HttpMethod == "POST") Ok(ctx, Engine.SetSettings(body, Dir));
                    else Ok(ctx, Engine.SettingsJson());
                    return;
                case "/api/disks/start": Engine.StartDisks(); Ok(ctx, Engine.D("ok", true)); return;
                case "/api/disks": Ok(ctx, Engine.DisksJson()); return;
                case "/api/elevate": Ok(ctx, Elevate()); return;
                case "/api/quit":
                    Ok(ctx, Engine.D("ok", true));
                    var t = new Thread(delegate () { Thread.Sleep(300); try { Listener.Stop(); } catch { } });
                    t.IsBackground = true; t.Start();
                    return;
            }
            Send(ctx, 404, "Nicht gefunden", "text/plain");
        }
    }
}
