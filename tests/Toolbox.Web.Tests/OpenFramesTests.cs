using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;

namespace Toolbox.Web.Tests;

/// <summary>Welche Modulseiten offen bleiben. Was in ihnen weiterläuft, prüfen die Tests im Browser.</summary>
public sealed class OpenFramesTests : WebTest
{
    private readonly OpenFrames _frames;

    public OpenFramesTests() => _frames = Services.GetRequiredService<OpenFrames>();

    private ModulePage Page(string name, Guid? user = null) => new(name, "1.0.0", "/m-files/x/index.html", user ?? Api.User.Id, "anna", []);

    private OpenFrame OpenBusy(string id, string? name = null)
    {
        _frames.Show(id, Page(name ?? id), "");
        _frames.SetBusy(id, true);
        return _frames.Find(id)!;
    }

    [Fact]
    public void Fourth_hidden_page_closes_the_oldest_and_says_so()
    {
        var said = Announcements();
        foreach (var id in new[] { "a", "b", "c" })
            OpenBusy(id, id.ToUpperInvariant());
        // "a" war zwischendurch wieder zu sehen, am längsten unsichtbar ist jetzt "b".
        _frames.Show("a", Page("A"), "");
        OpenBusy("d", "D");
        Assert.Equal(["a", "b", "c", "d"], _frames.All.Select(frame => frame.Id));
        Assert.Empty(said);

        _frames.Hide();

        // Die Reihenfolge bleibt, sonst lüden die übrigen neu.
        Assert.Equal(["a", "c", "d"], _frames.All.Select(frame => frame.Id));
        Assert.All(_frames.All, frame => Assert.False(frame.Visible));
        Assert.Equal("„B“ hat im Hintergrund noch gearbeitet und wurde geschlossen. Das können höchstens 3 Module zugleich.", Assert.Single(said));
        Assert.Equal(said, _frames.Notices.Select(notice => notice.Text));
    }

    /// <summary>Wer nach seinem Upload sieht, will ihn nicht damit beenden. Unsichtbar sind danach nur drei.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void Returning_to_the_oldest_never_closes_it(bool leavingFirst)
    {
        var said = Announcements();
        var oldest = OpenBusy("a");
        foreach (var id in new[] { "b", "c", "d" })
            OpenBusy(id);

        // Die Seite versteckt die alte schon, während sie noch nach der neuen fragt.
        if (leavingFirst)
            _frames.Hide(except: "a");
        _frames.Show("a", Page("a"), "x");

        Assert.Same(oldest, _frames.Find("a"));
        Assert.Equal((true, "x"), (oldest.Visible, oldest.Path));
        Assert.Equal(["b", "c", "d"], _frames.All.Where(frame => !frame.Visible).Select(frame => frame.Id));
        Assert.Empty(said);
        Assert.Empty(_frames.Notices);
    }

    /// <summary>Er wollte zur ältesten zurück und hat es sich anders überlegt.</summary>
    [Fact]
    public void Turning_back_on_the_way_still_leaves_only_three()
    {
        foreach (var id in new[] { "a", "b", "c", "d" })
            OpenBusy(id);
        _frames.Hide(except: "a");
        Assert.Equal(4, _frames.All.Count);
        var changed = 0;
        _frames.Changed += () => changed++;

        _frames.Hide();

        Assert.Equal(["b", "c", "d"], _frames.All.Select(frame => frame.Id));
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Notice_stays_until_it_is_dismissed_or_someone_else_comes()
    {
        var said = Announcements();
        OpenBusy("a", "A");
        OpenBusy("b", "B");
        _frames.Hide();

        _frames.CloseForGrabbing("a");
        _frames.CloseForGrabbing("b");
        // Schon weg: nichts, was man melden müsste.
        _frames.CloseForGrabbing("a");

        Assert.Empty(_frames.All);
        Assert.Equal(
            ["„A“ wollte im Hintergrund die Tastatur übernehmen und wurde geschlossen. Einzelne Tasten können dort angekommen sein.",
                "„B“ wollte im Hintergrund die Tastatur übernehmen und wurde geschlossen. Einzelne Tasten können dort angekommen sein."],
            _frames.Notices.Select(notice => notice.Text));
        Assert.Equal(_frames.Notices.Select(notice => notice.Text), said);

        _frames.Dismiss(_frames.Notices[0]);
        Assert.StartsWith("„B“", Assert.Single(_frames.Notices).Text);
        await Services.GetRequiredService<Rights>().LoadAsync();
        Assert.Single(_frames.Notices);
        Api.User = Api.User with { Id = Guid.NewGuid() };
        await Services.GetRequiredService<Rights>().LoadAsync();
        Assert.Empty(_frames.Notices);
    }

    [Fact]
    public void Only_a_busy_page_stays_and_only_until_it_is_done()
    {
        _frames.Show("a", Page("A"), "");
        _frames.Hide();
        Assert.Empty(_frames.All);

        var busy = OpenBusy("a");
        _frames.Hide();
        Assert.Same(busy, Assert.Single(_frames.All));
        _frames.SetBusy("a", false);
        Assert.Empty(_frames.All);
    }

    [Fact]
    public void Visible_page_stays_when_it_is_done()
    {
        var frame = OpenBusy("a");

        _frames.SetBusy("a", false);

        Assert.Same(frame, Assert.Single(_frames.All));
        Assert.True(frame.Visible);
    }

    [Fact]
    public void Someone_else_never_gets_a_hidden_page_back()
    {
        var old = OpenBusy("a");
        OpenBusy("b");
        _frames.Hide();

        _frames.Show("a", Page("a", Guid.NewGuid()), "");

        Assert.NotSame(old, Assert.Single(_frames.All));
    }

    [Fact]
    public async Task Module_that_is_gone_closes_only_when_hidden()
    {
        Api.OtherModules.Add(new("b", true, Name: "B", HasPage: true, Version: "1.0.0"));
        OpenBusy("a");
        OpenBusy("b");
        // Nach der sichtbaren fragt ihre Seite selbst, damit dort steht, was los ist.
        OpenBusy("c");

        await Services.GetRequiredService<Rights>().LoadAsync();

        Assert.Equal(["b", "c"], _frames.All.Select(frame => frame.Id));
    }

    [Fact]
    public async Task Failed_check_closes_nothing()
    {
        OpenBusy("a");
        _frames.Hide();
        Api.SessionEnded = true;

        await Services.GetRequiredService<Rights>().LoadAsync();

        Assert.Single(_frames.All);
    }

    [Fact]
    public async Task Signing_out_closes_even_busy_pages()
    {
        OpenBusy("a");
        OpenBusy("b");
        _frames.CloseForGrabbing("a");

        await _frames.ClearAsync();

        Assert.Empty(_frames.All);
        Assert.Empty(_frames.Notices);
    }
}
