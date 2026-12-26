using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using TinyMacro.Core;

// Console test runner for the core modules. Uses the REAL Windows input APIs where it can do so safely
// (mouse moves, F13-F24 keys, a throw-away test window for clicks). Run: build.ps1 -Test
static class CoreTests
{
    static int passed, failed;

    static void Check(string name, bool ok, string detail)
    {
        if (ok) { passed++; Console.WriteLine("  PASS  " + name); }
        else { failed++; Console.WriteLine("  FAIL  " + name + "  -> " + detail); }
    }

    /// <summary>Sink that records what the player sends, with timestamps.</summary>
    class FakeSink : IInputSink
    {
        public readonly List<string> Log = new List<string>();
        public readonly List<double> Times = new List<double>();
        readonly Stopwatch sw = Stopwatch.StartNew();
        void Add(string s) { lock (Log) { Log.Add(s); Times.Add(sw.Elapsed.TotalMilliseconds); } }
        public void MouseMove(int x, int y) { Add("move " + x + "," + y); }
        public void MouseButton(MouseBtn b, bool d, int x, int y) { Add((d ? "down " : "up ") + b); }
        public void MouseWheel(int dl, int x, int y) { Add("wheel " + dl); }
        public void Key(int vk, int s, bool e, bool d) { Add((d ? "kdown " : "kup ") + vk); }
        public int Count { get { lock (Log) return Log.Count; } }
    }

    static Recording Rec(params MacroEvent[] ev)
    {
        var r = new Recording();
        r.Events.AddRange(ev);
        return r;
    }
    static MacroEvent Mv(int t, int x, int y) { return new MacroEvent { TimeMs = t, Type = EventType.MouseMove, X = x, Y = y }; }
    static MacroEvent Kd(int t, int vk) { return new MacroEvent { TimeMs = t, Type = EventType.KeyDown, VKey = vk, Scan = 0 }; }
    static MacroEvent Ku(int t, int vk) { return new MacroEvent { TimeMs = t, Type = EventType.KeyUp, VKey = vk, Scan = 0 }; }

    static bool WaitFinished(MacroPlayer p, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (p.IsActive && sw.ElapsedMilliseconds < timeoutMs) Thread.Sleep(5);
        return !p.IsActive;
    }

    [STAThread]
    static int Main()
    {
        Console.WriteLine("== Format & storage ==");
        TestFormat();
        TestStore();
        Console.WriteLine("== Player (timing, speed, loop, pause, stop) ==");
        TestPlayerTiming();
        TestPlayerLoopAndSpeed();
        TestPauseResume();
        TestStopReleasesAndHalts();
        Console.WriteLine("== Real input (SendInput / hooks / hotkeys) ==");
        TestRealMouse();
        TestRoundTrip();
        TestRecorderFilters();
        TestHotkeys();
        TestClicksOnWindow();
        Console.WriteLine();
        Console.WriteLine("Passed: " + passed + "   Failed: " + failed);
        return failed == 0 ? 0 : 1;
    }

    static void TestFormat()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tm_fmt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var r = Rec(Mv(0, 10, 20),
                new MacroEvent { TimeMs = 15, Type = EventType.MouseDown, Button = MouseBtn.Right, X = 10, Y = 20 },
                new MacroEvent { TimeMs = 30, Type = EventType.MouseUp, Button = MouseBtn.Right, X = 10, Y = 20 },
                new MacroEvent { TimeMs = 40, Type = EventType.MouseWheel, Wheel = -120, X = 10, Y = 20 },
                new MacroEvent { TimeMs = 50, Type = EventType.KeyDown, VKey = 65, Scan = 30, Extended = true },
                new MacroEvent { TimeMs = 70, Type = EventType.KeyUp, VKey = 65, Scan = 30, Extended = true });
            string p = Path.Combine(dir, "a.tmr");
            r.Save(p);
            var l = Recording.Load(p);
            bool same = l.Events.Count == r.Events.Count;
            for (int i = 0; same && i < r.Events.Count; i++)
            {
                var a = r.Events[i]; var b = l.Events[i];
                same = a.TimeMs == b.TimeMs && a.Type == b.Type && a.X == b.X && a.Y == b.Y && a.Button == b.Button &&
                       a.Wheel == b.Wheel && a.VKey == b.VKey && a.Scan == b.Scan && a.Extended == b.Extended;
            }
            Check("save/load round-trip preserves every field", same, "mismatch");
            Check("file is readable text", File.ReadAllText(p).Contains("15 down right 10 20"), File.ReadAllText(p));
            var h = Recording.ReadHeader(p);
            Check("header (events/duration) readable without parsing body", h.Events == 6 && h.DurationMs == 70, h.Events + "/" + h.DurationMs);

