using System;
using System.Runtime.InteropServices;

namespace TinyMacro.Core
{
    /// <summary>Where playback sends its input. Abstracted so the player can be unit-tested.</summary>
    public interface IInputSink
    {
        void MouseMove(int x, int y);
        void MouseButton(MouseBtn button, bool down, int x, int y);
        void MouseWheel(int delta, int x, int y);
        void Key(int vk, int scan, bool extended, bool down);
    }

    /// <summary>Sends real input through the Windows SendInput API.</summary>
    public sealed class SendInputSink : IInputSink
    {
        static readonly int Size = Marshal.SizeOf(typeof(Native.INPUT));

        static int vx, vy, vw, vh;
        static void RefreshMetrics()
        {
            vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            vw = Math.Max(2, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN));
            vh = Math.Max(2, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
        }

        static Native.INPUT Mouse(uint flags, int x, int y, uint data)
        {
            RefreshMetrics(); // cheap; keeps us correct if monitors are added or removed mid-session
            var i = new Native.INPUT();
            i.type = Native.INPUT_MOUSE;
            i.U.mi.dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            i.U.mi.dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            i.U.mi.mouseData = data;
            i.U.mi.dwFlags = flags | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK;
            return i;
        }

        static void Send(Native.INPUT i)
        {
            if (Native.SendInput(1, new[] { i }, Size) != 1)
                throw new InvalidOperationException("SendInput was blocked (error " + Marshal.GetLastWin32Error() +
                    "). The target window may be running as administrator.");
        }

        public void MouseMove(int x, int y) { Send(Mouse(Native.MOUSEEVENTF_MOVE, x, y, 0)); }

        public void MouseButton(MouseBtn b, bool down, int x, int y)
        {
            uint f;
            switch (b)
            {
                case MouseBtn.Left: f = down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP; break;
                case MouseBtn.Right: f = down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP; break;
                default: f = down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP; break;
            }
            Send(Mouse(f | Native.MOUSEEVENTF_MOVE, x, y, 0));
        }

        public void MouseWheel(int delta, int x, int y)
        {
            Send(Mouse(Native.MOUSEEVENTF_WHEEL | Native.MOUSEEVENTF_MOVE, x, y, unchecked((uint)delta)));
        }

        public void Key(int vk, int scan, bool extended, bool down)
        {
            var i = new Native.INPUT();
            i.type = Native.INPUT_KEYBOARD;
            i.U.ki.wVk = (ushort)vk;
            i.U.ki.wScan = (ushort)scan;
            i.U.ki.dwFlags = (extended ? Native.KEYEVENTF_EXTENDEDKEY : 0u) | (down ? 0u : Native.KEYEVENTF_KEYUP);
            Send(i);
        }
    }
}
