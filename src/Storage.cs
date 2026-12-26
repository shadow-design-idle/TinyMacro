using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TinyMacro.Core
{
    public sealed class RecordingInfo
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public int DurationMs { get; set; }
        public int EventCount { get; set; }
        public DateTime Created { get; set; }
        public string Info
        {
            get
            {
                var t = TimeSpan.FromMilliseconds(DurationMs);
                return string.Format("{0:00}:{1:00}.{2}  \u00B7  {3} events  \u00B7  {4:MMM d, HH:mm}",
                    (int)t.TotalMinutes, t.Seconds, t.Milliseconds / 100, EventCount, Created);
            }
        }
    }

    /// <summary>Recordings folder: %APPDATA%\TinyMacro\Recordings\*.tmr</summary>
    public sealed class RecordingStore
    {
        public const string Ext = ".tmr";
        public readonly string Folder;

        public RecordingStore(string folder)
        {
            Folder = folder;
            Directory.CreateDirectory(Folder);
        }

        public static string AppDataFolder
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyMacro"); }
        }

        public static string SanitizeName(string name)
        {
            if (name == null) name = "";
            var sb = new StringBuilder();
            var bad = System.IO.Path.GetInvalidFileNameChars();
            foreach (char c in name.Trim()) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            string s = sb.ToString().Trim().TrimEnd('.');
            return s.Length > 80 ? s.Substring(0, 80) : s;
        }

        string PathFor(string name) { return System.IO.Path.Combine(Folder, name + Ext); }

        /// <summary>Returns a name that does not collide with an existing recording ("Name", "Name (2)", ...).</summary>
        public string UniqueName(string wanted)
        {
            string baseName = SanitizeName(wanted);
            if (baseName.Length == 0) baseName = "Recording";
            string name = baseName;
            for (int i = 2; File.Exists(PathFor(name)); i++) name = baseName + " (" + i + ")";
            return name;
        }

        public List<RecordingInfo> List()
        {
            var list = new List<RecordingInfo>();
            foreach (string f in Directory.GetFiles(Folder, "*" + Ext))
            {
                try
                {
                    var h = Recording.ReadHeader(f);
                    list.Add(new RecordingInfo
                    {
                        Name = System.IO.Path.GetFileNameWithoutExtension(f),
                        Path = f,
                        DurationMs = h.DurationMs,
                        EventCount = h.Events,
                        Created = h.Created != default(DateTime) ? h.Created : File.GetLastWriteTime(f)
                    });
                }
                catch { /* skip unreadable / foreign files */ }
            }
            list.Sort((a, b) => b.Created.CompareTo(a.Created));
            return list;
        }

        public RecordingInfo SaveNew(Recording rec, string wantedName)
        {
            string name = UniqueName(wantedName);
            string path = PathFor(name);
            rec.Name = name;
            rec.Save(path);
            return new RecordingInfo { Name = name, Path = path, DurationMs = rec.DurationMs, EventCount = rec.Events.Count, Created = rec.Created };
        }

        public string Rename(RecordingInfo info, string newName)
        {
            string clean = SanitizeName(newName);
            if (clean.Length == 0) throw new ArgumentException("The name cannot be empty.");
            if (string.Equals(clean, info.Name, StringComparison.OrdinalIgnoreCase) && clean == info.Name) return info.Name;
            string target = PathFor(clean);
            bool caseOnly = string.Equals(clean, info.Name, StringComparison.OrdinalIgnoreCase);
            if (File.Exists(target) && !caseOnly) throw new IOException("A recording named \"" + clean + "\" already exists.");
            File.Move(info.Path, target);
            return clean;
        }

        public void Delete(RecordingInfo info) { File.Delete(info.Path); }

        public void Export(RecordingInfo info, string destination) { File.Copy(info.Path, destination, true); }

        /// <summary>Validates and copies an external file into the library.</summary>
        public RecordingInfo Import(string source)
        {
            var rec = Recording.Load(source); // throws FormatException if it is not a valid recording
            string name = UniqueName(System.IO.Path.GetFileNameWithoutExtension(source));
            string path = PathFor(name);
            rec.Save(path);
            return new RecordingInfo { Name = name, Path = path, DurationMs = rec.DurationMs, EventCount = rec.Events.Count, Created = rec.Created };
        }
    }

    /// <summary>Simple key=value settings file.</summary>
    public sealed class Settings
    {
        public Hotkey HkRecord = new Hotkey(0, 0x77);     // F8
        public Hotkey HkPlay = new Hotkey(0, 0x78);       // F9
        public Hotkey HkPause = new Hotkey(0, 0x79);      // F10
        public Hotkey HkEmergency = new Hotkey(0, 0x13);  // Pause/Break (F12 is reserved by Windows for debuggers and can't be registered)
        public double Speed = 1.0;
        public bool LoopForever = false;
        public int Repetitions = 1;
        public bool AlwaysOnTop = false;
        public bool MinimizeToTray = true;
        public bool MinimizeOnStart = true;
        public bool RecordMouseMoves = true;
        public bool RequireTargetFocus = false;
        public int StartDelaySec = 2;
        public int LoopDelayMs = 0;
        public string LastRecording = "";

        public static Settings Load(string path)
        {
            var s = new Settings();
            if (!File.Exists(path)) return s;
            try
            {
                var ci = CultureInfo.InvariantCulture;
                foreach (string line in File.ReadAllLines(path))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    int n; double d;
                    switch (k)
                    {
                        case "hkRecord": s.HkRecord = Hotkey.Parse(v, s.HkRecord); break;
                        case "hkPlay": s.HkPlay = Hotkey.Parse(v, s.HkPlay); break;
                        case "hkPause": s.HkPause = Hotkey.Parse(v, s.HkPause); break;
                        case "hkEmergency": s.HkEmergency = Hotkey.Parse(v, s.HkEmergency); break;
                        case "speed": if (double.TryParse(v, NumberStyles.Float, ci, out d) && d > 0) s.Speed = d; break;
                        case "loopForever": s.LoopForever = v == "1"; break;
                        case "repetitions": if (int.TryParse(v, out n)) s.Repetitions = Math.Max(1, Math.Min(1000000, n)); break;
                        case "alwaysOnTop": s.AlwaysOnTop = v == "1"; break;
                        case "minimizeToTray": s.MinimizeToTray = v == "1"; break;
                        case "minimizeOnStart": s.MinimizeOnStart = v == "1"; break;
                        case "recordMouseMoves": s.RecordMouseMoves = v == "1"; break;
                        case "requireTargetFocus": s.RequireTargetFocus = v == "1"; break;
                        case "startDelaySec": if (int.TryParse(v, out n)) s.StartDelaySec = Math.Max(0, Math.Min(60, n)); break;
                        case "loopDelayMs": if (int.TryParse(v, out n)) s.LoopDelayMs = Math.Max(0, Math.Min(3600000, n)); break;
                        case "lastRecording": s.LastRecording = v; break;
                    }
                }
            }
            catch { /* corrupt settings: fall back to defaults */ }
            return s;
        }

        public void Save(string path)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("hkRecord=" + HkRecord.Serialize());
            sb.AppendLine("hkPlay=" + HkPlay.Serialize());
            sb.AppendLine("hkPause=" + HkPause.Serialize());
            sb.AppendLine("hkEmergency=" + HkEmergency.Serialize());
            sb.AppendLine("speed=" + Speed.ToString(ci));
            sb.AppendLine("loopForever=" + (LoopForever ? 1 : 0));
            sb.AppendLine("repetitions=" + Repetitions);
            sb.AppendLine("alwaysOnTop=" + (AlwaysOnTop ? 1 : 0));
            sb.AppendLine("minimizeToTray=" + (MinimizeToTray ? 1 : 0));
            sb.AppendLine("minimizeOnStart=" + (MinimizeOnStart ? 1 : 0));
            sb.AppendLine("recordMouseMoves=" + (RecordMouseMoves ? 1 : 0));
            sb.AppendLine("requireTargetFocus=" + (RequireTargetFocus ? 1 : 0));
            sb.AppendLine("startDelaySec=" + StartDelaySec);
            sb.AppendLine("loopDelayMs=" + LoopDelayMs);
            sb.AppendLine("lastRecording=" + LastRecording);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    internal static class Log
    {
        public static void Error(string where, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(RecordingStore.AppDataFolder);
                string p = System.IO.Path.Combine(RecordingStore.AppDataFolder, "error.log");
                if (File.Exists(p) && new FileInfo(p).Length > 256 * 1024) File.Delete(p);
                File.AppendAllText(p, DateTime.Now.ToString("s") + " [" + where + "] " + ex + "\r\n");
            }
            catch { }
        }
    }
}