            File.WriteAllText(Path.Combine(dir, "bad.tmr"), "TINYMACRO 1\r\n---\r\n0 explode 1 2\r\n");
            bool threw = false;
            try { Recording.Load(Path.Combine(dir, "bad.tmr")); } catch (FormatException) { threw = true; }
            Check("corrupt file is rejected with FormatException", threw, "no exception");
            File.WriteAllText(Path.Combine(dir, "bad2.tmr"), "hello world");
            threw = false;
            try { Recording.Load(Path.Combine(dir, "bad2.tmr")); } catch (FormatException) { threw = true; }
            Check("non-recording file is rejected", threw, "no exception");

            // Normalize: orphan release dropped, unreleased press gets a release
            var n = Rec(Ku(0, 119), Kd(10, 16), Mv(20, 5, 5),
                new MacroEvent { TimeMs = 30, Type = EventType.MouseDown, Button = MouseBtn.Left, X = 5, Y = 5 });
            n.Normalize();
            bool noOrphan = n.Events[0].Type != EventType.KeyUp;
            int kups = 0, mups = 0;
            foreach (var e in n.Events) { if (e.Type == EventType.KeyUp) kups++; if (e.Type == EventType.MouseUp) mups++; }
            Check("Normalize drops orphan key-up", noOrphan, "first=" + n.Events[0].Type);
            Check("Normalize releases still-held key and button", kups == 1 && mups == 1, kups + "/" + mups);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static void TestStore()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tm_store_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RecordingStore(dir);
            var r = Rec(Mv(0, 1, 1), Mv(500, 2, 2));
            var a = store.SaveNew(r, "My macro");
            var b = store.SaveNew(r, "My macro");
            Check("duplicate names get a suffix", a.Name == "My macro" && b.Name == "My macro (2)", a.Name + " / " + b.Name);
            Check("list returns saved recordings", store.List().Count == 2 && store.List()[0].DurationMs == 500, "count " + store.List().Count);
            string nn = store.Rename(a, "Farm: run?1");
            Check("rename sanitizes illegal characters", nn == "Farm_ run_1" && File.Exists(Path.Combine(dir, nn + ".tmr")), nn);
            bool threw = false;
            try { store.Rename(b, "Farm_ run_1"); } catch (IOException) { threw = true; }
            Check("rename refuses to overwrite", threw, "no exception");
            string ex = Path.Combine(dir, "exported.txt");
            store.Export(b, ex);
            var imp = store.Import(ex);
            Check("export then import works", imp.EventCount == 2 && store.List().Count == 3, "count " + store.List().Count);
            store.Delete(b);
            Check("delete removes the file", store.List().Count == 2, "count " + store.List().Count);
            File.WriteAllText(Path.Combine(dir, "junk.tmr"), "not a recording");
            Check("junk files are skipped in the list", store.List().Count == 2, "count " + store.List().Count);
            threw = false;
            try { store.Import(Path.Combine(dir, "junk.tmr")); } catch (FormatException) { threw = true; }
            Check("importing junk is rejected", threw, "no exception");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static void TestPlayerTiming()
    {
        var sink = new FakeSink();
        var p = new MacroPlayer(sink);
        var r = Rec(Mv(0, 1, 1), Mv(100, 2, 2), Mv(250, 3, 3), Mv(251, 4, 4), Mv(600, 5, 5));
        p.Play(r);
        bool done = WaitFinished(p, 3000);
        Check("playback finishes", done, "still active");
        double worst = 0;
        int[] want = { 0, 100, 250, 251, 600 };
        for (int i = 0; i < want.Length && i < sink.Times.Count; i++)
            worst = Math.Max(worst, Math.Abs((sink.Times[i] - sink.Times[0]) - want[i]));
        Check("timing preserved within 5 ms (worst " + worst.ToString("0.0") + " ms)", sink.Count == 5 && worst < 5, "count=" + sink.Count);
    }

