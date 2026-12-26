using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TinyMacro.Core
{
    /// <summary>
    /// Records global mouse and keyboard input using low-level hooks. The hooks live on their own thread
    /// (with its own message loop) that exists only while recording, so a busy UI can never stall system input
    /// and nothing runs while idle.
    /// </summary>
    public sealed class InputRecorder
    {
        readonly Native.HookProc kbProc, msProc; // kept in fields so the GC never frees the delegates
        readonly uint ownPid = (uint)Process.GetCurrentProcess().Id;
        IntPtr kbHook, msHook;
        Thread thread;
        uint threadId;
        Stopwatch sw;
        List<MacroEvent> events;
        volatile int count;
        volatile bool running;
        volatile int[] ignoredKeys = new int[0];
        string startError;

        /// <summary>Skip input that other programs injected (including our own playback). Tests turn this off.</summary>
        public bool IgnoreInjected = true;
        /// <summary>Skip input aimed at this application's own windows.</summary>
        public bool IgnoreOwnWindows = true;
        public bool RecordMouseMoves = true;

        public bool IsRecording { get { return running; } }
        public int EventCount { get { return count; } }
        public long ElapsedMs { get { var s = sw; return s == null ? 0 : s.ElapsedMilliseconds; } }

        public InputRecorder()
        {
            kbProc = KeyboardProc;
            msProc = MouseProc;
        }

        /// <summary>Virtual-key codes that must never be recorded (the app's own hotkeys).</summary>
        public void SetIgnoredKeys(IEnumerable<int> vks) { ignoredKeys = new List<int>(vks).ToArray(); }

        public void Start()
        {
            if (running) return;
            events = new List<MacroEvent>(8192);
            count = 0;
            startError = null;
            var ready = new ManualResetEvent(false);
            thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "TinyMacro.Recorder", Priority = ThreadPriority.AboveNormal };
            thread.Start();
            ready.WaitOne(5000);
            ready.Close();
            if (!running)
                throw new InvalidOperationException(startError ?? "Could not start input recording.");
        }

        /// <summary>Stops recording and returns what was captured (already normalized).</summary>
        public Recording Stop()
        {
            if (!running && thread == null) return new Recording();
            running = false;
            Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (thread != null) thread.Join(3000);
            thread = null;
            var rec = new Recording();
            rec.Created = DateTime.Now;
            rec.Events = events ?? new List<MacroEvent>();
            rec.Normalize();
            return rec;
        }

        void Loop(ManualResetEvent ready)
        {
            try
            {
                Native.MSG m;
                Native.PeekMessage(out m, IntPtr.Zero, 0, 0, 0); // force creation of this thread's message queue
                threadId = Native.GetCurrentThreadId();
                IntPtr mod = Native.GetModuleHandle(null);
                kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, mod, 0);
                if (kbHook == IntPtr.Zero) startError = "Keyboard hook failed (error " + Marshal.GetLastWin32Error() + ")";
                else
                {
                    msHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, mod, 0);
                    if (msHook == IntPtr.Zero) startError = "Mouse hook failed (error " + Marshal.GetLastWin32Error() + ")";
                }
                if (startError != null) { ready.Set(); return; }
                sw = Stopwatch.StartNew();
                running = true;
                ready.Set();
                while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
                {
                    Native.TranslateMessage(ref m);
                    Native.DispatchMessage(ref m);
                }
            }
            catch (Exception ex)
            {
                startError = ex.Message;
                try { ready.Set(); } catch { }
            }
            finally
            {
                running = false;
                if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
                if (msHook != IntPtr.Zero) Native.UnhookWindowsHookEx(msHook);
                kbHook = msHook = IntPtr.Zero;
                if (sw != null) sw.Stop();
            }
        }

        bool IsOwnWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            return pid == ownPid;
        }

        void Add(MacroEvent e)
        {
            e.TimeMs = (int)sw.ElapsedMilliseconds;
            var list = events;
            // Collapse bursts of mouse moves (some mice report at 1000 Hz) into one event per ~8 ms.
            if (e.Type == EventType.MouseMove && list.Count > 0)
            {
                var prev = list[list.Count - 1];
                if (prev.Type == EventType.MouseMove && e.TimeMs - prev.TimeMs < 8)
                {
                    prev.X = e.X; prev.Y = e.Y;
                    return;
                }
            }
            list.Add(e);
            count = list.Count;
        }

        IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && running)
            {
                try
                {
                    var d = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    bool skip = IgnoreInjected && (d.flags & Native.LLMHF_INJECTED) != 0;
                    if (!skip && IgnoreOwnWindows && IsOwnWindow(Native.WindowFromPoint(d.pt))) skip = true;
                    if (!skip)
                    {
                        int msg = wParam.ToInt32();
                        var e = new MacroEvent { X = d.pt.X, Y = d.pt.Y };
                        bool ok = true;
                        switch (msg)
                        {
                            case Native.WM_MOUSEMOVE: e.Type = EventType.MouseMove; ok = RecordMouseMoves; break;
                            case Native.WM_LBUTTONDOWN: e.Type = EventType.MouseDown; e.Button = MouseBtn.Left; break;
                            case Native.WM_LBUTTONUP: e.Type = EventType.MouseUp; e.Button = MouseBtn.Left; break;
                            case Native.WM_RBUTTONDOWN: e.Type = EventType.MouseDown; e.Button = MouseBtn.Right; break;
                            case Native.WM_RBUTTONUP: e.Type = EventType.MouseUp; e.Button = MouseBtn.Right; break;
                            case Native.WM_MBUTTONDOWN: e.Type = EventType.MouseDown; e.Button = MouseBtn.Middle; break;
                            case Native.WM_MBUTTONUP: e.Type = EventType.MouseUp; e.Button = MouseBtn.Middle; break;
                            case Native.WM_MOUSEWHEEL: e.Type = EventType.MouseWheel; e.Wheel = (short)(d.mouseData >> 16); break;
                            default: ok = false; break;
                        }
                        if (ok) Add(e);
                    }
                }
                catch { /* never let an exception escape a hook callback */ }
            }
            return Native.CallNextHookEx(msHook, nCode, wParam, lParam);
        }

        IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && running)
            {
                try
                {
                    var d = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                    bool skip = IgnoreInjected && (d.flags & Native.LLKHF_INJECTED) != 0;
                    if (!skip && Array.IndexOf(ignoredKeys, (int)d.vkCode) >= 0) skip = true;
                    if (!skip && IgnoreOwnWindows && IsOwnWindow(Native.GetForegroundWindow())) skip = true;
                    if (!skip)
                    {
                        Add(new MacroEvent
                        {
                            Type = (d.flags & Native.LLKHF_UP) != 0 ? EventType.KeyUp : EventType.KeyDown,
                            VKey = (int)d.vkCode,
                            Scan = (int)d.scanCode,
                            Extended = (d.flags & Native.LLKHF_EXTENDED) != 0
                        });
                    }
                }
                catch { }
            }
            return Native.CallNextHookEx(kbHook, nCode, wParam, lParam);
        }
    }
}
