using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TinyMacro.Core
{
    public enum EventType { MouseMove, MouseDown, MouseUp, MouseWheel, KeyDown, KeyUp }
    public enum MouseBtn { Left, Right, Middle }

    /// <summary>One recorded input action. TimeMs is the offset from the start of the recording.</summary>
    public sealed class MacroEvent
    {
        public int TimeMs;
        public EventType Type;
        public int X, Y;          // mouse events: absolute screen pixels
        public MouseBtn Button;   // MouseDown / MouseUp
        public int Wheel;         // MouseWheel delta (120 = one notch)
        public int VKey, Scan;    // key events
        public bool Extended;     // key events: extended-key flag
    }

    /// <summary>
    /// A recording and its on-disk format. The format is plain text, one event per line:
    ///   TINYMACRO 1
    ///   created: 2026-12-20T14:03:11
    ///   events: 3
    ///   duration: 1240
    ///   ---
    ///   0 move 100 200
    ///   15 down left 100 200
    ///   80 up left 100 200
    ///   120 wheel -120 100 200
    ///   200 kdown 65 30 0     (vk scan extended)
    ///   260 kup 65 30 0
    /// </summary>
    public sealed class Recording
    {
        public const string Magic = "TINYMACRO";
        public const int Version = 1;

        public string Name = "";
        public DateTime Created = DateTime.Now;
        public List<MacroEvent> Events = new List<MacroEvent>();

        public int DurationMs
        {
            get { return Events.Count == 0 ? 0 : Events[Events.Count - 1].TimeMs; }
        }

        /// <summary>
        /// Removes releases that have no matching press (e.g. the tail of the hotkey used to start recording)
        /// and releases anything still held at the end, so a recording never leaves a key or button stuck.
        /// </summary>
        public void Normalize()
        {
            var keysDown = new Dictionary<int, MacroEvent>();
            var btnsDown = new HashSet<MouseBtn>();
            var clean = new List<MacroEvent>(Events.Count);
            int last = 0;
            foreach (var e in Events)
            {
                switch (e.Type)
                {
                    case EventType.KeyDown: keysDown[e.VKey] = e; break;
                    case EventType.KeyUp:
                        if (!keysDown.ContainsKey(e.VKey)) continue;
                        keysDown.Remove(e.VKey); break;
                    case EventType.MouseDown: btnsDown.Add(e.Button); break;
                    case EventType.MouseUp:
                        if (!btnsDown.Contains(e.Button)) continue;
                        btnsDown.Remove(e.Button); break;
                }
                clean.Add(e);
                last = e.TimeMs;
            }
            foreach (var kv in keysDown)
                clean.Add(new MacroEvent { TimeMs = last, Type = EventType.KeyUp, VKey = kv.Key, Scan = kv.Value.Scan, Extended = kv.Value.Extended });
            MacroEvent lastPos = null;
            for (int i = clean.Count - 1; i >= 0 && lastPos == null; i--)
                if (clean[i].Type != EventType.KeyDown && clean[i].Type != EventType.KeyUp) lastPos = clean[i];
            foreach (var b in btnsDown)
                clean.Add(new MacroEvent { TimeMs = last, Type = EventType.MouseUp, Button = b, X = lastPos == null ? 0 : lastPos.X, Y = lastPos == null ? 0 : lastPos.Y });
            Events = clean;
        }

        static string BtnName(MouseBtn b) { return b == MouseBtn.Left ? "left" : b == MouseBtn.Right ? "right" : "middle"; }

        static MouseBtn ParseBtn(string s)
        {
            switch (s)
            {
                case "left": return MouseBtn.Left;
                case "right": return MouseBtn.Right;
                case "middle": return MouseBtn.Middle;
            }
            throw new FormatException("Unknown mouse button '" + s + "'");
        }

        public void Save(string path)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append(Magic).Append(' ').Append(Version).Append("\r\n");
            sb.Append("created: ").Append(Created.ToString("s", ci)).Append("\r\n");
            sb.Append("events: ").Append(Events.Count.ToString(ci)).Append("\r\n");
            sb.Append("duration: ").Append(DurationMs.ToString(ci)).Append("\r\n");
            sb.Append("---\r\n");
            foreach (var e in Events)
            {
                sb.Append(e.TimeMs.ToString(ci)).Append(' ');
                switch (e.Type)
                {
                    case EventType.MouseMove: sb.Append("move ").Append(e.X).Append(' ').Append(e.Y); break;
                    case EventType.MouseDown: sb.Append("down ").Append(BtnName(e.Button)).Append(' ').Append(e.X).Append(' ').Append(e.Y); break;
                    case EventType.MouseUp: sb.Append("up ").Append(BtnName(e.Button)).Append(' ').Append(e.X).Append(' ').Append(e.Y); break;
                    case EventType.MouseWheel: sb.Append("wheel ").Append(e.Wheel).Append(' ').Append(e.X).Append(' ').Append(e.Y); break;
                    case EventType.KeyDown: sb.Append("kdown ").Append(e.VKey).Append(' ').Append(e.Scan).Append(' ').Append(e.Extended ? 1 : 0); break;
                    case EventType.KeyUp: sb.Append("kup ").Append(e.VKey).Append(' ').Append(e.Scan).Append(' ').Append(e.Extended ? 1 : 0); break;
                }
                sb.Append("\r\n");
            }
            // Write to a temp file then swap, so a crash mid-save never destroys an existing recording.
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        public struct Header { public int Events; public int DurationMs; public DateTime Created; }

        /// <summary>Reads only the header (cheap; used for the recordings list).</summary>
        public static Header ReadHeader(string path)
        {
            var h = new Header();
            using (var r = new StreamReader(path, Encoding.UTF8))
            {
                string line = r.ReadLine();
                if (line == null || !line.StartsWith(Magic)) throw new FormatException("Not a TinyMacro recording");
                while ((line = r.ReadLine()) != null && line != "---")
                    ParseHeaderLine(line, ref h);
            }
            return h;
        }

        static void ParseHeaderLine(string line, ref Header h)
        {
            var ci = CultureInfo.InvariantCulture;
            int i = line.IndexOf(':');
            if (i < 0) return;
            string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
            if (k == "events") int.TryParse(v, NumberStyles.Integer, ci, out h.Events);
            else if (k == "duration") int.TryParse(v, NumberStyles.Integer, ci, out h.DurationMs);
            else if (k == "created") DateTime.TryParse(v, ci, DateTimeStyles.None, out h.Created);
        }

        public static Recording Load(string path)
        {
            var ci = CultureInfo.InvariantCulture;
            var rec = new Recording();
            rec.Name = Path.GetFileNameWithoutExtension(path);
            using (var r = new StreamReader(path, Encoding.UTF8))
            {
                string line = r.ReadLine();
                if (line == null || !line.StartsWith(Magic)) throw new FormatException("Not a TinyMacro recording");
                int ver;
                string[] first = line.Split(' ');
                if (first.Length < 2 || !int.TryParse(first[1], out ver) || ver > Version)
                    throw new FormatException("Unsupported recording version");
                var hdr = new Header();
                while ((line = r.ReadLine()) != null && line != "---") ParseHeaderLine(line, ref hdr);
                if (hdr.Created != default(DateTime)) rec.Created = hdr.Created;
                int lineNo = 0, prevT = 0;
                while ((line = r.ReadLine()) != null)
                {
                    lineNo++;
                    line = line.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    try
                    {
                        string[] p = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        var e = new MacroEvent();
                        e.TimeMs = int.Parse(p[0], ci);
                        if (e.TimeMs < prevT) throw new FormatException("time goes backwards");
                        prevT = e.TimeMs;
                        switch (p[1])
                        {
                            case "move": e.Type = EventType.MouseMove; e.X = int.Parse(p[2], ci); e.Y = int.Parse(p[3], ci); break;
                            case "down": e.Type = EventType.MouseDown; e.Button = ParseBtn(p[2]); e.X = int.Parse(p[3], ci); e.Y = int.Parse(p[4], ci); break;
                            case "up": e.Type = EventType.MouseUp; e.Button = ParseBtn(p[2]); e.X = int.Parse(p[3], ci); e.Y = int.Parse(p[4], ci); break;
                            case "wheel": e.Type = EventType.MouseWheel; e.Wheel = int.Parse(p[2], ci); e.X = int.Parse(p[3], ci); e.Y = int.Parse(p[4], ci); break;
                            case "kdown": e.Type = EventType.KeyDown; e.VKey = int.Parse(p[2], ci); e.Scan = int.Parse(p[3], ci); e.Extended = p[4] == "1"; break;
                            case "kup": e.Type = EventType.KeyUp; e.VKey = int.Parse(p[2], ci); e.Scan = int.Parse(p[3], ci); e.Extended = p[4] == "1"; break;
                            default: throw new FormatException("unknown event '" + p[1] + "'");
                        }
                        rec.Events.Add(e);
                    }
                    catch (Exception ex)
                    {
                        if (ex is FormatException || ex is IndexOutOfRangeException || ex is OverflowException)
                            throw new FormatException("Bad recording: event line " + lineNo + " (" + ex.Message + ")");
                        throw;
                    }
                }
            }
            return rec;
        }
    }
}
