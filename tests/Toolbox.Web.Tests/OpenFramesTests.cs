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

        await _frames.ClearAsync();

        Assert.Empty(_frames.All);
    }
}
