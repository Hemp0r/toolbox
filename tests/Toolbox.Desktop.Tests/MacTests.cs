using System.Runtime.InteropServices;
using Avalonia.Input;
using Toolbox.Desktop.Platform.Mac;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

/// <summary>
/// Der echte Schlüsselbund und echte Tastenkürzel. Laufen nur auf Wunsch:
/// <c>dotnet test --project tests/Toolbox.Desktop.Tests -- --explicit only</c>
/// </summary>
public sealed class MacTests
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";

    [Fact(Explicit = true)]
    public void Keychain_keeps_and_forgets_the_token()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Nur am Mac.");
        // Für diesen Prozess: ein Fehler statt eines Fensters, das nach dem Passwort fragt.
        Assert.Equal(0, SecKeychainSetUserInteractionAllowed(false));
        var keychain = new MacKeychain($"toolbox-test-{Guid.NewGuid():N}");
        try
        {
            Assert.Null(keychain.Read());
            keychain.Delete();
            keychain.Check();
            Assert.Null(keychain.Read());
            keychain.Write(FakeToolbox.Secret);
            keychain.Check();
            Assert.Equal(FakeToolbox.Secret, keychain.Read());
            foreach (var text in new[] { "zwei", "drei", "drei" })
            {
                keychain.Write(text);
                Assert.Equal(text, keychain.Read());
            }
            keychain.Write("https://toolbox.test/ tbx_ä");
            Assert.Equal("https://toolbox.test/ tbx_ä", keychain.Read());
        }
        finally
        {
            keychain.Delete();
        }
        Assert.Null(keychain.Read());
    }

    [Fact(Explicit = true)]
    public void Taken_hotkey_is_explained_and_can_be_given_back()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Nur am Mac.");
        var key = new Hotkey(
            KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta, Key.F9);
        using var other = new MacHotkeys(k => MacKeyboard.CodeOf(k, _ => null));
        using var hotkeys = new MacHotkeys(k => MacKeyboard.CodeOf(k, _ => null));
        Assert.True(other.TryRegister(HotkeyAction.Send, key, out var error), error);
        Assert.Null(error);

        Assert.False(hotkeys.TryRegister(HotkeyAction.Send, key, out error));
        Assert.Equal("Eine andere App benutzt diese Kombination schon.", error);

        other.Clear();
        Assert.True(hotkeys.TryRegister(HotkeyAction.Send, key, out error), error);
    }

    [DllImport(Security)]
    private static extern int SecKeychainSetUserInteractionAllowed([MarshalAs(UnmanagedType.U1)] bool allowed);
}
