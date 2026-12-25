// M2M : lecture des groupes Maschine 2 (.mxgrp), écriture des patterns MPC (.mpcpattern) et MIDI (.mid).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace M2M
{
    public class Note { public long Time, Length; public int Pitch, Velocity; }          // Pitch -1 : clip audio
    public class Zone { public string Sample; public int Root = 60, Low = 0, High = 127; }
    public class Sound
    {
        public string Name = ""; public List<Zone> Zones = new List<Zone>();
        // Synthé (aucun sample) ou instrument multi-samplé : se joue en mélodie, pas sur un pad.
        public bool Melodic { get { return Zones.Count == 0 || (Ranges > 1 && !Sliced); } }
        // Boucle tranchée (ou kit dans un son) : une touche par tranche, donc un pad par tranche.
        public bool Sliced { get { return Ranges > 1 && Zones.All(z => z.Low == z.High); } }
        int Ranges { get { return Zones.Select(z => z.Low + "-" + z.High).Distinct().Count(); } }
        public int ZoneOf(int pitch) { int k = Sliced ? Zones.FindIndex(z => z.Low == pitch) : 0; return k; }
    }
    public class Pattern { public string Name; public long Length; public SortedDictionary<int, List<Note>> Notes = new SortedDictionary<int, List<Note>>(); }

    // Le fichier est une archive Boost "portable binary" : chaque entier est précédé de sa taille en octets
    // (0 = zéro, taille négative = nombre négatif). Les temps sont en 1/960 de noire, comme sur MPC.
    public class MxGroup
    {
        const string NI = "NI::MASCHINE::DATA::";
        const string ID = "(?:\x01\x01\x00)?(?:\x01.|\x02..|\x03...)";
        const string INT = "(?:\x00|\x01.|\x02..|\x03...|\x04....)";
        const RegexOptions O = RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant;
        static readonly Regex Head = new Regex("(?=(\x00|\x01[\x01-\x78].{1,120}?)(?:(?:" + ID + "){4}\x00|(?:" + ID + "){3})(" + INT + ")(" + INT + ")" + INT + "\x00\x00" + ID + "(?:.{4,20}?\xff\x01\xff\x01|" + INT + "\x01\x01" + ID + "))", O);
        static readonly Regex Near = new Regex("(?=(\x00|\x01[\x01-\x78].{1,120}?)(?:(?:" + ID + "){4}\x00|(?:" + ID + "){3})(" + INT + ")(" + INT + ")" + INT + "\x00\x00" + ID + ".{4,20}?\xff\x01\xff\x01)", O);
        // Near : en-tête strict, sans automation avant la liste des sons
        static readonly Regex Tail = new Regex("(?:\xff\x01|\x01[\x01-\xff](?:" + ID + "))(?=\x00{0,6}\x01[\x02-\x40]\x00)", O);
        static readonly Regex NameRx = new Regex("(?=\x01([\x01-\x78])([\x20-\x7e\x80-\xff]{1,120}?)(?:" + ID + "){3,4}\x00??(....)\\3....\x00\x00)", O);
        static readonly Regex Wav = new Regex("\x01(.)([^\x00-\x1f]{1,250}?\\.(?:wav|aiff?))", O | RegexOptions.IgnoreCase);
        static readonly Regex Param = new Regex("(?:" + ID + "){2,4}\x00?(" + INT + ")" + INT + INT + "\x00\x00", O);
        static readonly Regex Kind = new Regex("\x01(.)\x01." + NI + "([A-Za-z]+Event)", O);

        readonly string d;
        readonly Dictionary<int, string> kinds = new Dictionary<int, string>();
        public List<Sound> Sounds = new List<Sound>();
        public List<Pattern> Patterns = new List<Pattern>();
        public double Tempo, Swing; public int Cycle;      // Swing en %, Cycle 0 = croche

        class Slot { public int SoundClass, Sound, SeqClass, Seq; }
        class Raw { public string Name; public long Length; public List<Slot> Slots; }

        public MxGroup(string path)
        {
            d = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(path));
            foreach (Match m in Kind.Matches(d)) kinds[m.Groups[1].Value[0]] = m.Groups[2].Value;
            Tempo = ReadTempo(); ReadSwing(Path.GetFileNameWithoutExtension(path).Trim());
            if (d.IndexOf(NI, StringComparison.Ordinal) < 0) throw new InvalidDataException("unrecognized format");
            var raw = Headers();
            if (raw.Count == 0) return;
            var order = raw.SelectMany(p => p.Slots).Select(s => s.Sound).Distinct().OrderBy(x => x).ToList();
            ReadSounds(raw[0].Slots[0].SoundClass, order);
            foreach (var r in raw)
            {
                var p = new Pattern { Name = r.Name, Length = r.Length };
                foreach (var s in r.Slots)
                    if (s.Seq > 0) { var n = Sequence(s.SeqClass, s.Seq, r.Length); if (n.Count > 0) p.Notes[order.IndexOf(s.Sound)] = n; }
                Patterns.Add(p);
            }
        }

        // Réglage "Swing" du groupe : premier paramètre après son nom.
        void ReadSwing(string name)
        {
            string n = Encoding.GetEncoding(28591).GetString(Encoding.UTF8.GetBytes(name));
            var rx = new Regex("\x01." + Regex.Escape(n) + "\\s*(?:" + ID + "){3,4}\x00??(....)\\1....\x00{2,6}(?:" + ID + "){3,5}\x00?(" + INT + ")", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            foreach (Match m in rx.Matches(d))
            {
                float v = BitConverter.ToSingle(m.Groups[1].Value.Select(x => (byte)x).ToArray(), 0);
                if (v >= 0 && v <= 100) { Swing = v > .01 ? v : 0; Cycle = (int)IntOf(m.Groups[2].Value); }
            }
        }

        // Retarde la 2e double croche de chaque croche. Loi calée sur un export MIDI de Maschine (26 % = 35 ticks).
        public static long Warp(long t, double swing)
        {
            double r = 1 + swing / 100 * 4 / 3, h = 480 * r / (r + 1); long c = t / 480 * 480; double x = t - c;
            return (long)(c + (x < 240 ? x * h / 240 : h + (x - 240) * (480 - h) / 240) + .5);
        }
        public void ApplySwing()
        {
            if (Swing == 0 || Cycle != 0) return;
            foreach (var p in Patterns) foreach (var n in p.Notes.Values.SelectMany(x => x))
            { long a = Warp(n.Time, Swing), b = Warp(n.Time + n.Length, Swing); n.Time = a; n.Length = Math.Max(1, b - a); }
        }

        double ReadTempo()
        {
            const string key = "\\\0@\0t\0e\0m\0p\0o\0";
            int i = d.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return 0;
            i += key.Length;
            int n = d[i] | d[i + 1] << 8;
            if (n > 12) return 0;
            double v;
            return double.TryParse(d.Substring(i + 4, n * 2).Replace("\0", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        long Int(ref int i)
        {
            int n = d[i++]; bool neg = n > 127;
            if (neg) n = 256 - n;
            if (n > 8) throw new InvalidDataException("invalid integer at 0x" + (i - 1).ToString("x"));
            ulong v = 0;
            for (int k = 0; k < n; k++) v |= (ulong)d[i + k] << 8 * k;
            i += n;
            if (!neg) return (long)v;
            if (n == 1 && v == 1) return -1;                    // ff 01 : pointeur nul
            return n == 8 ? (long)v : (long)v - (1L << 8 * n);
        }
        static long IntOf(string s) { int i = 1; long v = 0; for (int k = 0; k < s[0]; k++) v |= (long)s[i++] << 8 * k; return v; }
        static string Enc(int v) { var b = new StringBuilder(); while (v > 0) { b.Append((char)(v & 255)); v >>= 8; } return (char)b.Length + b.ToString(); }
        bool At(int i, string s) { return string.CompareOrdinal(d, i, s, 0, s.Length) == 0; }
        int Ident(ref int i) { if (At(i, "\x01\x01\x00")) i += 3; else if (At(i, "\x01\x01\x01") && d[i + 4] <= 3) i += 4; return (int)Int(ref i); }
        int Pointer(ref int i, out int cls) { cls = (int)Int(ref i); return cls < 0 ? 0 : Ident(ref i); }
        void Zeros(ref int i) { while (d[i] == 0) i++; }
        static string Utf8(string s) { return Encoding.UTF8.GetString(Encoding.GetEncoding(28591).GetBytes(s)); }

        // Première apparition d'un objet = sa définition ; les suivantes sont des références.
        int Find(int cls, int id, out int end)
        {
            string a = Enc(cls) + Enc(id), b = Enc(cls) + "\x01\x01\x00" + Enc(id);
            int x = d.IndexOf(a, StringComparison.Ordinal), y = d.IndexOf(b, StringComparison.Ordinal);
            if (x < 0 && y < 0) throw new InvalidDataException("object not found");
            if (x < 0 || (y >= 0 && y < x)) { end = y + b.Length; return y; }
            end = x + a.Length; return x;
        }

        // Position de l'identifiant d'un événement dans sa définition (la toute première porte aussi le nom de sa classe).
        void Definition(int cls, int id, out int at)
        {
            string a = Enc(cls), b = Enc(id); int x = d.IndexOf(a + b, StringComparison.Ordinal);
            int y = Math.Max(d.IndexOf(NI + kinds[cls] + "\x01\x01\x00" + b, StringComparison.Ordinal), d.IndexOf(NI + kinds[cls] + "\x01\x01\x01\x01" + b, StringComparison.Ordinal));
            if (x < 0 && y < 0) throw new InvalidDataException("shared note not found");
            at = y >= 0 && (x < 0 || y < x) ? y + NI.Length + kinds[cls].Length : x + a.Length;
        }

        List<Raw> Headers()
        {
            var res = new List<Raw>(); int pos = Math.Max(0, d.IndexOf(NI, StringComparison.Ordinal));
            // En-tête sûr : deux longueurs égales, multiples d'une double croche, et nom cohérent.
            Func<Match, bool> sure = x =>
            {
                string g = x.Groups[1].Value; long a = IntOf(x.Groups[2].Value);
                return a >= 960 && a % 240 == 0 && a == IntOf(x.Groups[3].Value) && (g.Length == 1 || (g.Length - 2 == g[1] && g.Skip(2).All(y => y >= 32)));
            };
            var heads = Head.Matches(d, pos).Cast<Match>().ToList(); var safe = heads.Where(sure).Select(x => x.Index).ToList();
            var near = Near.Matches(d, pos).Cast<Match>().Select(x => x.Index).ToList();
            foreach (var m in heads)
            {
                bool strict = near.BinarySearch(m.Index) >= 0;
                string h = m.Groups[1].Value, name = h.Length > 2 ? h.Substring(2) : "";
                if ((!strict && !sure(m)) || m.Index < pos || (name != "" && name.Length != h[1])) continue;
                long len = IntOf(m.Groups[2].Value);
                if (len <= 0 || len > 3840 * 256) continue;
                // La liste des sons suit "ff 01 ff 01", parfois après de l'automation : premier endroit où elle se lit correctement.
                int from = m.Groups[3].Index + m.Groups[3].Length, end = 0; bool far = sure(m);
                if (far) end = safe.FirstOrDefault(p => p >= from);
                if (end == 0) end = d.Length;
                var starts = new List<int>();
                for (int x = from; x < end && (x = d.IndexOf("\xff\x01\xff\x01", x, end - x, StringComparison.Ordinal)) >= 0; x++) { starts.Add(x + 4); if (!far) break; }
                if (far) starts.AddRange(Tail.Matches(d.Substring(from, end - from)).Cast<Match>().Select(x => from + x.Index + x.Length));     // automation sélectionnée au lieu de "ff 01"
                foreach (int x in starts)
                {
                    try
                    {
                        int i = x; var slots = Slots(ref i);
                        if (!strict && near.Any(q => q > m.Index && q < x)) break;         // un vrai en-tête suit : celui-ci est un parasite
                        pos = i; res.Add(new Raw { Name = Utf8(name), Length = len, Slots = slots }); break;
                    }
                    catch (InvalidDataException) { }            // fausse reconnaissance
                    catch (IndexOutOfRangeException) { }
                }
            }
            return res;
        }

        List<Slot> Slots(ref int i)
        {
            var l = new List<Slot>();
            Zeros(ref i);
            long n = Int(ref i);
            if (n < 1 || n > 64) throw new InvalidDataException();
            for (int k = 0; k < n; k++)
            {
                var s = new Slot(); int c;
                Zeros(ref i); s.Sound = Pointer(ref i, out s.SoundClass);
                Zeros(ref i); if (At(i, "\x01\x01\x01")) i += 2;
                Pointer(ref i, out c);
                s.Seq = Pointer(ref i, out s.SeqClass);
                if (s.Sound < 1 || s.SoundClass < 1 || (l.Count > 0 && s.SoundClass != l[0].SoundClass)) throw new InvalidDataException();
                l.Add(s);
            }
            if (l.Select(s => s.Sound).Distinct().Count() < l.Count) throw new InvalidDataException();
            return l;
        }

        void ReadSounds(int cls, List<int> order)
        {
            var at = new List<int>(); int e;
            for (int k = 0; k < order.Count; k++) at.Add(k == 0 ? 0 : Find(cls, order[k], out e));
            at.Add(d.Length);
            for (int k = 0; k < order.Count; k++)
            {
                var s = new Sound(); int a = at[k], b = at[k + 1];
                if (b > a)
                {
                    string seg = d.Substring(a, b - a);
                    foreach (Match m in NameRx.Matches(seg))
                        if (m.Groups[1].Value[0] == m.Groups[2].Length && (m.Groups[2].Length > 3 || (m.Groups[2].Length == 3 && m.Groups[2].Value.All(c => c < 128 && char.IsLetterOrDigit(c))))) { s.Name = Utf8(m.Groups[2].Value); break; }
                    foreach (Match m in Wav.Matches(seg))
                    {
                        string file = m.Groups[2].Value;
                        if (m.Groups[1].Value[0] < file.Length || file.IndexOf("untitled%20Audiofile", StringComparison.Ordinal) >= 0) continue;
                        var z = new Zone { Sample = Path.GetFileNameWithoutExtension(Utf8(file).Split('/', '\\').Last()) };
                        // 9e, 10e et 11e paramètres du sample : note racine, note basse, note haute
                        int st = m.Index + m.Length;
                        var p = Param.Matches(seg.Substring(st, Math.Min(1100, seg.Length - st)));
                        if (p.Count > 10) { z.Root = (int)IntOf(p[8].Groups[1].Value); z.Low = (int)IntOf(p[9].Groups[1].Value); z.High = (int)IntOf(p[10].Groups[1].Value); }
                        if (s.Zones.Count > 0 && s.Zones[0].High > s.Zones[0].Low && z.Root == 0 && z.High == 0) continue;      // simple rappel du sample
                        if (z.Root < 0 || z.Root > 127 || z.Low < 0 || z.High > 127 || z.High < z.Low) { z.Root = 60; z.Low = 0; z.High = 127; }
                        s.Zones.Add(z);
                    }
                }
                if (s.Name == "" && s.Zones.Count > 0) s.Name = s.Zones[0].Sample;
                Sounds.Add(s);
            }
        }

        // Un objet (paramètre, clip) est défini au milieu de l'événement : reprend au prochain événement plausible.
        int Resync(int i, long t, int obj)
        {
            for (int p = i; p < d.Length - 8; p++)
            {
                if (d[p] < 1 || d[p] > 3) continue;
                int e = p, c; Ident(ref e); if (d[e] > 3 && d[e] < 0xfd) continue;
                long v = Int(ref e); if (v < t || d[e] < 1 || d[e] > 2) continue;
                c = (int)Int(ref e); if (!kinds.ContainsKey(c)) continue;
                if (At(e + 2, NI)) return p;
                if (d[e] < 1 || d[e] > 3) continue;
                int a = Ident(ref e); if (a <= obj || d[e] < 1 || d[e] > 3) continue;
                if (Ident(ref e) == a + 1) return p;
            }
            throw new InvalidDataException("rest of the sequence not found after 0x" + i.ToString("x"));
        }

        List<Note> Sequence(int cls, int id, long plen)
        {
            int i; Find(cls, id, out i);
            if (At(i, "\x00\x01\x02")) i += 3;
            long count = Int(ref i);
            var notes = new List<Note>(); int last = id;
            for (int k = 0; k < count; k++)
            {
                long t = 0;
                if (k == 0 && d[i] == 0 && d[i + 1] == 0)       // infos de classe du premier élément
                {
                    Zeros(ref i);
                    int e = i; long v = Int(ref e);
                    if (d[e] == 1 && kinds.ContainsKey(d[e + 1]) && d[e + 2] >= 1 && d[e + 2] <= 3) { t = v; i = e; }
                }
                else t = Int(ref i);
                string kind;
                int ec = (int)Int(ref i), back = -1;
                if (!kinds.TryGetValue(ec, out kind)) throw new InvalidDataException("unknown event at 0x" + i.ToString("x"));
                if (At(i + 2, NI)) { i += 2 + d[i + 1]; int e = i; last = Math.Max(last, Ident(ref e)); }
                else
                {
                    int e = i, obj = Ident(ref e);
                    if (obj <= last) { back = e; Definition(ec, obj, out i); }      // note déjà définie, partagée avec un autre pattern
                    last = Math.Max(last, obj);
                }
                if (kind.EndsWith("ModulationEvent", StringComparison.Ordinal))      // automation : lue puis ignorée
                {
                    int pc; Ident(ref i); if (d[i] == 0 && d[i + 1] == 0) i += 2;
                    Ident(ref i); Int(ref i); int po = Pointer(ref i, out pc);
                    if (back < 0 && po > last) { if (k == count - 1) break; last = po; i = Resync(i, t, po); Ident(ref i); continue; }
                    if (kind.StartsWith("Float", StringComparison.Ordinal)) i += 4; else Int(ref i);
                    if (back >= 0) i = back;
                    Ident(ref i); continue;
                }
                for (int q = kind == "MidiEvent" ? 2 : 3; q > 0; q--) Ident(ref i);
                Int(ref i);
                long a = Int(ref i), b = 0, c = 0; bool resync = false, done = false;
                if (kind != "AudioEvent") { b = Int(ref i); c = Int(ref i); }
                else if (d[i] == 1 || d[i] == 0xff) { int pc, po = Pointer(ref i, out pc); if (back < 0 && po > last) { last = po; resync = k < count - 1; done = !resync; if (resync) i = Resync(i, t, po); } }      // versions récentes : référence au clip
                if (back >= 0) i = back;
                if (!done) Ident(ref i);
                if (kind == "MidiEvent" || t >= plen) continue;
                if (kind == "AudioEvent") { b = -1; c = 127; }
                else if (b < 0 || b > 127 || c < 0 || c > 127 || a < 0) throw new InvalidDataException("invalid note at 0x" + i.ToString("x"));
                notes.Add(new Note { Time = Math.Max(0, t), Length = Math.Max(1, Math.Min(a, plen)), Pitch = (int)b, Velocity = Math.Max(1, (int)c) });
            }
            return notes;
        }
    }

    // Kits MPC (.xpm) déjà convertis : retrouvés par nom puis confirmés par leurs samples.
    public class Kit { public string Path, Stem; public Dictionary<int, string> Samples = new Dictionary<int, string>(); public Dictionary<int, int> PadNote = new Dictionary<int, int>(); }
    public class KitIndex
    {
        readonly Dictionary<string, List<string>> map = new Dictionary<string, List<string>>();
        public int Count;
        public static string Norm(string s)
        {
            s = Regex.Replace(s.Trim().ToLowerInvariant(), @"^(kit|inst)[\s_-]+|[\s_-]+kit$", "");
            return new string(s.Where(char.IsLetterOrDigit).ToArray());
        }
        public KitIndex(IEnumerable<string> roots)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in roots.Where(x => !string.IsNullOrWhiteSpace(x) && Directory.Exists(x)))
                foreach (var f in Files.Find(r, ".xpm"))
                    if (seen.Add(f)) { List<string> l; string k = Norm(System.IO.Path.GetFileNameWithoutExtension(f)); if (!map.TryGetValue(k, out l)) map[k] = l = new List<string>(); l.Add(f); Count++; }
        }
        static readonly Regex Ins = new Regex("<Instrument number=\"(\\d+)\">(.*?)</Instrument>", RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex Smp = new Regex("<SampleName>([^<]+)</SampleName>");
        static readonly Regex Pad = new Regex("<PadNote number=\"(\\d+)\">\\s*<Note>(\\d+)");
        static Kit Load(string f)
        {
            var k = new Kit { Path = f, Stem = System.IO.Path.GetFileNameWithoutExtension(f) }; string x = File.ReadAllText(f);
            if (x.IndexOf("<Program type=\"Drum\"", StringComparison.Ordinal) < 0) return null;
            foreach (Match m in Ins.Matches(x)) { var s = Smp.Match(m.Groups[2].Value); if (s.Success) k.Samples[int.Parse(m.Groups[1].Value)] = System.Net.WebUtility.HtmlDecode(s.Groups[1].Value).Trim(); }
            foreach (Match m in Pad.Matches(x)) k.PadNote[int.Parse(m.Groups[1].Value)] = int.Parse(m.Groups[2].Value);
            return k.Samples.Count > 0 ? k : null;
        }
        public Kit Match(string group, List<Sound> sounds)
        {
            List<string> l; Kit best = null; int top = 0;
            if (!map.TryGetValue(Norm(group), out l)) return null;
            var names = new HashSet<string>(sounds.SelectMany(s => s.Zones).Select(z => Norm(z.Sample)));
            foreach (var f in l)
            {
                Kit k; try { k = Load(f); } catch (IOException) { continue; }
                if (k == null) continue;
                int n = k.Samples.Values.Count(s => names.Contains(Norm(s)));
                if (n > top) { top = n; best = k; }
            }
            return best;
        }
    }

    public static class Files
    {
        public static IEnumerable<string> Find(string root, string ext)
        {
            if (File.Exists(root)) { if (root.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) yield return root; yield break; }
            var st = new Stack<string>(); st.Push(root);
            while (st.Count > 0)
            {
                string dir = st.Pop(); string[] f, s;
                try { f = Directory.GetFiles(dir, "*" + ext); s = Directory.GetDirectories(dir); } catch (UnauthorizedAccessException) { continue; } catch (IOException) { continue; }
                foreach (var x in f) if (x.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) yield return x;
                foreach (var x in s) if (!x.EndsWith("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) && !(ext == ".mxgrp" && x.EndsWith("\\Samples", StringComparison.OrdinalIgnoreCase))) st.Push(x);
            }
        }
    }

    public class Track { public string Name; public bool Drum; public List<Note> Notes = new List<Note>(); }

    public static class Smf
    {
        static readonly Encoding E = new UTF8Encoding(false);
        static void Var(List<byte> o, long v)
        {
            var s = new Stack<byte>(); s.Push((byte)(v & 127));
            while ((v >>= 7) > 0) s.Push((byte)(v & 127 | 128));
            o.AddRange(s);
        }
        static void Meta(List<byte> o, long dt, int type, params byte[] x) { Var(o, dt); o.Add(255); o.Add((byte)type); Var(o, x.Length); o.AddRange(x); }
        static byte[] Cat(params object[] p)
        {
            var o = new List<byte>();
            foreach (var x in p) { if (x is int) o.Add((byte)(int)x); else if (x is string) o.AddRange(E.GetBytes((string)x)); else o.AddRange((byte[])x); }
            return o.ToArray();
        }
        static void Chunk(List<byte> o, string id, List<byte> x)
        {
            o.AddRange(E.GetBytes(id)); int n = x.Count;
            o.AddRange(new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n }); o.AddRange(x);
        }
        static byte[] File_(List<List<byte>> tracks)
        {
            var o = new List<byte>();
            Chunk(o, "MThd", new List<byte> { 0, 1, (byte)(tracks.Count >> 8), (byte)tracks.Count, 960 >> 8, 960 & 255 });
            foreach (var t in tracks) Chunk(o, "MTrk", t);
            return o.ToArray();
        }
        static byte[] TempoBytes(double bpm) { int u = (int)Math.Round(60000000 / bpm); return new[] { (byte)(u >> 16), (byte)(u >> 8), (byte)u }; }

        // Pattern MPC : JSON, 960 pas par noire, une seule piste ; longueur « illimitée » comme dans les patterns d'Akai.
        public static byte[] Pattern(List<Note> notes)
        {
            var o = new StringBuilder("{\n    \"pattern\": {\n        \"length\": 9223372036854775807,\n        \"events\": [");
            string sep = "\n";
            foreach (var n in notes.OrderBy(x => x.Time).ThenBy(x => x.Pitch))
            {
                string p = "                ";
                o.Append(sep).Append("            {\n")
                    .Append(p).Append("\"type\": 2,\n").Append(p).Append("\"time\": ").Append(n.Time).Append(",\n").Append(p).Append("\"len\": ").Append(n.Length).Append(",\n")
                    .Append(p).Append("\"1\": ").Append(n.Pitch).Append(",\n").Append(p).Append("\"2\": ").Append((n.Velocity / 127.0).ToString("0.0###############", CultureInfo.InvariantCulture)).Append(",\n").Append(p).Append("\"3\": 0,\n")
                    .Append(p).Append("\"mod\": 0,\n").Append(p).Append("\"modVal\": 0.5\n            }");
                sep = ",\n";
            }
            return E.GetBytes(o.Append("\n        ]\n    }\n}\n").ToString());
        }

        public static byte[] Midi(string name, double bpm, long length, List<Track> tracks)
        {
            var all = new List<List<byte>>(); var h = new List<byte>(); all.Add(h);
            Meta(h, 0, 3, E.GetBytes(name));
            Meta(h, 0, 0x51, TempoBytes(bpm));
            Meta(h, 0, 0x58, 4, 2, 24, 8);
            Meta(h, length, 0x2f);
            int next = 0;
            foreach (var t in tracks)
            {
                int ch = 9; if (!t.Drum) { ch = next; next = next == 8 ? 10 : (next + 1) % 16; }
                var o = new List<byte>(); long now = 0; all.Add(o);
                Meta(o, 0, 3, E.GetBytes(t.Name));
                var ev = new List<Tuple<long, int, int, int>>();        // temps, 0 = fin / 1 = début, note, vélocité
                foreach (var g in t.Notes.GroupBy(n => n.Pitch))
                {
                    var l = g.GroupBy(n => n.Time).Select(x => x.OrderByDescending(n => n.Velocity).First()).OrderBy(n => n.Time).ToList();
                    for (int k = 0; k < l.Count; k++)
                    {
                        long end = Math.Min(l[k].Time + l[k].Length, length);
                        if (k + 1 < l.Count) end = Math.Min(end, l[k + 1].Time);
                        ev.Add(Tuple.Create(l[k].Time, 1, l[k].Pitch, l[k].Velocity));
                        ev.Add(Tuple.Create(Math.Max(end, l[k].Time + 1), 0, l[k].Pitch, 0));
                    }
                }
                foreach (var e in ev.OrderBy(x => x.Item1).ThenBy(x => x.Item2).ThenBy(x => x.Item3))
                {
                    Var(o, e.Item1 - now); now = e.Item1;
                    o.Add((byte)((e.Item2 == 1 ? 0x90 : 0x80) | ch)); o.Add((byte)e.Item3); o.Add((byte)e.Item4);
                }
                Meta(o, Math.Max(0, length - now), 0x2f);
            }
            return File_(all);
        }
    }

    public class Options { public List<string> Inputs = new List<string>(); public string Output = "", Kits = ""; public double DefaultBpm = 120; public bool NextToKit, Swing = true; }

    public class Converter
    {
        // Pads 1 à 16 des kits MPC : disposition Akai d'origine, utilisée si le .xpm n'est pas trouvé.
        static readonly int[] AkaiPads = { 37, 36, 42, 82, 40, 38, 46, 44, 48, 47, 45, 43, 49, 55, 51, 53 };
        readonly Options o; readonly Action<string> log; readonly Action<int, int> progress; readonly CancellationToken stop;
        readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int Groups, Failed, Files_, Unmatched, Kept, Instruments, IndexTodo, NoTempo, NoPattern;

        public Converter(Options o, Action<string> log, Action<int, int> progress, CancellationToken stop) { this.o = o; this.log = log; this.progress = progress; this.stop = stop; }

        static string Safe(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-');
            s = s.Trim().TrimEnd('.', ' '); return s == "" ? "_" : s;
        }

        // Nom de la banque : dossier qui contient "Groups", sinon dossier déposé.
        static string Library(string file, string root)
        {
            for (var dir = Path.GetDirectoryName(file); dir != null; dir = Path.GetDirectoryName(dir))
                if (string.Equals(Path.GetFileName(dir), "Groups", StringComparison.OrdinalIgnoreCase)) { var up = Path.GetDirectoryName(dir); if (up != null && Path.GetFileName(up) != "") return Path.GetFileName(up); break; }
            var r = File.Exists(root) ? Path.GetDirectoryName(root) : root;
            return Path.GetFileName(r.TrimEnd('\\', '/'));
        }
        static string LibNorm(string s) { return KitIndex.Norm(Regex.Replace(s, @"\b(library|maschine|expansion)\b", "", RegexOptions.IgnoreCase)); }

        static double Tag(string s)
        {
            var m = Regex.Match(s, @"(\d{2,3}(?:[.,]\d+)?)\s*_?bpm", RegexOptions.IgnoreCase); if (!m.Success) return 0;
            double v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture); return v >= 30 && v <= 300 ? v : 0;
        }
        // Tempo : nom du pattern, sinon pattern du même kit qui lui ressemble le plus ("3-Drums" est tiré de "1-99 Bpm"), sinon nom du kit ou des boucles.
        double Bpm(Pattern p, string group, MxGroup g, ref bool guess)
        {
            double v = Tag(p.Name); if (v > 0) return v;
            Func<Pattern, HashSet<string>> set = q => new HashSet<string>(q.Notes.SelectMany(n => n.Value.Select(x => n.Key + ":" + x.Time)));
            var mine = set(p); double best = -1;
            foreach (var q in g.Patterns)
            {
                double t = Tag(q.Name); if (t == 0) continue;
                var o_ = set(q); int common = o_.Count(mine.Contains); double score = common / (double)Math.Max(1, mine.Count + o_.Count - common);
                if (score > best) { best = score; v = t; }
            }
            if (v > 0) return v;
            v = Tag(group); if (v > 0) return v;
            if (g.Tempo >= 30 && g.Tempo <= 300) return g.Tempo;
            var tags = g.Sounds.SelectMany(s => s.Zones).Select(z => Regex.Match(z.Sample, @"\[(\d{2,3})\]")).Where(m => m.Success).Select(m => double.Parse(m.Groups[1].Value)).Where(x => x >= 30 && x <= 300).ToList();
            if (tags.Count > 0) return tags.GroupBy(x => x).OrderByDescending(x => x.Count()).First().Key;
            guess = true; return o.DefaultBpm;
        }

        public void Run()
        {
            var list = new List<Tuple<string, string>>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in o.Inputs) foreach (var f in Files.Find(r, ".mxgrp")) if (seen.Add(f)) list.Add(Tuple.Create(f, r));
            if (list.Count == 0) { log("No .mxgrp file in the dropped folders."); return; }
            log(list.Count + " Maschine group(s) found.");
            log("Searching for MPC kits (.xpm)...");
            var kits = new KitIndex(new[] { o.Kits, o.Output });
            log(kits.Count + " MPC program(s) (.xpm) found.");
            int done = 0;
            // Ordre stable : l'analyse est parallèle, l'écriture se fait dans l'ordre des fichiers.
            foreach (var r in list.AsParallel().AsOrdered().WithMergeOptions(ParallelMergeOptions.NotBuffered).WithDegreeOfParallelism(Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1))).Select(x => Read(x.Item1, x.Item2, kits)))
            {
                if (stop.IsCancellationRequested) { log("Stopped."); break; }
                Write(r, kits); progress(++done, list.Count);
            }
            foreach (var x in written) Reindex(x.Key, x.Value);
        }

        // MPC affiche les extensions d'après un index qu'il ne met pas à jour seul : l'index périmé est mis de côté, MPC le refait au lancement.
        static readonly string[] IndexFiles = { ".cache-mpc3.json", ".tagsCache-mpc3.json", "Cache.json", "TagsCache.json" };
        readonly Dictionary<string, List<string>> written = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Written(string file)
        {
            string dir = Path.GetFullPath(Path.GetDirectoryName(file)); List<string> l;
            if (!written.TryGetValue(dir, out l)) written[dir] = l = new List<string>();
            l.Add(Path.GetFileName(file));
        }
        void Reindex(string dir, List<string> names)
        {
            var old = IndexFiles.Select(x => Path.Combine(dir, x)).Where(File.Exists).ToList();
            if (old.Count == 0 || !File.Exists(Path.Combine(dir, "Expansion.xml"))) return;
            string label = Path.GetFileName(dir.TrimEnd('\\'));
            try
            {
                string main = Path.Combine(dir, IndexFiles[0]);
                if (File.Exists(main)) { string x = File.ReadAllText(main); if (names.All(n => x.Contains("\"" + n + "\""))) return; }
                if (System.Diagnostics.Process.GetProcesses().Any(p => p.ProcessName == "MPC" || p.ProcessName.StartsWith("MPC ", StringComparison.OrdinalIgnoreCase)))
                { IndexTodo++; log("INDEX   " + label + ": MPC is running, index not updated. Close MPC and convert again to see the patterns."); return; }
                string save = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "index_backup", label, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
                Directory.CreateDirectory(save);
                foreach (var f in old) File.Move(f, Path.Combine(save, Path.GetFileName(f)));
                log("INDEX   " + label + ": old index set aside, MPC will rebuild it the next time it starts.");
            }
            catch (IOException e) { IndexTodo++; log("INDEX   " + label + ": not updated (" + e.Message + ")"); }
            catch (UnauthorizedAccessException e) { IndexTodo++; log("INDEX   " + label + ": not updated (" + e.Message + ")"); }
        }

        class Item { public string File, Root, Error; public MxGroup Group; public Kit Kit; }
        Item Read(string file, string root, KitIndex kits)
        {
            var r = new Item { File = file, Root = root };
            if (stop.IsCancellationRequested) return r;
            try { r.Group = new MxGroup(file); r.Kit = kits.Match(Path.GetFileNameWithoutExtension(file), r.Group.Sounds); }
            catch (Exception e) { r.Error = e.Message; }
            return r;
        }

        void Write(Item r, KitIndex kits)
        {
            string group = Path.GetFileNameWithoutExtension(r.File), lib = Library(r.File, r.Root), label = lib + " / " + group;
            Groups++;
            if (r.Error != null) { Failed++; log("ERROR   " + label + ": " + r.Error); return; }
            var g = r.Group; var kit = r.Kit;
            if (g.Patterns.All(p => p.Notes.Count == 0)) { NoPattern++; log("        " + label + ": no pattern"); return; }
            if (kit == null) Unmatched++;

            string prog = kit != null ? kit.Stem : "Kit-" + Regex.Replace(group.Trim(), @"\s+Kit$", "", RegexOptions.IgnoreCase);
            var notes = new List<string>(); var pad = Pads(g, kit, notes);
            string dir = o.Output;
            if (LibNorm(Path.GetFileName(dir.TrimEnd('\\'))) != LibNorm(lib)) dir = Path.Combine(dir, Safe(lib));
            string midi = Path.Combine(dir, "MIDI");
            Directory.CreateDirectory(midi);

            if (g.Swing > 0 && g.Cycle != 0) notes.Add("swing " + g.Swing.ToString("0.#") + "% not applied (unknown cycle)");
            else if (g.Swing > 0 && o.Swing) notes.Add("swing " + g.Swing.ToString("0.#") + "%");
            var bpms = g.Patterns.Select(x => { bool gs = false; double t = Bpm(x, group, g, ref gs); return Tuple.Create(t, gs); }).ToList();
            if (o.Swing) g.ApplySwing();
            int n = 0; bool guess = false; var transposed = new SortedSet<string>();
            for (int pi = 0; pi < g.Patterns.Count; pi++)
            {
                var p = g.Patterns[pi]; if (p.Notes.Count == 0) continue;
                double bpm = bpms[pi].Item1; guess |= bpms[pi].Item2;
                string pn = string.IsNullOrWhiteSpace(p.Name) ? "Pattern " + (pi + 1) : p.Name;
                List<Track> parts = new List<Track>(), mid = new List<Track>();
                var drum = new Track { Name = group, Drum = true }; var gm = new Track { Name = group, Drum = true };
                foreach (var kv in p.Notes)
                {
                    var s = g.Sounds[kv.Key]; string sn = s.Name != "" ? s.Name : "Sound " + (kv.Key + 1);
                    if (s.Melodic)
                    {
                        var t = new Track { Name = sn };
                        t.Notes.AddRange(kv.Value.Select(x => new Note { Time = x.Time, Length = x.Length, Velocity = x.Velocity, Pitch = x.Pitch < 0 ? 60 : x.Pitch }));
                        parts.Add(t); mid.Add(t); continue;
                    }
                    int root = s.Zones[0].Root;
                    if (s.Sliced)
                    {
                        // touche hors tranches : muette dans Maschine
                        drum.Notes.AddRange(kv.Value.Where(x => s.ZoneOf(x.Pitch) >= 0).Select(x => new Note { Time = x.Time, Length = x.Length, Velocity = x.Velocity, Pitch = pad[Key(kv.Key, s.ZoneOf(x.Pitch))] }));
                        mid.Add(new Track { Name = sn, Notes = kv.Value.Where(x => x.Pitch >= 0).ToList() });
                        continue;
                    }
                    drum.Notes.AddRange(kv.Value.Select(x => new Note { Time = x.Time, Length = x.Length, Velocity = x.Velocity, Pitch = pad[Key(kv.Key, 0)] }));
                    var pitches = kv.Value.Where(x => x.Pitch >= 0).Select(x => x.Pitch).Distinct().ToList();
                    if (pitches.Any(x => x != root)) transposed.Add(sn);
                    if (pitches.Count >= 3)                      // son de kit joué comme une mélodie : piste à part dans le .mid
                        mid.Add(new Track { Name = sn, Notes = kv.Value.Select(x => new Note { Time = x.Time, Length = x.Length, Velocity = x.Velocity, Pitch = x.Pitch < 0 ? root : x.Pitch }).ToList() });
                    else gm.Notes.AddRange(kv.Value.Select(x => new Note { Time = x.Time, Length = x.Length, Velocity = x.Velocity, Pitch = 36 + kv.Key }));
                }
                if (drum.Notes.Count > 0) parts.Insert(0, drum);
                if (gm.Notes.Count > 0) mid.Insert(0, gm);
                string stem = Safe(prog + " " + pn), name = stem;
                for (int k = 2; !used.Add(Path.Combine(dir, name)); k++) name = stem + " (" + k + ")";
                File.WriteAllBytes(Path.Combine(midi, name + ".mid"), Smf.Midi(name, bpm, p.Length, mid));
                foreach (var t in parts)                         // un pattern MPC = une piste : le kit, puis un fichier par instrument mélodique
                {
                    string ps = t.Drum ? name : name + " - " + Safe(t.Name), file = ps;
                    for (int k = 2; !t.Drum && !used.Add(Path.Combine(dir, file)); k++) file = ps + " (" + k + ")";
                    file += ".mpcpattern";
                    var data = Smf.Pattern(t.Notes); string own = Path.Combine(dir, file);
                    File.WriteAllBytes(own, data); Written(own); if (!t.Drum) Instruments++;
                    if (!o.NextToKit || kit == null) continue;
                    string dst = Path.Combine(Path.GetDirectoryName(kit.Path), file);
                    Written(dst);
                    if (!File.Exists(dst)) File.WriteAllBytes(dst, data);
                    else if (!string.Equals(Path.GetFullPath(dst), Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase)) Kept++;
                }
                n++; Files_++;
            }
            if (guess) { NoTempo++; notes.Add("unknown tempo, " + o.DefaultBpm.ToString(CultureInfo.InvariantCulture) + " BPM"); }
            if (kit == null) notes.Add(".xpm kit not found, default pads");
            if (transposed.Count > 0) notes.Add("pitch not kept on the pad: " + string.Join(", ", transposed));
            log("OK      " + label + ": " + n + " pattern(s)" + (notes.Count > 0 ? "  [" + string.Join("; ", notes) + "]" : ""));
        }

        static int Key(int sound, int zone) { return sound << 8 | zone; }

        // Note MPC de chaque son (et de chaque tranche) : pad qui porte le même sample, sinon pad de même numéro.
        static Dictionary<int, int> Pads(MxGroup g, Kit kit, List<string> notes)
        {
            var res = new Dictionary<int, int>(); var taken = new HashSet<int>(); var pads = new Dictionary<int, int>();
            var keys = new List<int>();
            for (int k = 0; k < g.Sounds.Count; k++)
                if (!g.Sounds[k].Melodic) for (int z = 0; z < (g.Sounds[k].Sliced ? g.Sounds[k].Zones.Count : 1); z++) keys.Add(Key(k, z));
            if (kit != null)
                foreach (int key in keys)
                {
                    int k = key >> 8; string s = KitIndex.Norm(g.Sounds[k].Zones[key & 255].Sample);
                    var c = kit.Samples.Where(x => !taken.Contains(x.Key) && KitIndex.Norm(x.Value) == s).Select(x => x.Key).OrderBy(x => key == Key(k, 0) && x == k + 1 ? 0 : x).ToList();
                    if (c.Count == 0) c = kit.Samples.Where(x => KitIndex.Norm(x.Value) == s).Select(x => x.Key).OrderBy(x => x).ToList();      // même sample sur deux sons Maschine, un seul pad MPC
                    if (c.Count > 0) { pads[key] = c[0]; taken.Add(c[0]); }
                }
            foreach (int key in keys.Where(x => !pads.ContainsKey(x)))
            {
                int k = key >> 8, p = (key & 255) == 0 ? k + 1 : 17;
                if (taken.Contains(p) || (kit != null && kit.Samples.ContainsKey(p))) { p = kit == null ? 17 : 1; while (taken.Contains(p) || (kit != null && kit.Samples.ContainsKey(p))) p++; }
                if (kit != null && (key & 255) == 0 && g.Patterns.Any(x => x.Notes.ContainsKey(k))) notes.Add("sample missing from the MPC kit: " + g.Sounds[k].Zones[0].Sample + " (pad " + p + ")");
                pads[key] = p; taken.Add(p);
            }
            foreach (var x in pads)
            {
                int n;
                if (kit == null || !kit.PadNote.TryGetValue(x.Value, out n)) n = x.Value <= 16 ? AkaiPads[x.Value - 1] : Math.Min(127, 35 + x.Value);
                res[x.Key] = n;
            }
            return res;
        }
    }
}