    static void TestPlayerLoopAndSpeed()
    {
        var r = Rec(Mv(0, 1, 1), Mv(200, 2, 2));
        foreach (double sp in new[] { 0.5, 2.0, 5.0 })
        {
            var sink = new FakeSink();
            var p = new MacroPlayer(sink) { Repetitions = 3 };
            p.Speed = sp;
            p.Play(r);
            WaitFinished(p, 5000);
            // 3 reps, each: event at 0 and +200/sp. Reps back-to-back: starts at 0, 200/sp, 2*(200/sp)
            double expectSpan = 200.0 / sp * 3 - 200.0 / sp + 200.0 / sp; // time of last event relative to first
            double span = sink.Times[sink.Count - 1] - sink.Times[0];
            Check("speed " + sp + "x, 3 repetitions: 6 events, span " + span.ToString("0") + " ms (expected " + expectSpan.ToString("0") + ")",
                sink.Count == 6 && Math.Abs(span - expectSpan) < 12, "count=" + sink.Count);
        }
        var s2 = new FakeSink();
        var inf = new MacroPlayer(s2) { Repetitions = 0 };
        inf.Play(Rec(Mv(0, 1, 1), Mv(20, 2, 2)));
        Thread.Sleep(400);
        int mid = s2.Count;
        inf.Stop(true);
        Check("infinite loop keeps running (" + mid + " events in 400 ms) and stops on request", mid > 10 && !inf.IsActive, "mid=" + mid);
        var s3 = new FakeSink();
        var d = new MacroPlayer(s3) { Repetitions = 2, LoopDelayMs = 300 };
        d.Play(Rec(Mv(0, 1, 1)));
        WaitFinished(d, 3000);
        double gap = s3.Times[1] - s3.Times[0];
        Check("loop delay honoured (" + gap.ToString("0") + " ms)", Math.Abs(gap - 300) < 12 && s3.Count == 2, "count=" + s3.Count);
    }

    static void TestPauseResume()
    {
        var sink = new FakeSink();
        var p = new MacroPlayer(sink);
        p.Play(Rec(Mv(0, 1, 1), Mv(300, 2, 2), Mv(600, 3, 3)));
        Thread.Sleep(150);
        p.Pause();
        Thread.Sleep(50);
        int atPause = sink.Count;
        var st = p.State;
        Thread.Sleep(700);
        Check("pause halts output (state " + st + ")", sink.Count == atPause && st == PlayState.Paused, "count " + atPause + "->" + sink.Count);
        double resumedAt = 0;
        p.Resume();
        resumedAt = sink.Times.Count > 0 ? 0 : 0;
        var sw = Stopwatch.StartNew();
        WaitFinished(p, 3000);
        double total = sw.Elapsed.TotalMilliseconds;
        // 150ms played before pause (event@300 pending) -> remaining 450ms of timeline after resume
        Check("resume continues the remaining timeline (" + total.ToString("0") + " ms, expect ~450)", sink.Count == 3 && total > 400 && total < 520, "count=" + sink.Count);
    }

    static void TestStopReleasesAndHalts()
    {
        var sink = new FakeSink();
        var p = new MacroPlayer(sink);
        p.Play(Rec(Kd(0, 0x41),
            new MacroEvent { TimeMs = 0, Type = EventType.MouseDown, Button = MouseBtn.Left },
            Mv(100, 1, 1), Mv(200, 2, 2), Ku(5000, 0x41)));
        Thread.Sleep(120);
        var sw = Stopwatch.StartNew();
        p.Stop(true);
        double ms = sw.Elapsed.TotalMilliseconds;
        int countAfterStop = sink.Count;
        Thread.Sleep(300);
        Check("emergency stop returns quickly (" + ms.ToString("0") + " ms) and nothing is sent afterwards",
            ms < 100 && sink.Count == countAfterStop && !p.IsActive, "ms=" + ms + " " + sink.Count + "/" + countAfterStop);
        bool kup = sink.Log.Contains("kup 65"), mup = sink.Log.Contains("up Left");
        Check("held key and mouse button are released on stop", kup && mup, string.Join(" | ", sink.Log.ToArray()));
        // can play again after an emergency stop
        p.Play(Rec(Mv(0, 1, 1)));
        Check("player is reusable after stop", WaitFinished(p, 2000), "stuck");
    }

    static void TestRealMouse()
    {
        var sink = new SendInputSink();
        var p = new MacroPlayer(sink);
        var saved = Cursor.Position;
        var pts = new[] { new Point(100, 100), new Point(640, 480), new Point(300, 700), new Point(1000, 200) };
        var ok = true; string detail = "";
        foreach (var pt in pts)
        {
            p.Play(Rec(Mv(0, pt.X, pt.Y)));
            WaitFinished(p, 2000);
            Thread.Sleep(20);
            var now = Cursor.Position;
            if (Math.Abs(now.X - pt.X) > 1 || Math.Abs(now.Y - pt.Y) > 1) { ok = false; detail += "(" + pt + " -> " + now + ") "; }
        }
        Cursor.Position = saved;
        Check("SendInput moves the real cursor to recorded coordinates (+/-1 px)", ok, detail);
    }

