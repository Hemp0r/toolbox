using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Layout;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Die Seite ohne Browser: was files.js täte, ist nachgestellt.</summary>
public sealed class FilesPageTests : WebTest
{
    private const int Part = UploadQueue.PartBytes;
    private const string Send = "toolbox.files.send";

    public FilesPageTests() => Api.OtherModules.Add(new ModuleInfo("dateien", true));

    private UploadQueue Queue => Services.GetRequiredService<UploadQueue>();

    private IRenderedComponent<Files> Open()
    {
        var page = Render<Files>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/dateien", Api.Requests));
        return page;
    }

    private void Add(IRenderedComponent<Files> page, params (string Name, long Size)[] files)
        => _ = page.InvokeAsync(() => Queue.AddAsync(
            [.. files.Select((file, index) => new PickedFile(index + 1, file.Name, file.Size))]));

    /// <summary>Antwort auf den Teil, der an dieser Stelle beginnt; offen, bis der Test sie gibt.</summary>
    private JSRuntimeInvocationHandler<PartResult> PartAt(long offset, int id = 1)
        => JSInterop.Setup<PartResult>(Send, call => call.Arguments[0] is int asked && asked == id
            && call.Arguments[2] is long at && at == offset);

    private void Arrives(JSRuntimeInvocationHandler<PartResult> part, long received)
    {
        Api.Receive(Api.Files[0].Id, received);
        part.SetResult(new PartResult(200, null));
    }

    private (string Url, long Offset, long Length)[] Sent()
        => [.. JSInterop.Invocations.Where(i => i.Identifier == Send)
            .Select(i => ((string)i.Arguments[1]!, (long)i.Arguments[2]!, (long)i.Arguments[3]!))];

    /// <summary>Lässt die Pausen vor neuen Versuchen vergehen.</summary>
    private async Task PassTimeUntil(Func<bool> done)
    {
        for (var i = 0; !done(); i++)
        {
            Assert.True(i < 200, "Das erwartete Ergebnis blieb aus.");
            Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        }
    }

    private static string[] Rows(IRenderedComponent<Files> page)
        => [.. page.FindAll(".zeile-text").Select(row => $"{row.QuerySelector("strong")!.TextContent}: {row.QuerySelector("div")!.TextContent}")];

    [Fact]
    public void Files_are_listed_with_download_link_and_limits()
    {
        var file = Api.AddFile("Urlaub.zip", 1_073_741_824, TimeSpan.FromHours(2));
        var page = Open();

        page.WaitForAssertion(() => Assert.Equal(["Urlaub.zip: 1,1 GB, vor 2 Std., noch 7 Tage"], Rows(page)));
        var link = page.Find("a.knopf-rand");
        Assert.Equal($"api/dateien/{file.Id}/content", link.GetAttribute("href"));
        Assert.Equal("Urlaub.zip", link.GetAttribute("download"));
        Assert.Contains("Bis 1 GB je Datei, nach 7 Tagen gelöscht. Belegt: 1,1 GB von 10 GB.", page.Find("#erlaubt").TextContent);
    }

    [Fact]
    public void Upload_starts_at_once_goes_in_parts_and_ends_in_the_list()
    {
        var said = Announcements();
        var page = Open();
        var (first, second, third) = (PartAt(0), PartAt(Part), PartAt(2 * Part));

        Add(page, ("gross.iso", 2 * Part + 5));
        page.WaitForAssertion(() => Assert.Equal(["gross.iso: 0 Byte von 40 MB, 0 %"], Rows(page)));
        page.InvokeAsync(() => Queue.ProgressAsync(1, 10_000_000));
        page.WaitForAssertion(() => Assert.Equal(["gross.iso: 10 MB von 40 MB, 24 %"], Rows(page)));
        Arrives(first, Part);
        page.WaitForAssertion(() => Assert.Equal(["gross.iso: 20 MB von 40 MB, 49 %"], Rows(page)));
        Arrives(second, 2 * Part);
        Arrives(third, 2 * Part + 5);

        page.WaitForAssertion(() => Assert.Equal(["gross.iso: 40 MB, gerade eben, noch 7 Tage"], Rows(page)));
        var url = $"api/dateien/{Api.Files[0].Id}/content?offset=";
        Assert.Equal([($"{url}0", 0, Part), ($"{url}{Part}", Part, Part), ($"{url}{2 * Part}", 2 * Part, 5)], Sent());
        Assert.Equal(["gross.iso hochgeladen"], said);
        // Sonst fragte der Browser beim Schließen noch nach.
        Assert.Equal(1, Calls("toolbox.files.remove"));
    }

