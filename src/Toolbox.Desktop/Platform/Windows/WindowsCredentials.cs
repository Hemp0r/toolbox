using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform.Windows;

/// <summary>Die Anmeldeinformationsverwaltung.</summary>
/// <param name="target">Der Name des Eintrags.</param>
public sealed class WindowsCredentials(string target) : ISecretStore
{
    private const uint Generic = 1;
    private const uint OnThisComputer = 2;
    private const int NotFound = 1168;

    public void Check() => SecretStoreCheck.Run(target, probe => new WindowsCredentials(probe));

    public string? Read()
    {
        if (!CredRead(target, Generic, 0, out var pointer))
            return Marshal.GetLastPInvokeError() == NotFound ? null : throw Failed();
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            var bytes = new byte[credential.BlobSize];
            Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Write(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = Generic,
                TargetName = target,
                UserName = "toolbox",
                BlobSize = (uint)bytes.Length,
                Blob = blob,
                Persist = OnThisComputer,
            };
            if (!CredWrite(in credential, 0))
                throw Failed();
        }
        finally
        {
            // Freigegebener Speicher behält seinen Inhalt.
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    public void Delete()
    {
        if (!CredDelete(target, Generic, 0) && Marshal.GetLastPInvokeError() != NotFound)
            throw Failed();
    }

    private static SecretStoreException Failed() => new(
        $"Die Anmeldeinformationsverwaltung meldet einen Fehler: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(in Credential credential, uint flags);
    [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32")]
    private static extern void CredFree(IntPtr credential);
}