    static void TestRoundTrip()
    {
        var rec = new InputRecorder { IgnoreInjected = false, IgnoreOwnWindows = false };
        var saved = Cursor.Position;
        rec.Start();
        var src = Rec(Mv(0, 200, 200), Mv(60, 300, 260), Mv(120, 420, 330), Kd(150, 0x7C), Kd(200, 0x7D), Ku(300, 0x7D), Ku(350, 0x7C), Mv(450, 500, 400));
        var p = new MacroPlayer(new SendInputSink());
        p.Play(src);
        WaitFinished(p, 3000);
        Thread.Sleep(100);
        var got = rec.Stop();
        Cursor.Position = saved;
        var keys = new List<string>();
        foreach (var e in got.Events) if (e.Type == EventType.KeyDown || e.Type == EventType.KeyUp) keys.Add((e.Type == EventType.KeyDown ? "d" : "u") + e.VKey);
        Check("recorder captured keyboard order from real injected input (" + string.Join(",", keys.ToArray()) + ")",
            string.Join(",", keys.ToArray()) == "d124,d125,u125,u124", "got " + string.Join(",", keys.ToArray()));
        bool last = false;
        foreach (var e in got.Events) if (e.Type == EventType.MouseMove && Math.Abs(e.X - 500) <= 1 && Math.Abs(e.Y - 400) <= 1) last = true;
        Check("recorder captured mouse positions (" + got.Events.Count + " events)", last, "no move to 500,400");
        double dKey1 = 0, dKey2 = 0;
        foreach (var e in got.Events) { if (e.Type == EventType.KeyDown && e.VKey == 0x7C) dKey1 = e.TimeMs; if (e.Type == EventType.KeyUp && e.VKey == 0x7C) dKey2 = e.TimeMs; }
        Check("recorded timing matches original (key held " + (dKey2 - dKey1) + " ms, expect 200)", Math.Abs((dKey2 - dKey1) - 200) < 25, "held " + (dKey2 - dKey1));
    }

    static void TestRecorderFilters()
    {
        // 1) the app's own hotkey vkeys are never recorded
        var rec = new InputRecorder { IgnoreInjected = false, IgnoreOwnWindows = false };
        rec.SetIgnoredKeys(new[] { 0x7E }); // F15 is "a hotkey"
        rec.Start();
        var p = new MacroPlayer(new SendInputSink());
        p.Play(Rec(Kd(0, 0x7E), Ku(30, 0x7E), Kd(60, 0x7F), Ku(90, 0x7F)));
        WaitFinished(p, 2000); Thread.Sleep(80);
        var got = rec.Stop();
        bool hasF15 = false, hasF16 = false;
        foreach (var e in got.Events) { if (e.VKey == 0x7E) hasF15 = true; if (e.VKey == 0x7F) hasF16 = true; }
        Check("hotkey keys are excluded from recordings", !hasF15 && hasF16, "F15=" + hasF15 + " F16=" + hasF16);

        // 2) the recorder ignores injected input (so playback is never re-recorded) by default
        var rec2 = new InputRecorder();
        rec2.Start();
        p.Play(Rec(Kd(0, 0x7F), Ku(30, 0x7F)));
        WaitFinished(p, 2000); Thread.Sleep(80);
        var got2 = rec2.Stop();
        Check("injected input is ignored by default", got2.Events.Count == 0, "captured " + got2.Events.Count);

        // 3) start/stop repeatedly leaves no hooks or threads behind and does not throw
        bool ok = true;
        try { for (int i = 0; i < 5; i++) { var r = new InputRecorder(); r.Start(); r.Stop(); } } catch (Exception ex) { ok = false; Console.WriteLine(ex); }
        Check("start/stop recorder 5x cleanly", ok, "threw");
    }

