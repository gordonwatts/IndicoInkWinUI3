using System;
using System.Runtime.InteropServices;
using System.Threading;

// Exercise the real pointer pipeline. Only click when Windows confirms the
// screen point belongs to our isolated test window. Restore the cursor afterward.
public static class SmokePointer
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X,
            Y;
    }

    [DllImport("user32")]
    static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32")]
    static extern IntPtr GetAncestor(IntPtr h, uint flags);

    [DllImport("user32")]
    static extern bool GetCursorPos(out Point p);

    [DllImport("user32")]
    static extern bool SetCursorPos(int x, int y);

    [DllImport("user32")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32")]
    static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

    [DllImport("user32")]
    static extern bool SetWindowPos(
        IntPtr h,
        IntPtr after,
        int x,
        int y,
        int w,
        int height,
        uint flags
    );

    [DllImport("user32")]
    public static extern bool PrintWindow(IntPtr window, IntPtr device, uint flags);

    [DllImport("user32")]
    public static extern uint GetDpiForWindow(IntPtr window);

    public static void Resize(IntPtr window, int width, int height)
    {
        // Resize this test window in place without activating it or changing z-order.
        if (!SetWindowPos(window, IntPtr.Zero, 0, 0, width, height, 0x16))
            throw new InvalidOperationException("Could not resize the test window.");
    }

    [DllImport("user32")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32")]
    static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32")]
    static extern bool IsWindow(IntPtr h);

    [DllImport("user32")]
    static extern IntPtr GetDlgItem(IntPtr h, int id);

    delegate bool EnumProc(IntPtr hwnd, IntPtr l);

    [DllImport("user32")]
    static extern bool EnumWindows(EnumProc f, IntPtr l);

    [DllImport("user32")]
    static extern bool EnumChildWindows(IntPtr root, EnumProc f, IntPtr l);

    [DllImport("user32")]
    static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int len);

    [DllImport("user32")]
    static extern int GetDlgCtrlID(IntPtr h);

    static string Class(IntPtr h)
    {
        var s = new System.Text.StringBuilder(128);
        GetClassName(h, s, 128);
        return s.ToString();
    }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr count, System.Text.StringBuilder text);

    public static System.Threading.Tasks.Task CheckSaveDialog(int process, string expected, bool cancel)
    {
        return System.Threading.Tasks.Task.Run(() =>
        {
            for (int attempt = 0; attempt < 200; attempt++)
            {
                if (RespondToSaveDialog(process, expected, cancel)) return;
                Thread.Sleep(100);
            }
            throw new TimeoutException("The expected save dialog did not appear.");
        });
    }

    private static bool RespondToSaveDialog(int process, string expected, bool cancel)
    {
        IntPtr edit = IntPtr.Zero,
            dialog = IntPtr.Zero;
        EnumWindows(
            (h, l) =>
            {
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != process || Class(h) != "#32770")
                    return true;
                EnumChildWindows(
                    h,
                    (child, unused) =>
                    {
                        if (Class(child) == "Edit" && GetDlgCtrlID(child) == 1001)
                        {
                            edit = child;
                            dialog = h;
                            return false;
                        }
                        return true;
                    },
                    IntPtr.Zero
                );
                return edit == IntPtr.Zero;
            },
            IntPtr.Zero
        );
        if (edit == IntPtr.Zero)
            return false;
        var buffer = new System.Text.StringBuilder(512);
        SendMessage(edit, 13, new IntPtr(buffer.Capacity), buffer);
        var name = buffer.ToString();
        if (name.Length == 0) return false; // The edit can appear before the shell populates it.
        if (name != expected && name != System.IO.Path.GetFileNameWithoutExtension(expected))
            throw new InvalidOperationException("Save dialog suggested '" + name + "', expected '" + expected + "'.");
        int command = cancel ? 2 : 1;
        if (!PostMessage(dialog, 0x111, new IntPtr(command), GetDlgItem(dialog, command)))
            throw new InvalidOperationException("Could not respond to Save dialog.");
        for (int attempt = 0; attempt < 200 && IsWindow(dialog); attempt++)
            Thread.Sleep(50);
        if (IsWindow(dialog)) throw new TimeoutException("The Save dialog did not close.");
        return true;
    }

    public static void Click(IntPtr root, int x, int y) => Gesture(root, x, y, 0);
    public static void Stroke(IntPtr root, int x, int y) => Gesture(root, x, y, 6);

    // Layouts from WinUser.h. POINTER_TYPE_INFO's union is sized for TOUCH_INFO,
    // even when the active member is PEN_INFO.
    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint type, id, frame, flags;
        public IntPtr device, target;
        public Point pixel, himetric, rawPixel, rawHimetric;
        public uint time, history, input, keys;
        public ulong performance;
        public uint buttonChange;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevicePacket
    {
        public uint type;
        public PointerInfo info;
        public uint flags, mask, pressure, rotation;
        public int tiltX, tiltY;
        public uint padding0, padding1, padding2, padding3, padding4, padding5;
    }

    [DllImport("user32", SetLastError = true)]
    private static extern IntPtr CreateSyntheticPointerDevice(uint type, uint count, uint feedback);
    [DllImport("user32", SetLastError = true)]
    private static extern bool InjectSyntheticPointerInput(IntPtr device, ref DevicePacket packet, uint count);
    [DllImport("user32")]
    private static extern void DestroySyntheticPointerDevice(IntPtr device);

    public static void HoverEraser(IntPtr window, int x, int y, Action<bool> checkEraser)
    {
        const uint pen = 3, inRange = 2, update = 0x20000, barrel = 1;
        IntPtr device = CreateSyntheticPointerDevice(pen, 1, 3);
        if (device == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, 0x53);
            Thread.Sleep(200);
            var point = new Point { X = x, Y = y };
            if (GetAncestor(WindowFromPoint(point), 2) != window)
                throw new InvalidOperationException("Another window covers the hover test point.");
            // Windows synthetic pen input strips the inversion flags on this device.
            // The barrel button exercises the same temporary eraser path in hover.
            foreach (var flags in new[] { 0u, barrel, 0u, barrel })
            {
                var packet = new DevicePacket {
                    type = pen, info = new PointerInfo { type = pen, id = 1, pixel = point,
                        flags = update | inRange }, flags = flags, mask = 1
                };
                if (!InjectSyntheticPointerInput(device, ref packet, 1))
                    throw new System.ComponentModel.Win32Exception();
                checkEraser(flags != 0);
                point.X += 4;
            }
        }
        finally
        {
            DestroySyntheticPointerDevice(device);
            SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, 0x13);
        }
        checkEraser(false);
    }

    public static void DigitizerDrag(IntPtr window, int x, int y, bool pen, Action whileHovering = null)
    {
        uint type = pen ? 3u : 2u; // PT_PEN or PT_TOUCH
        IntPtr device = CreateSyntheticPointerDevice(type, 1, 3);
        if (device == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, 0x53);
            Thread.Sleep(200);
            for (int step = 0; step <= 21; step++)
            {
                int offset = Math.Min(step, 20);
                var point = new Point { X = x + offset * 2, Y = y - offset * 6 };
                if (GetAncestor(WindowFromPoint(point), 2) != window)
                    throw new InvalidOperationException("Another window covers the digitizer test point.");
                const uint inContactAndInRange = 6, down = 0x10000, update = 0x20000, up = 0x40000;
                var packet = new DevicePacket {
                    type = type, info = new PointerInfo { type = type, id = 1, pixel = point,
                        flags = step == 21 ? (pen ? up | 2u : up) : inContactAndInRange | (step == 0 ? down : update) },
                    mask = pen ? 1u : 0u, pressure = pen && step < 21 ? (uint)(250 + step * 25) : 0u
                };
                if (!InjectSyntheticPointerInput(device, ref packet, 1))
                    throw new System.ComponentModel.Win32Exception();
                Thread.Sleep(18);
            }
            if (pen && whileHovering != null) whileHovering();
        }
        finally
        {
            DestroySyntheticPointerDevice(device);
            SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, 0x13);
        }
    }

    private static void Gesture(IntPtr root, int x, int y, int steps)
    {
        GetCursorPos(out var old);
        bool pressed = false;
        try
        {
            SetWindowPos(root, new IntPtr(-1), 0, 0, 0, 0, 0x53);
            Thread.Sleep(250);
            for (int i = 0; i <= steps; i++)
            {
                var p = new Point { X = x + i * 5, Y = y + i * 3 };
                var hit = GetAncestor(WindowFromPoint(p), 2);
                if (hit != root)
                    throw new InvalidOperationException(
                        "Test page is covered at "
                            + p.X
                            + ","
                            + p.Y
                            + "; hit "
                            + hit
                            + " expected "
                            + root
                    );
                // SetCursorPos alone can reposition the cursor without any drag
                // events reaching a captured WinUI Thumb. Inject a mouse move.
                var xAbsolute = (uint)Math.Round((p.X - GetSystemMetrics(76)) * 65535.0 / (GetSystemMetrics(78) - 1));
                var yAbsolute = (uint)Math.Round((p.Y - GetSystemMetrics(77)) * 65535.0 / (GetSystemMetrics(79) - 1));
                mouse_event(0xC001, xAbsolute, yAbsolute, 0, UIntPtr.Zero); // MOVE | ABSOLUTE | VIRTUALDESK
                if (!GetCursorPos(out var actual) || GetAncestor(WindowFromPoint(actual), 2) != root)
                    throw new InvalidOperationException("The test window lost the mouse target.");
                if (i == 0)
                {
                    mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                    pressed = true;
                }
                Thread.Sleep(50);
            }
        }
        finally
        {
            if (pressed)
                mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            SetWindowPos(root, new IntPtr(-2), 0, 0, 0, 0, 0x13);
            SetCursorPos(old.X, old.Y);
        }
    }
}
