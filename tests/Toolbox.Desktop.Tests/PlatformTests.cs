using System.Xml.Linq;
using Avalonia;
using Avalonia.Input;
using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Platform.Linux;
using Toolbox.Desktop.Platform.Mac;
using Toolbox.Desktop.Platform.Windows;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop.Tests;

/// <summary>Was sich ohne das jeweilige Betriebssystem prüfen lässt: Umrechnung und erzeugte Dateien.</summary>
public sealed class PlatformTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, Key.C, 0x4003u, 0x43u)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, Key.D7, 0x4006u, 0x37u)]
    [InlineData(KeyModifiers.Alt, Key.F11, 0x4001u, 0x7Au)]
    public void Windows_key_numbers(KeyModifiers modifiers, Key key, uint windowsModifiers, uint code)
        => Assert.Equal((windowsModifiers, code), WindowsHotkeys.Convert(new Hotkey(modifiers, key)));

    [Fact]
    public void Mac_modifiers()
    {
        Assert.Equal(0x1800u, MacHotkeys.Modifiers(KeyModifiers.Control | KeyModifiers.Alt));
        Assert.Equal(0x300u, MacHotkeys.Modifiers(KeyModifiers.Meta | KeyModifiers.Shift));
    }

    [Theory]
    [InlineData(Key.C, 8)]
    [InlineData(Key.Z, 16)] // Auf der amerikanischen liegt dort das Y.
    [InlineData(Key.Y, 6)]
    [InlineData(Key.D0, 29)]
    [InlineData(Key.D7, 26)]
    [InlineData(Key.F1, 122)]
    [InlineData(Key.F12, 111)]
    public void Mac_key_on_a_german_keyboard(Key key, int code)
        => Assert.Equal(code, MacKeyboard.CodeOf(key, c => c switch { 8 => 'c', 16 => 'z', 6 => 'y', _ => null }));

    [Fact]
    public void Mac_key_on_a_keyboard_without_latin_letters()
        => Assert.Equal([0, 6, 16], new[] { Key.A, Key.Z, Key.Y }.Select(k => (int)MacKeyboard.CodeOf(k, _ => 'ж')));

    [Fact]
    public void Launch_agent_starts_the_app_at_login()
    {
        const string program = "/Users/a & b/<Apps>/Toolbox.app/Contents/MacOS/toolbox-desktop";
        var dict = XDocument.Parse(LaunchAgent.Content("test.toolbox", program)).Root!.Element("dict")!;
        var values = dict.Elements("key").ToDictionary(k => k.Value, k => (XElement)k.NextNode!);
        Assert.Equal("test.toolbox", values["Label"].Value);
        Assert.Equal([program], values["ProgramArguments"].Elements("string").Select(e => e.Value));
        Assert.Equal("true", values["RunAtLoad"].Name);
        Assert.False(values.ContainsKey("KeepAlive"));
    }

    [Theory]
    [InlineData("/opt/toolbox/toolbox-desktop", "\"/opt/toolbox/toolbox-desktop\"")]
    [InlineData("/home/a b/100%/x", "\"/home/a b/100%%/x\"")]
    [InlineData("""/a"b$c`d\e""", """
        "/a\\"b\\$c\\`d\\\\e"
        """)]
    public void Desktop_entry_quotes_the_path(string program, string exec)
    {
        var lines = DesktopEntry.Content(program).Split('\n');
        Assert.Equal("[Desktop Entry]", lines[0]);
        Assert.Contains("Type=Application", lines);
        Assert.Contains($"Exec={exec}", lines);
    }

    [Fact]
    public void Autostart_file_comes_and_goes()
    {
        var path = Path.Combine(_directory.Path, "noch nicht da", "app.plist");
        var autostart = new FileAutostart(path, "neu");
        Assert.False(autostart.Enabled);
        autostart.Enabled = false;
        autostart.Enabled = true;
        Assert.True(autostart.Enabled);
        Assert.Equal("neu", File.ReadAllText(path));

        // Von einer App an anderer Stelle: gilt nicht als eingeschaltet und lässt sich trotzdem entfernen.
        File.WriteAllText(path, "alt");
        Assert.False(autostart.Enabled);
        autostart.Enabled = false;
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Autostart_that_cannot_be_written_is_an_io_error()
    {
        var file = Path.Combine(_directory.Path, "datei");
        File.WriteAllText(file, "");
        var autostart = new FileAutostart(Path.Combine(file, "app.plist"), "neu");
        Assert.False(autostart.Enabled);
        Assert.ThrowsAny<IOException>(() => autostart.Enabled = true);
    }

    /// <summary>Verhält sich wie secret-tool und schreibt seine Argumente mit.</summary>
    private SecretTool Tool(string script)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Braucht eine Shell.");
        var path = Path.Combine(_directory.Path, "secret-tool");
        File.WriteAllText(path, $"#!/bin/sh\ncd '{_directory.Path}'\necho \"$@\" >> argumente\n{script}\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new SecretTool("toolbox-desktop", path);
    }

    [Fact]
    public void Secret_tool_gets_the_token_only_as_input()
    {
        var tool = Tool("""
            case $1 in
              store) cat > eintrag;;
              lookup) [ -f eintrag ] && cat eintrag;;
              clear) rm eintrag 2>/dev/null;;
            esac
            """);
        Assert.Null(tool.Read());
        tool.Delete();
        tool.Write(FakeToolbox.Secret);
        Assert.Equal(FakeToolbox.Secret, tool.Read());
        tool.Delete();
        Assert.Null(tool.Read());

        var arguments = File.ReadAllLines(Path.Combine(_directory.Path, "argumente"));
        Assert.Equal(6, arguments.Length);
        Assert.Contains("store --label=Toolbox application toolbox-desktop", arguments);
        Assert.DoesNotContain(arguments, a => a.Contains("tbx_"));
    }

    [Fact]
    public void Checking_the_store_leaves_the_entry_alone_and_nothing_behind()
    {
        var tool = Tool("""
            case $1 in
              store) cat > "eintrag-$4";;
              lookup) [ -f "eintrag-$3" ] && cat "eintrag-$3";;
              clear) rm "eintrag-$3" 2>/dev/null;;
            esac
            """);
        tool.Check();
        Assert.Empty(Directory.GetFiles(_directory.Path, "eintrag-*"));

        tool.Write(FakeToolbox.Secret);
        tool.Check();
        Assert.Equal(FakeToolbox.Secret, tool.Read());
        Assert.Equal("eintrag-toolbox-desktop", Path.GetFileName(Assert.Single(Directory.GetFiles(_directory.Path, "eintrag-*"))));
    }

    [Theory]
    [InlineData("lookup) echo gesperrt >&2; exit 1;; store) cat >/dev/null;;")]
    [InlineData("lookup) exit 1;; store) echo voll >&2; exit 1;;")]
    // Nimmt an, behält aber nichts.
    [InlineData("lookup) exit 1;; store) cat >/dev/null;;")]
    public void Check_notices_a_store_that_cannot_be_used(string cases)
        => Assert.Throws<SecretStoreException>(Tool($"case $1 in {cases} esac").Check);

    [Fact]
    public void Check_does_not_need_the_existing_entry()
        => Tool("""
            case $1 in
              lookup) [ $3 = toolbox-desktop ] && echo nein >&2 && exit 1; cat probe;;
              store) cat > probe;;
            esac
            """).Check();

    [Fact]
    public void Check_tells_what_went_wrong_first()
        => Assert.Equal("Die Anmeldung lässt sich auf diesem Rechner nicht aufbewahren.", Assert.Throws<SecretStoreException>(
            Tool("case $1 in store) cat >/dev/null;; lookup) echo anderes;; clear) echo nein >&2; exit 1;; esac").Check).Message);

    [Fact]
    public void Secret_tool_that_fails_is_explained()
    {
        var tool = Tool("echo 'Cannot autolaunch D-Bus' >&2; exit 1");
        foreach (var action in new Action[] { () => tool.Read(), () => tool.Write(FakeToolbox.Secret), tool.Delete })
        {
            var message = Assert.Throws<SecretStoreException>(action).Message;
            Assert.Equal("Der Schlüsselbund ist gesperrt oder läuft nicht.", message);
        }
    }

    [Fact]
    public void Missing_secret_tool_is_named()
        => Assert.Contains("secret-tool", Assert.Throws<SecretStoreException>(
            () => new SecretTool("toolbox-desktop", Path.Combine(_directory.Path, "fehlt")).Read()).Message);

    private static readonly PixelRect Left = new(0, 0, 1500, 1000);
    private static readonly PixelRect LeftArea = new(0, 30, 1500, 900);
    private static readonly PixelRect Above = new(200, -900, 1600, 900);
    private static readonly PixelRect AboveArea = new(200, -870, 1600, 870);

    /// <summary>Ein Fenster von 300 × 400 mit einem durchsichtigen Rand von 20 links und 10 oben.</summary>
    private static PixelPoint At(PixelRect? icon, PixelRect screen, PixelRect area)
        => Placement.At(icon, screen, area, new PixelRect(20, 10, 300, 400), 12);

    [Fact]
    public void Window_sits_below_the_icon()
        => Assert.Equal(new PixelPoint(1000 - 150 - 20, 30 + 12 - 10), At(new(985, 0, 30, 30), Left, LeftArea));

    [Fact]
    public void Window_sits_on_the_screen_of_the_icon()
        => Assert.Equal(new PixelPoint(1000 - 150 - 20, -870 + 12 - 10), At(new(985, -900, 30, 30), Above, AboveArea));

    [Fact]
    public void Window_never_leaves_the_screen()
    {
        Assert.Equal(1500 - 12 - 300 - 20, At(new(1460, 0, 30, 30), Left, LeftArea).X);
        Assert.Equal(12 - 20, At(new(0, 0, 30, 30), Left, LeftArea).X);
    }

    [Fact]
    public void Window_stays_clear_of_a_menu_bar_that_hides_itself()
        => Assert.Equal(30 + 12 - 10, At(new(985, 0, 30, 30), Left, Left).Y);

    [Fact]
    public void Without_an_icon_the_corner_at_the_bar()
    {
        Assert.Equal(new PixelPoint(1500 - 12 - 300 - 20, 30 + 12 - 10), At(null, Left, LeftArea));
        // Wie unter Windows: Leiste unten.
        Assert.Equal(
            new PixelPoint(1500 - 12 - 300 - 20, 950 - 12 - 400 - 10), At(null, Left, new(0, 0, 1500, 950)));
    }
}
