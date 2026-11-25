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
    static extern IntPtr GetAncestor(IntPtr h, uint flags);

    [DllImport("user32")]
    static extern bool GetCursorPos(out Point p);

    [DllImport("user32")]
    static extern bool SetCursorPos(int x, int y);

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
                if (!SetCursorPos(p.X, p.Y))
                    throw new InvalidOperationException("This desktop cannot move a test pointer.");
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
