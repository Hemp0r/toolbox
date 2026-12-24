using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Toolbox.Desktop.Services;
using static Toolbox.Desktop.Platform.Mac.CoreFoundation;

namespace Toolbox.Desktop.Platform.Mac;

/// <summary>
/// Der Anmelde-Schlüsselbund. Einen Eintrag darf ohne Nachfrage nur der Bau der App lesen, der ihn angelegt hat:
/// ohne Entwicklerzertifikat erkennt macOS eine neu gebaute App nicht als dieselbe. Ändern lässt er sich trotzdem,
/// nur kann ihn danach keiner der beiden mehr lesen. Darum ändert die App nie einen Eintrag: sie legt einen neuen
/// mit der nächsten Nummer an, und der mit der höchsten gilt.
/// </summary>
/// <param name="service">Der Name der Einträge.</param>
public sealed class MacKeychain(string service) : ISecretStore
{
    private const string Library = "/System/Library/Frameworks/Security.framework/Security";
    private const string Label = "Toolbox";

    // So hieß der einzige Eintrag, bevor es Nummern gab; er zählt als der erste.
    private const string Account = "toolbox";

    private const int Success = 0;
    private const int UserCanceled = -128;
    private const int AuthFailed = -25293;
    private const int NotFound = -25300;
    private const int InteractionNotAllowed = -25308;

    private static readonly IntPtr Security = NativeLibrary.Load(Library);

    public void Check() => SecretStoreCheck.Run(service, probe => new MacKeychain(probe));

    public string? Read() => Numbers() is { Count: > 0 } numbers ? Read(numbers.Max()) : null;

    public void Write(string token)
    {
        var old = Numbers();
        var number = old.Count == 0 ? 1 : old.Max() + 1;
        Add(number, token);
        try
        {
            if (Read(number) != token)
                throw new SecretStoreException(SecretStoreCheck.NotKept);
        }
        catch (SecretStoreException)
        {
            // Der bisherige gilt weiter.
            Remove([number]);
            throw;
        }
        Remove(old);
    }

    /// <summary>Lässt liegen, was macOS nicht hergibt, weil es ein anderer Bau angelegt hat.</summary>
    public void Delete() => Remove(Numbers());

    private string? Read(int number)
    {
        using var item = new Item(service, number);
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

    private void Add(int number, string token)
    {
        using var item = new Item(service, number);
        using var label = new CFString(Label);
        var data = Data(Encoding.UTF8.GetBytes(token));
        var add = item.Query((Constant(Security, "kSecValueData"), data), (Constant(Security, "kSecAttrLabel"), label.Handle));
        try
        {
            ThrowIfFailed(SecItemAdd(add, 0));
        }
        finally
        {
            CFRelease(add);
            CFRelease(data);
        }
    }

    // Ohne Nachfrage: für das Aufräumen soll niemand sein Passwort eingeben müssen.
    private void Remove(IEnumerable<int> numbers)
    {
        SecKeychainGetUserInteractionAllowed(out var allowed);
        SecKeychainSetUserInteractionAllowed(false);
        try
        {
            foreach (var number in numbers)
            {
                using var item = new Item(service, number);
                var query = item.Query();
                _ = SecItemDelete(query);
                CFRelease(query);
            }
        }
        finally
        {
            SecKeychainSetUserInteractionAllowed(allowed);
        }
    }

    /// <summary>Welche Einträge es gibt. Dafür fragt macOS nicht nach, auch nicht bei fremden.</summary>
    private List<int> Numbers()
    {
        using var item = new Item(service, null);
        var accountKey = Constant(Security, "kSecAttrAccount");
        var query = item.Query(
            (Constant(Security, "kSecReturnAttributes"), True),
            (Constant(Security, "kSecMatchLimit"), Constant(Security, "kSecMatchLimitAll")));
        try
        {
            var status = SecItemCopyMatching(query, out var items);
            if (status == NotFound)
                return [];
            ThrowIfFailed(status);
            var numbers = new List<int>();
            for (var i = 0; i < CFArrayGetCount(items); i++)
                if (NumberOf(Text(CFDictionaryGetValue(CFArrayGetValueAtIndex(items, i), accountKey))) is { } number)
                    numbers.Add(number);
            CFRelease(items);
            return numbers;
        }
        finally
        {
            CFRelease(query);
        }
    }

    private static string AccountOf(int number)
        => number == 1 ? Account : string.Create(CultureInfo.InvariantCulture, $"{Account}-{number}");

    private static int? NumberOf(string? account)
        => account == Account ? 1
            : account?.StartsWith($"{Account}-", StringComparison.Ordinal) == true
                && int.TryParse(account.AsSpan(Account.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;

    private static void ThrowIfFailed(int status)
    {
        if (status == Success)
            return;
        throw new SecretStoreException(status is UserCanceled or AuthFailed or InteractionNotAllowed
            ? "Der Schlüsselbund gibt die Anmeldung nicht frei. Starte die App noch einmal und wähle „Immer erlauben“, "
                + "oder melde dich hier neu an."
            : $"Der Schlüsselbund meldet einen Fehler ({status}).");
    }

    /// <summary>Womit ein Eintrag gefunden wird, ohne Nummer alle.</summary>
    private sealed class Item(string service, int? number) : IDisposable
    {
        private readonly CFString _service = new(service);
        private readonly CFString? _account = number is { } n ? new(AccountOf(n)) : null;

        public IntPtr Query(params ReadOnlySpan<(IntPtr, IntPtr)> more) => Dictionary(
        [
            (Constant(Security, "kSecClass"), Constant(Security, "kSecClassGenericPassword")),
            (Constant(Security, "kSecAttrService"), _service.Handle),
            .. _account is null ? [] : new[] { (Constant(Security, "kSecAttrAccount"), _account.Handle) },
            .. more,
        ]);

        public void Dispose()
        {
            _service.Dispose();
            _account?.Dispose();
        }
    }

    [DllImport(Library)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);
    [DllImport(Library)]
    private static extern int SecItemAdd(IntPtr attributes, IntPtr result);
    [DllImport(Library)]
    private static extern int SecItemDelete(IntPtr query);
    [DllImport(Library)]
    private static extern int SecKeychainGetUserInteractionAllowed([MarshalAs(UnmanagedType.I1)] out bool allowed);
    [DllImport(Library)]
    private static extern int SecKeychainSetUserInteractionAllowed([MarshalAs(UnmanagedType.I1)] bool allowed);
}