    static void TestHotkeys()
    {
        using (var hk = new HotkeyManager())
        {
            var got = new List<HotkeyAction>();
            hk.Pressed += a => { lock (got) got.Add(a); };
            bool r1 = hk.Register(HotkeyAction.Emergency, new Hotkey(Native.MOD_CONTROL | Native.MOD_ALT, 0x7C));   // Ctrl+Alt+F13
            bool r2 = hk.Register(HotkeyAction.Record, new Hotkey(0, 0x7D));                                        // F14
            Check("hotkeys register", r1 && r2, r1 + "/" + r2);
            var p = new MacroPlayer(new SendInputSink());
            p.Play(Rec(Kd(0, 0x11), Kd(10, 0x12), Kd(20, 0x7C), Ku(60, 0x7C), Ku(70, 0x12), Ku(80, 0x11), Kd(100, 0x7D), Ku(140, 0x7D)));
            WaitFinished(p, 2000); Thread.Sleep(150);
            lock (got)
                Check("global hotkeys fire (got " + string.Join(",", got.ConvertAll(a => a.ToString()).ToArray()) + ")",
                    got.Contains(HotkeyAction.Emergency) && got.Contains(HotkeyAction.Record), "none/partial");
            bool dup = hk.Register(HotkeyAction.Play, new Hotkey(0, 0x7D)); // F14 already registered
            Check("registering an already-taken key reports failure", !dup, "returned true");
            hk.UnregisterAll();
            got.Clear();
            p.Play(Rec(Kd(0, 0x7D), Ku(40, 0x7D)));
            WaitFinished(p, 2000); Thread.Sleep(100);
            Check("unregistered hotkeys no longer fire", got.Count == 0, "got " + got.Count);
        }
    }

    static void TestClicksOnWindow()
    {
        var events = new List<string>();
        Form f = null;
        var ready = new ManualResetEvent(false);
        var t = new Thread(() =>
        {
            f = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(150, 150), Size = new Size(400, 300), TopMost = true, FormBorderStyle = FormBorderStyle.None };
            f.MouseDown += (s, e) => { lock (events) events.Add("down " + e.Button); };
            f.MouseUp += (s, e) => { lock (events) events.Add("up " + e.Button); };
            f.MouseWheel += (s, e) => { lock (events) events.Add("wheel " + e.Delta); };
            f.Shown += (s, e) => ready.Set();
            Application.Run(f);
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.WaitOne(5000);
        Thread.Sleep(300);
        var saved = Cursor.Position;
        var seq = Rec(Mv(0, 300, 250),
            new MacroEvent { TimeMs = 30, Type = EventType.MouseDown, Button = MouseBtn.Left, X = 300, Y = 250 },
            new MacroEvent { TimeMs = 60, Type = EventType.MouseUp, Button = MouseBtn.Left, X = 300, Y = 250 },
            new MacroEvent { TimeMs = 90, Type = EventType.MouseDown, Button = MouseBtn.Right, X = 320, Y = 260 },
            new MacroEvent { TimeMs = 120, Type = EventType.MouseUp, Button = MouseBtn.Right, X = 320, Y = 260 },
            new MacroEvent { TimeMs = 150, Type = EventType.MouseDown, Button = MouseBtn.Middle, X = 340, Y = 270 },
            new MacroEvent { TimeMs = 180, Type = EventType.MouseUp, Button = MouseBtn.Middle, X = 340, Y = 270 },
            new MacroEvent { TimeMs = 210, Type = EventType.MouseWheel, Wheel = -120, X = 340, Y = 270 });
        var p = new MacroPlayer(new SendInputSink());
        try { f.Invoke(new Action(() => { f.Activate(); f.BringToFront(); Native.SetForegroundWindow(f.Handle); })); } catch { }
        Thread.Sleep(300);
        {
            // Safety: only send clicks if our test window really is what's under the cursor; never click someone else's window.
            var under = Native.WindowFromPoint(new Native.POINT { X = 340, Y = 270 });
            if (under != f.Handle)
            {
                try { f.Invoke(new Action(() => f.Close())); } catch { }
                Console.WriteLine("  SKIP  click/wheel delivery test: another window covers the test window (not clicking it)");
                return;
            }
        }
        string diag = "";
        try { diag = "form=" + f.Bounds + " visible=" + f.Visible + " cursorAfterMove-pending"; } catch { }
        p.Play(seq);
        WaitFinished(p, 2000);
        Thread.Sleep(250);
        {
            var hw = Native.WindowFromPoint(new Native.POINT { X = 340, Y = 270 });
            var sb = new System.Text.StringBuilder(256); Native.GetWindowText(hw, sb, 256);
            uint wp; Native.GetWindowThreadProcessId(hw, out wp);
            diag += " hwndAtPoint=" + hw + " title='" + sb + "' pid=" + wp + " me=" + Process.GetCurrentProcess().Id + " formHandle=" + f.Handle;
        }
        Console.WriteLine("    diag: " + diag + " cursor=" + Cursor.Position + " err=" + p.LastError);
        Cursor.Position = saved;
        string all; lock (events) all = string.Join(",", events.ToArray());
        try { f.Invoke(new Action(() => f.Close())); } catch { }
        Check("left/right/middle clicks and wheel delivered to a real window (" + all + ")",
            all == "down Left,up Left,down Right,up Right,down Middle,up Middle,wheel -120", all);
    }
}
