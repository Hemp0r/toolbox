using Avalonia.Input;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly SettingsStore _store;

    public SettingsTests() => _store = new SettingsStore(Path.Combine(_directory.Path, "Toolbox"));

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("https://toolbox.example.com", "https://toolbox.example.com/")]
    [InlineData(" https://Toolbox.example.com:8443/docs?x=1#y ", "https://toolbox.example.com:8443/")]
    [InlineData("https://name:passwort@toolbox.example.com", "https://toolbox.example.com/")]
    [InlineData("http://localhost:8080", "http://localhost:8080/")]
    [InlineData("http://toolbox.example.com", null)]
    [InlineData("http://localhost.example.com", null)]
    [InlineData("http://localhost@example.com", null)]
    [InlineData("http://127.0.0.1", null)]
    [InlineData("toolbox.example.com", null)]
    [InlineData("ftp://toolbox.example.com", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("https://", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_https_or_localhost(string? text, string? address)
        => Assert.Equal(address, Settings.ParseAddress(text)?.AbsoluteUri);

    [Fact]
    public void Saved_settings_come_back()
    {
        var settings = new Settings(
            new Uri("https://toolbox.test"), new Hotkey(KeyModifiers.Control | KeyModifiers.Shift, Key.D1), Hotkey.DefaultLatest);
        _store.Save(settings);
        _store.Save(settings);
        Assert.Equal(settings, _store.Load());
        Assert.Equal([_store.Path], Directory.GetFiles(Path.GetDirectoryName(_store.Path)!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"address":null,"send":"Ctrl+Alt+C","latest":"Ctrl+Alt+V"}""")]
    [InlineData("""{"address":"http://example.com","send":"Ctrl+Alt+C","latest":"Ctrl+Alt+V"}""")]
    public void Broken_file_means_setting_up_again(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_store.Path)!);
        File.WriteAllText(_store.Path, json);
        Assert.Null(_store.Load());
    }

    [Theory]
    [InlineData("\"C\"", "\"Ctrl+Shift+X\"", "Ctrl+Alt+C", "Ctrl+Shift+X")]
    [InlineData("\"Ctrl+Shift+X\"", "null", "Ctrl+Shift+X", "Ctrl+Alt+V")]
    [InlineData("\"Alt+Shift+K\"", "\"Meta+V\"", "Ctrl+Alt+C", "Ctrl+Alt+V")]
    // Der Vorschlag ist schon für das andere vergeben.
    [InlineData("null", "\"Ctrl+Alt+C\"", "Ctrl+Alt+V", "Ctrl+Alt+C")]
    [InlineData("\"Ctrl+Alt+V\"", "null", "Ctrl+Alt+V", "Ctrl+Alt+C")]
    public void Refused_hotkey_keeps_the_address(string send, string latest, string usedSend, string usedLatest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_store.Path)!);
        File.WriteAllText(_store.Path, $$"""{"address":"https://example.com","send":{{send}},"latest":{{latest}}}""");
        Assert.Equal(
            new Settings(new Uri("https://example.com"), Hotkey.Parse(usedSend)!, Hotkey.Parse(usedLatest)!),
            _store.Load());
    }

    [Fact]
    public void No_file_means_setting_up() => Assert.Null(_store.Load());

    [Fact]
    public void Unreadable_file_means_setting_up()
    {
        Directory.CreateDirectory(_store.Path);
        Assert.Null(_store.Load());
    }

    [Theory]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.C, "Ctrl+Alt+C", "⌃⌥C")]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, Key.D7, "Ctrl+Shift+7", "⌃⇧7")]
    [InlineData(KeyModifiers.Alt, Key.F11, "Alt+F11", "⌥F11")]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, Key.X, "Ctrl+Shift+X", "⌃⇧X")]
    public void Hotkey_as_text(KeyModifiers modifiers, Key key, string text, string mac)
    {
        var hotkey = new Hotkey(modifiers, key);
        Assert.True(hotkey.IsUsable);
        Assert.Equal(text, hotkey.ToString());
        Assert.Equal(hotkey, Hotkey.Parse(text));
        Assert.Equal(mac, hotkey.Display(mac: true));
    }

    [Fact]
    public void Hotkey_with_the_command_key()
    {
        var hotkey = new Hotkey(KeyModifiers.Meta | KeyModifiers.Shift, Key.D7);
        Assert.Equal("Shift+Meta+7", hotkey.ToString());
        Assert.Equal("⇧⌘7", hotkey.Display(mac: true));
    }

    [Fact]
    public void Hotkey_outside_the_mac() => Assert.Equal("Ctrl+Alt+C", Hotkey.DefaultSend.Display(mac: false));

    [Theory]
    [InlineData(KeyModifiers.None, Key.C)]
    [InlineData(KeyModifiers.Shift, Key.C)]
    [InlineData(KeyModifiers.Control, Key.Tab)]
    [InlineData(KeyModifiers.Control, Key.LeftCtrl)]
    [InlineData(KeyModifiers.Meta, Key.C)]
    [InlineData(KeyModifiers.Meta, Key.V)]
    [InlineData(KeyModifiers.Control, Key.C)]
    [InlineData(KeyModifiers.Control, Key.V)]
    [InlineData(KeyModifiers.Alt, Key.L)]
    [InlineData(KeyModifiers.Alt | KeyModifiers.Shift, Key.K)]
    [InlineData(KeyModifiers.Alt | KeyModifiers.Shift, Key.D7)]
    [InlineData(KeyModifiers.Alt, Key.F4)]
    [InlineData(KeyModifiers.Control, Key.F4)]
    [InlineData(KeyModifiers.Meta | KeyModifiers.Shift, Key.D4)]
    [InlineData(KeyModifiers.Meta | KeyModifiers.Shift, Key.Z)]
    [InlineData(KeyModifiers.Meta | KeyModifiers.Shift, Key.Q)]
    [InlineData(KeyModifiers.Meta | KeyModifiers.Control, Key.Q)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, Key.V)]
    public void Hotkey_must_not_block_typing_or_what_every_app_uses(KeyModifiers modifiers, Key key)
        => Assert.False(new Hotkey(modifiers, key).IsUsable);

    [Theory]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.Q, false)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.D7, false)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, Key.C, false)]
    // Die Vorschläge bleiben, und wo kein Zeichen entsteht, ist alles erlaubt.
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.C, true)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.V, true)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.F7, true)]
    // Die Windows-Taste gehört dem System, F12 dem Debugger.
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta, Key.Q, false)]
    [InlineData(KeyModifiers.Meta, Key.F7, false)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, Key.F12, false)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, Key.Q, true)]
    public void On_windows_some_more_are_refused(KeyModifiers modifiers, Key key, bool usable)
    {
        Assert.Equal(usable, new Hotkey(modifiers, key).IsUsableOn(windows: true));
        Assert.True(new Hotkey(modifiers, key).IsUsableOn(windows: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("C")]
    [InlineData("Shift+C")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl")]
    [InlineData("Ctrl+ä")]
    [InlineData("Ctrl+12")]
    [InlineData("Hyper+C")]
    public void Hotkey_text_that_makes_no_sense(string? text) => Assert.Null(Hotkey.Parse(text));
}
