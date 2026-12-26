using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace TinyMacro.Core
{
    public enum PlayState { Idle, Playing, Paused, WaitingForTarget }
    public enum PlayEnd { Completed, Stopped, Error }

    /// <summary>
    /// Plays a recording on a dedicated thread. Timing is driven by a stopwatch that is halted while paused,
    /// so pausing never makes events "catch up" in a burst. Stop() is safe to call from any thread at any time
    /// and guarantees that no further input is sent after it returns control to the caller's next statement
    /// (the player checks the stop flag immediately before every send).
    /// </summary>
    public sealed class MacroPlayer
    {
        readonly IInputSink sink;
        readonly object gate = new object();
        readonly ManualResetEventSlim wake = new ManualResetEventSlim(false);
        readonly Stopwatch clock = new Stopwatch();   // play time; stopped while paused / waiting
        Thread thread;
        volatile bool stopFlag, pauseFlag;
        volatile int state;                            // PlayState
        volatile int currentRep;
        double speed = 1.0;

        // Input currently held down by playback; released on stop/pause so nothing is ever left stuck.
        readonly Dictionary<int, MacroEvent> heldKeys = new Dictionary<int, MacroEvent>();
        readonly Dictionary<MouseBtn, MacroEvent> heldButtons = new Dictionary<MouseBtn, MacroEvent>();

        // Settings (set before Play)
        public int Repetitions = 1;            // 0 = loop forever
        public int LoopDelayMs = 0;
        public IntPtr TargetWindow = IntPtr.Zero;
        public bool RequireTargetFocus = false;

        public PlayState State { get { return (PlayState)state; } }
        public bool IsActive { get { return State != PlayState.Idle; } }
        public int CurrentRep { get { return currentRep; } }
        public long ElapsedMs { get { return clock.ElapsedMilliseconds; } }
        public string LastError { get; private set; }
        public double Speed
        {
            get { lock (gate) return speed; }
            set { lock (gate) speed = Math.Max(0.05, Math.Min(100.0, value)); }
        }

        /// <summary>Raised on the player thread when playback ends for any reason.</summary>
        public event Action<PlayEnd> Finished;
        /// <summary>Raised on the player thread when State changes.</summary>
        public event Action StateChanged;

        public MacroPlayer(IInputSink sink) { this.sink = sink; }

        public void Play(Recording rec)
        {
            if (rec == null || rec.Events.Count == 0) throw new InvalidOperationException("Nothing to play.");
            lock (gate)
            {
                if (thread != null && thread.IsAlive) throw new InvalidOperationException("Already playing.");
                stopFlag = false; pauseFlag = false; wake.Reset();
                LastError = null; currentRep = 0;
                clock.Reset();
                SetState(PlayState.Playing);
                var events = rec.Events;
                thread = new Thread(() => Run(events)) { IsBackground = true, Name = "TinyMacro.Player", Priority = ThreadPriority.AboveNormal };
                thread.Start();
            }
        }

        public void Pause()
        {
            if (State == PlayState.Idle) return;
            pauseFlag = true; wake.Set();
        }

        public void Resume()
        {
            pauseFlag = false; wake.Set();
        }

        /// <summary>Immediate stop. Optionally blocks until the player thread has released all held input.</summary>
        public void Stop(bool wait)
        {
            stopFlag = true; pauseFlag = false; wake.Set();
            var t = thread;
            if (wait && t != null && t.IsAlive && Thread.CurrentThread != t) t.Join(1500);
        }

        void SetState(PlayState s)
        {
            if (state == (int)s) return;
            state = (int)s;
            var h = StateChanged;
            if (h != null) try { h(); } catch { }
        }

        void Run(List<MacroEvent> events)
        {
            PlayEnd end = PlayEnd.Completed;
            Native.timeBeginPeriod(1);
            try
            {
                clock.Start();
                int reps = Repetitions;
                for (int rep = 1; reps == 0 || rep <= reps; rep++)
                {
                    currentRep = rep;
                    double due = clock.Elapsed.TotalMilliseconds;
                    int prev = 0;
                    for (int i = 0; i < events.Count; i++)
                    {
                        var e = events[i];
                        due += (e.TimeMs - prev) / Speed;
                        prev = e.TimeMs;
                        if (!WaitUntil(ref due) || !EnsureTarget(ref due)) { end = PlayEnd.Stopped; return; }
                        if (stopFlag) { end = PlayEnd.Stopped; return; }
                        Send(e);
                    }
                    if (reps != 0 && rep >= reps) break;
                    if (LoopDelayMs > 0)
                    {
                        due += LoopDelayMs;
                        if (!WaitUntil(ref due)) { end = PlayEnd.Stopped; return; }
                    }
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                end = PlayEnd.Error;
            }
            finally
            {
                try { ReleaseHeld(); } catch { }
                Native.timeEndPeriod(1);
                clock.Stop();
                SetState(PlayState.Idle);
                var h = Finished;
                if (h != null) try { h(end); } catch { }
            }
        }

        /// <summary>Waits until the play clock reaches <paramref name="due"/>. Returns false if stopped.</summary>
        bool WaitUntil(ref double due)
        {
            while (true)
            {
                if (stopFlag) return false;
                if (pauseFlag) { if (!HandlePause()) return false; continue; }
                double rem = due - clock.Elapsed.TotalMilliseconds;
                if (rem <= 0) return true;
                if (rem > 2.5)
                {
                    wake.Wait((int)Math.Min(rem - 1.5, 250));
                    wake.Reset();
                }
                else
                {
                    Thread.SpinWait(200);   // sub-2ms precision without burning a core for long
                }
            }
        }

        bool HandlePause()
        {
            clock.Stop();
            var snapKeys = new List<MacroEvent>(heldKeys.Values);
            var snapBtns = new List<MacroEvent>(heldButtons.Values);
            ReleaseHeld();
            SetState(PlayState.Paused);
            while (pauseFlag && !stopFlag)
            {
                wake.Wait(250);
                wake.Reset();
            }
            if (stopFlag) return false;
            // Resume: put back whatever was held when we paused.
            foreach (var k in snapKeys) Send(k);
            foreach (var b in snapBtns) Send(b);
            clock.Start();
            SetState(PlayState.Playing);
            return true;
        }

        /// <summary>If a target window is configured, bring it forward / wait for it before sending input.</summary>
        bool EnsureTarget(ref double due)
        {
            if (TargetWindow == IntPtr.Zero) return true;
            if (!Native.IsWindow(TargetWindow)) { LastError = "The target window was closed."; throw new InvalidOperationException(LastError); }
            if (!RequireTargetFocus || Native.GetForegroundWindow() == TargetWindow) return true;
            clock.Stop();
            var snapKeys = new List<MacroEvent>(heldKeys.Values);
            var snapBtns = new List<MacroEvent>(heldButtons.Values);
            ReleaseHeld();
            SetState(PlayState.WaitingForTarget);
            try
            {
                while (Native.GetForegroundWindow() != TargetWindow)
                {
                    if (stopFlag) return false;
                    if (!Native.IsWindow(TargetWindow)) throw new InvalidOperationException("The target window was closed.");
                    wake.Wait(100);
                    wake.Reset();
                }
            }
            finally
            {
                clock.Start();
            }
            foreach (var k in snapKeys) Send(k);
            foreach (var b in snapBtns) Send(b);
            SetState(pauseFlag ? PlayState.Paused : PlayState.Playing);
            return !stopFlag;
        }

        void Send(MacroEvent e)
        {
            switch (e.Type)
            {
                case EventType.MouseMove: sink.MouseMove(e.X, e.Y); break;
                case EventType.MouseWheel: sink.MouseWheel(e.Wheel, e.X, e.Y); break;
                case EventType.MouseDown: heldButtons[e.Button] = e; sink.MouseButton(e.Button, true, e.X, e.Y); break;
                case EventType.MouseUp: heldButtons.Remove(e.Button); sink.MouseButton(e.Button, false, e.X, e.Y); break;
                case EventType.KeyDown: heldKeys[e.VKey] = e; sink.Key(e.VKey, e.Scan, e.Extended, true); break;
                case EventType.KeyUp: heldKeys.Remove(e.VKey); sink.Key(e.VKey, e.Scan, e.Extended, false); break;
            }
        }

        void ReleaseHeld()
        {
            foreach (var k in new List<MacroEvent>(heldKeys.Values))
                try { sink.Key(k.VKey, k.Scan, k.Extended, false); } catch { }
            foreach (var b in new List<MacroEvent>(heldButtons.Values))
                try { sink.MouseButton(b.Button, false, b.X, b.Y); } catch { }
            heldKeys.Clear();
            heldButtons.Clear();
        }
    }
}