    [Fact]
    public async Task Lost_connection_continues_where_the_server_is()
    {
        var page = Open();
        var (first, second) = (PartAt(0), PartAt(Part));
        Add(page, ("a.bin", Part + 5));
        page.WaitForAssertion(() => Assert.Single(Sent()));

        // Der Teil kam an, nur die Antwort nicht.
        Api.Receive(Api.Files[0].Id, Part);
        first.SetResult(new PartResult(0, null));
        await PassTimeUntil(() => Sent().Length == 2);
        Arrives(second, Part + 5);

        page.WaitForAssertion(() => Assert.Empty(Queue.Items));
        Assert.Equal([0, Part], Sent().Select(s => s.Offset));
    }

    [Theory]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData(413, null, "Der Reverse Proxy lässt keine Teile von 20 MB durch (client_max_body_size).")]
    [InlineData(507, "Auf dem Server ist kein Platz mehr.", "Auf dem Server ist kein Platz mehr.")]
    [InlineData(-2, null, "Die Datei lässt sich nicht lesen. Ist es ein Ordner, oder wurde sie inzwischen geändert?")]
    public async Task Failed_upload_says_why_and_can_be_retried(int status, string? detail, string message)
    {
        var page = Open();
        var part = PartAt(0);
        part.SetResult(new PartResult(status, detail));
        var other = PartAt(0, id: 2);
        Add(page, ("a.bin", 5), ("b.bin", 5));

        await PassTimeUntil(() => Rows(page)[0] == $"a.bin: {message}");
        // Nur ein Fehler im Netz lohnt neue Versuche, und die anderen Dateien kommen trotzdem dran.
        Assert.Equal(status == 0 ? 6 : 1, JSInterop.Invocations[Send].Count(i => i.Arguments[0] is 1));
        page.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations[Send], i => i.Arguments[0] is 2));
        other.SetResult(new PartResult(200, null));
        page.WaitForAssertion(() => Assert.Equal(["a.bin"], Queue.Items.Select(i => i.Name)));

        part.SetResult(new PartResult(200, null));
        Button(page, "Erneut versuchen").Click();
        page.WaitForAssertion(() => Assert.Empty(Queue.Items));
        Assert.Equal(2, Api.Requests.Count(r => r.StartsWith("POST /api/dateien", StringComparison.Ordinal)));
    }

    [Fact]
    public void Ended_session_pauses_all_uploads_until_the_user_retries()
    {
        var page = Open();
        var part = PartAt(0);
        part.SetResult(new PartResult(401, null));
        Add(page, ("a.bin", 5), ("b.bin", 5));

        page.WaitForAssertion(() => Assert.Contains("Melde dich in einem neuen Tab an", Rows(page)[0]));
        Assert.Equal("b.bin: 5 Byte, wartet", Rows(page)[1]);
        Assert.DoesNotContain("login", Address);
        part.SetResult(new PartResult(200, null));
        PartAt(0, id: 2).SetResult(new PartResult(200, null));
        Button(page, "Erneut versuchen").Click();

        page.WaitForAssertion(() => Assert.Empty(Queue.Items));
    }

    [Fact]
    public void Rejected_file_shows_the_reason_of_the_server()
    {
        var page = Open();
        Api.WriteError = (HttpStatusCode.RequestEntityTooLarge, "Eine Datei darf höchstens 1 GB groß sein.");

        Add(page, ("a.bin", 2_000_000_000));

        page.WaitForAssertion(() => Assert.Equal(["a.bin: Eine Datei darf höchstens 1 GB groß sein."], Rows(page)));
        Assert.Empty(Sent());
    }

    [Fact]
    public async Task File_gone_from_the_server_starts_again_from_the_beginning()
    {
        var page = Open();
        var part = PartAt(0);
        Add(page, ("a.bin", 5));
        page.WaitForAssertion(() => Assert.Single(Sent()));
        Api.Files.Clear();
        part.SetResult(new PartResult(404, null));

        await PassTimeUntil(() => Rows(page) is ["a.bin: Das gibt es nicht oder nicht mehr."]);
        part.SetResult(new PartResult(200, null));
        Button(page, "Erneut versuchen").Click();

        page.WaitForAssertion(() => Assert.Empty(Queue.Items));
        Assert.Single(Api.Files);
    }

    [Fact]
    public async Task Upload_continues_after_the_module_was_switched_off()
    {
        var page = Open();
        var part = PartAt(0);
        Add(page, ("a.bin", 5));
        page.WaitForAssertion(() => Assert.Single(Sent()));
        var index = Api.OtherModules.FindIndex(m => m.Id == "dateien");
        Api.OtherModules[index] = new("dateien", false);
        part.SetResult(new PartResult(404, null));

        await PassTimeUntil(() => Rows(page) is [var row] && row.StartsWith("a.bin: Das Modul „dateien“ ist nicht verfügbar.", StringComparison.Ordinal));
        Api.OtherModules[index] = new("dateien", true);
        part.SetResult(new PartResult(200, null));
        Button(page, "Erneut versuchen").Click();

        page.WaitForAssertion(() => Assert.Empty(Queue.Items));
        Assert.Single(Api.Requests, r => r.StartsWith("POST /api/dateien", StringComparison.Ordinal));
    }

    [Fact]
    public void Cancelled_upload_is_deleted_and_the_next_one_starts()
    {
        var page = Open();
        var part = PartAt(0);
        Add(page, ("a.bin", 5), ("b.bin", 5));
        page.WaitForAssertion(() => Assert.Single(Sent()));
        var id = Api.Files[0].Id;

        Button(page.FindAll("li")[0], "Abbrechen").Click();
        part.SetResult(new PartResult(-1, null));

        page.WaitForAssertion(() => Assert.Equal(2, Sent().Length));
        Assert.Contains($"DELETE /api/dateien/{id}", Api.Requests);
        Assert.Equal(["b.bin"], Queue.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Uploads_survive_leaving_the_page()
    {
        var page = Open();
        var part = PartAt(0);
        Add(page, ("a.bin", 5));
        page.WaitForAssertion(() => Assert.Single(Sent()));

        await page.Instance.DisposeAsync();
        part.SetResult(new PartResult(200, null));

        page.WaitForAssertion(() => Assert.Empty(Queue.Items));
        Assert.Equal(1, Calls("toolbox.files.detach"));
    }

    [Fact]
    public void Deleting_asks_first()
    {
        var file = Api.AddFile("a.bin", 5);
        var page = Open();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Löschen")));

        Button(page, "Löschen").Click();
        Assert.Single(Api.Files);
        Button(page, "Löschen").Click();

        page.WaitForAssertion(() => Assert.Contains("Noch keine Dateien.", page.Markup));
        Assert.Contains($"DELETE /api/dateien/{file.Id}", Api.Requests);
    }

    [Fact]
    public void Inactive_module_is_explained()
    {
        Api.OtherModules[0] = new ModuleInfo("dateien", false, "Der Ordner ist nicht beschreibbar.");

        var page = Open();

        page.WaitForAssertion(() => Assert.Contains("Der Ordner ist nicht beschreibbar.", page.Find(".hinweis").TextContent));
    }

    [Fact]
    public void Signing_out_cancels_uploads()
    {
        var page = Open();
        PartAt(0);
        Add(page, ("a.bin", 5));
        page.WaitForAssertion(() => Assert.Single(Sent()));
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Empty(Queue.Items));
        Assert.Equal(1, Calls("toolbox.files.remove"));
    }

    [Theory]
    [InlineData(0, "0 Byte")]
    [InlineData(999, "999 Byte")]
    [InlineData(1500, "1,5 KB")]
    [InlineData(999_999, "1 MB")]
    [InlineData(999_999_999, "1 GB")]
    public void Sizes_are_readable(long bytes, string text) => Assert.Equal(text, FileSize.Text(bytes));
}
