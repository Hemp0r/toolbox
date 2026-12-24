using System.Runtime.InteropServices;
using System.Text;
using Toolbox.Desktop.Services;
using static Toolbox.Desktop.Platform.Mac.CoreFoundation;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>
/// Der Anmelde-Schlüsselbund. Den Eintrag darf ohne Nachfrage nur der Bau der App lesen, der ihn angelegt hat:
/// ohne Entwicklerzertifikat erkennt macOS eine neu gebaute App nicht als dieselbe.
/// </summary>
/// <param name="service">Der Name des Eintrags.</param>
public sealed class MacKeychain(string service) : ISecretStore
{
    private const string Library = "/System/Library/Frameworks/Security.framework/Security";
    private const string Name = "Toolbox";

    private const int Success = 0;
    private const int UserCanceled = -128;
    private const int AuthFailed = -25293;
    private const int NotFound = -25300;
    private const int InteractionNotAllowed = -25308;

    private static readonly IntPtr Security = NativeLibrary.Load(Library);

    public void Check() => SecretStoreCheck.Run(service, probe => new MacKeychain(probe));

    public string? Read()
    {
        using var item = new Item(service);
        var query = item.Query((Constant(Security, "kSecReturnData"), True));
        try
        {
            var status = SecItemCopyMatching(query, out var data);
            if (status == NotFound)
                return null;
            ThrowIfFailed(status);
            try
            {
                return Encoding.UTF8.GetString(Bytes(data));
            }
            finally
            {
                CFRelease(data);
            }
        }
        finally
        {
            CFRelease(query);
        }
    }

    public void Write(string token)
    {
        using var item = new Item(service);
        using var name = new CFString(Name);
        var data = Data(Encoding.UTF8.GetBytes(token));
        var value = (Constant(Security, "kSecValueData"), data);
        var query = item.Query();
        var update = Dictionary(value);
        var add = item.Query(value, (Constant(Security, "kSecAttrLabel"), name.Handle));
        try
        {
            var status = SecItemUpdate(query, update);
            ThrowIfFailed(status == NotFound ? SecItemAdd(add, 0) : status);
        }
        finally
        {
            CFRelease(add);
            CFRelease(update);
            CFRelease(query);
            CFRelease(data);
        }
    }

    public void Delete()
    {
        using var item = new Item(service);
        var query = item.Query();
        try
        {
            var status = SecItemDelete(query);
            if (status != NotFound)
                ThrowIfFailed(status);
        }
        finally
        {
            CFRelease(query);
        }
    }

    private static void ThrowIfFailed(int status)
    {
        if (status == Success)
            return;
        throw new SecretStoreException(status is UserCanceled or AuthFailed or InteractionNotAllowed
            ? "Der Schlüsselbund gibt die Anmeldung nicht frei. Versuche es noch einmal und wähle „Immer erlauben“."
            : $"Der Schlüsselbund meldet einen Fehler ({status}).");
    }

    /// <summary>Womit der Eintrag gefunden wird.</summary>
    private sealed class Item(string service) : IDisposable
    {
        private readonly CFString _service = new(service);
        private readonly CFString _account = new("toolbox");

        public IntPtr Query(params ReadOnlySpan<(IntPtr, IntPtr)> more) => Dictionary(
        [
            (Constant(Security, "kSecClass"), Constant(Security, "kSecClassGenericPassword")),
            (Constant(Security, "kSecAttrService"), _service.Handle),
            (Constant(Security, "kSecAttrAccount"), _account.Handle),
            .. more,
        ]);

        public void Dispose()
        {
            _service.Dispose();
            _account.Dispose();
        }
    }

    [DllImport(Library)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
    [DllImport(Library)]
    private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
    [DllImport(Library)]
    private static extern int SecItemUpdate(IntPtr query, IntPtr attributes);
    [DllImport(Library)]
    private static extern int SecItemDelete(IntPtr query);
}
