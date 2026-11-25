using System.ComponentModel;
using System.Runtime.InteropServices;

namespace IndicoInk.Core;

// Generic credentials are private to the current Windows user and this machine.
// Only this application's target names are enumerated. No key is stored in SQLite.
public static class Credentials
{
    private const string Prefix = "IndicoInk.WinUI/";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags,
            Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int Size;
        public IntPtr Blob;
        public uint Persist,
            Count;
        public IntPtr Attributes,
            Alias,
            User;
    }

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential item, int flags);

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string name, int type, int flags, out IntPtr item);

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string name, int type, int flags);

    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerateW(
        string filter,
        int flags,
        out int count,
        out IntPtr items
    );

    [DllImport("advapi32")]
    private static extern void CredFree(IntPtr memory);

    private static void CheckMissing()
    {
        int error = Marshal.GetLastWin32Error();
        if (error != 1168)
            throw new Win32Exception(error);
    }

    public static string? Read(string target)
    {
        if (!CredReadW(Prefix + target, 1, 0, out var p))
        {
            CheckMissing();
            return null;
        }
        try
        {
            var item = Marshal.PtrToStructure<Credential>(p);
            return Marshal.PtrToStringUni(item.Blob, item.Size / 2);
        }
        finally
        {
            CredFree(p);
        }
    }

    public static void Save(string target, string value)
    {
        var p = Marshal.StringToCoTaskMemUni(value);
        try
        {
            var item = new Credential
            {
                Type = 1,
                TargetName = Prefix + target,
                Blob = p,
                Size = checked(value.Length * 2),
                Persist = 2,
            };
            if (!CredWriteW(ref item, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(p);
        }
    }

    public static string[] Targets()
    {
        if (!CredEnumerateW(Prefix + "*", 0, out int count, out var p))
        {
            CheckMissing();
            return [];
        }
        try
        {
            return Enumerable
                .Range(0, count)
                .Select(i =>
                    Marshal
                        .PtrToStructure<Credential>(Marshal.ReadIntPtr(p, i * IntPtr.Size))
                        .TargetName[Prefix.Length..]
                )
                .ToArray();
        }
        finally
        {
            CredFree(p);
        }
    }

    public static void Delete(string target)
    {
        if (!CredDeleteW(Prefix + target, 1, 0))
            CheckMissing();
    }
}
