using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace IndicoInk.Core;

// ProcessStartInfo.CreateNoWindow suppresses the console, but Windows can still
// display an app-starting cursor for a GUI executable. Request neither, and
// explicitly restrict the handles inherited by each worker to its own pipes.
internal sealed class SyncWorker : IDisposable
{
    internal Process Child { get; }
    internal StreamWriter Input { get; }
    internal StreamReader Output { get; }

    internal SyncWorker(string executable, string argument, Encoding encoding)
    {
        var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        try
        {
            var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            try
            {
                Input = new(input, encoding) { AutoFlush = true };
                Output = new(output, encoding);
                Child = Start(executable, argument, input.ClientSafePipeHandle.DangerousGetHandle(),
                    output.ClientSafePipeHandle.DangerousGetHandle());
                input.DisposeLocalCopyOfClientHandle();
                output.DisposeLocalCopyOfClientHandle();
            }
            catch { output.Dispose(); throw; }
        }
        catch { input.Dispose(); throw; }
    }

    // A Windows anonymous pipe can be waiting in synchronous native I/O.
    // Ending the child also wakes any outstanding read or write on timeout.
    internal void Stop()
    {
        try
        {
            if (!Child.HasExited) Child.Kill();
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) when (Child.HasExited) { }
    }

    public void Dispose()
    {
        Stop();
        Child.Dispose();
        // Discard a partial request on cancellation rather than flushing it.
        Input.BaseStream?.Dispose();
        Output.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int Id, ThreadId;
    }

    private static Process Start(string executable, string argument, nint input, nint output)
    {
        const int UseStdHandles = 0x100, ForceOffFeedback = 0x80;
        const int ExtendedStartupInfo = 0x80000, CreateNoWindow = 0x8000000;
        const int HandleList = 0x20002;
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        var attributes = Marshal.AllocHGlobal(checked((int)size));
        var handles = Marshal.AllocHGlobal(IntPtr.Size * 2);
        bool initialized = false;
        try
        {
            Marshal.WriteIntPtr(handles, input);
            Marshal.WriteIntPtr(handles, IntPtr.Size, output);
            initialized = InitializeProcThreadAttributeList(attributes, 1, 0, ref size);
            if (!initialized || !UpdateProcThreadAttribute(attributes, 0, HandleList, handles,
                    IntPtr.Size * 2, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var startup = new StartupInfoEx
            {
                Size = Marshal.SizeOf<StartupInfoEx>(),
                Flags = UseStdHandles | ForceOffFeedback,
                Input = input, Output = output, Error = output, Attributes = attributes,
            };
            var command = new StringBuilder($"\"{executable}\" {argument}");
            if (!CreateProcessW(executable, command, 0, 0, true, ExtendedStartupInfo | CreateNoWindow,
                    0, null, ref startup, out var child))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                // Open the managed process handle while the worker waits for input.
                var process = Process.GetProcessById(child.Id);
                _ = process.Handle;
                return process;
            }
            finally
            {
                CloseHandle(child.Thread);
                CloseHandle(child.Process);
            }
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(attributes);
        }
    }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string path, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inherit, int flags, nint environment, string? directory,
        ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value,
        nint size, nint previous, nint returned);
    [DllImport("kernel32")]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32")]
    private static extern bool CloseHandle(nint handle);
}
