using System;
using System.Collections.Concurrent;
using System.Threading;

namespace TinyMacro.Core
{
    public enum HotkeyAction { Record = 0, Play = 1, Pause = 2, Emergency = 3 }

    /// <summary>A key plus modifiers, e.g. Ctrl+F8.</summary>
    public struct Hotkey
    {
        public uint Mods;
        public uint VK;
        public Hotkey(uint mods, uint vk) { Mods = mods; VK = vk; }
        public bool IsEmpty { get { return VK == 0; } }
        public override string ToString()
        {
            if (VK == 0) return "(none)";
            string s = "";
            if ((Mods & Native.MOD_CONTROL) != 0) s += "Ctrl+";
            if ((Mods & Native.MOD_ALT) != 0) s += "Alt+";
            if ((Mods & Native.MOD_SHIFT) != 0) s += "Shift+";
            if ((Mods & Native.MOD_WIN) != 0) s += "Win+";
            return s + System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)VK);
        }
        public string Serialize() { return Mods + "," + VK; }
        public static Hotkey Parse(string s, Hotkey fallback)
        {
            if (s == null) return fallback;
            var p = s.Split(',');
            uint m, v;
            if (p.Length == 2 && uint.TryParse(p[0], out m) && uint.TryParse(p[1], out v)) return new Hotkey(m, v);
            return fallback;
        }
    }

    /// <summary>
    /// Global hotkeys on a dedicated thread with its own message loop. Because the thread is independent of the
    /// UI, the emergency hotkey still fires if the window is minimized, hidden in the tray, or busy.
    /// The thread sleeps in GetMessage, so it costs no CPU when idle.
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        readonly Thread thread;
        readonly ConcurrentQueue<Action> work = new ConcurrentQueue<Action>();
        readonly ManualResetEventSlim ready = new ManualResetEventSlim(false);
        readonly bool[] registered = new bool[4];
        uint threadId;

        /// <summary>Raised ON THE HOTKEY THREAD. Marshal to the UI thread yourself where needed.</summary>
        public event Action<HotkeyAction> Pressed;

        public HotkeyManager()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "TinyMacro.Hotkeys" };
            thread.Start();
            ready.Wait(5000);
        }

        void Loop()
        {
            Native.MSG m;
            Native.PeekMessage(out m, IntPtr.Zero, 0, 0, 0);
            threadId = Native.GetCurrentThreadId();
            ready.Set();
            while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.message == Native.WM_HOTKEY)
                {
                    int id = m.wParam.ToInt32() - 1;
                    var h = Pressed;
                    if (id >= 0 && id < 4 && h != null)
                        try { h((HotkeyAction)id); } catch { }
                }
                else if (m.message == Native.WM_APP)
                {
                    Action a;
                    while (work.TryDequeue(out a)) a();
                }
            }
            for (int i = 0; i < 4; i++)
                if (registered[i]) Native.UnregisterHotKey(IntPtr.Zero, i + 1);
        }

        T Invoke<T>(Func<T> f, T fallback)
        {
            T result = fallback;
            var done = new ManualResetEventSlim(false);
            work.Enqueue(() => { try { result = f(); } catch { } done.Set(); });
            Native.PostThreadMessage(threadId, Native.WM_APP, IntPtr.Zero, IntPtr.Zero);
            done.Wait(3000);
            return result;
        }

        /// <summary>Registers (or re-registers) one hotkey. Returns false if the key is taken by another program.</summary>
        public bool Register(HotkeyAction action, Hotkey key)
        {
            return Invoke(() =>
            {
                int id = (int)action + 1;
                if (registered[id - 1]) { Native.UnregisterHotKey(IntPtr.Zero, id); registered[id - 1] = false; }
                if (key.IsEmpty) return true;
                bool ok = Native.RegisterHotKey(IntPtr.Zero, id, key.Mods | Native.MOD_NOREPEAT, key.VK);
                registered[id - 1] = ok;
                return ok;
            }, false);
        }

        public void UnregisterAll()
        {
            Invoke(() =>
            {
                for (int i = 0; i < 4; i++)
                    if (registered[i]) { Native.UnregisterHotKey(IntPtr.Zero, i + 1); registered[i] = false; }
                return true;
            }, false);
        }

        public void Dispose()
        {
            Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }
    }
}
