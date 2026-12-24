using System.Net;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

public sealed class ConnectPageTests : WebTest
{
    private const string State = "sssssssssssssssssssssssssssssssssssssssssss";
    private const string Challenge = "ccccccccccccccccccccccccccccccccccccccccccc";

    private BunitNavigationManager Navigation => (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    private static string Query(string port = "54321", string state = State, string challenge = Challenge, string name = "MacBook")
        => $"connect?port={port}&state={state}&challenge={challenge}&name={Uri.EscapeDataString(name)}";

    private IRenderedComponent<Connect> Open(string address)
    {
        Navigation.NavigateTo(address);
        return Render<Connect>();
    }

    [Fact]
    public void Nothing_happens_without_a_click()
    {
        var before = Query();
        var page = Open(before);

        Assert.Equal("Desktop-App auf MacBook verbinden?", page.Find("h1").TextContent);
        Assert.Contains("nur, wenn du das gerade eben in der Desktop-App auf diesem Rechner gestartet hast", page.Markup);
        Assert.Empty(Api.Requests);
        Assert.EndsWith(before, Address);
    }

    [Fact]
    public void Click_fetches_a_code_and_takes_it_to_the_app()
    {
        var page = Open(Query());

        Button(page, "Verbinden").Click();

        page.WaitForAssertion(() => Assert.Equal($"http://127.0.0.1:54321/?code=einmal-code&state={State}", Address));
        Assert.Equal([$$"""POST /api/connect {"challenge":"{{Challenge}}","name":"MacBook"}"""], Api.Requests);
        // Am Router vorbei, und ohne dass diese Seite im Verlauf bleibt.
        var options = Navigation.History.First().Options;
        Assert.True(options.ForceLoad);
        Assert.True(options.ReplaceHistoryEntry);
        Assert.False(HasButton(page, "Verbinden"));
        Assert.Contains("Weiter in der Desktop-App", page.Markup);
    }

    [Fact]
    public async Task Second_click_asks_only_once()
    {
        var answer = new TaskCompletionSource();
        Api.Delay = _ => answer.Task;
        var page = Open(Query());
        var button = Button(page, "Verbinden");

        var first = button.ClickAsync();
        Assert.True(Button(page, "Verbinden").HasAttribute("disabled"));
        var second = page.InvokeAsync(() => page.Instance.ConnectAsync());
        answer.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(Api.Requests);
    }

    [Fact]
    public void Name_is_shown_only_as_text()
    {
        const string name = "<img src=x onerror=alert(1)><b>Mac</b>";

        var page = Open(Query(name: name));

        Assert.Equal($"Desktop-App auf {name} verbinden?", page.Find("h1").TextContent);
        Assert.Empty(page.FindAll("img, b"));
        // Schreibrichtungszeichen im Namen ordnen den Satz drumherum nicht um.
        Assert.Equal(name, page.Find("h1 bdi").TextContent);
    }

    public static TheoryData<string> BadLinks =>
    [
        "connect",
        Query(port: "1023"),
        Query(port: "65536"),
        Query(port: "0"),
        Query(port: "-54321"),
        Query(port: "+54321"),
        Query(port: "%2054321"),
        Query(port: "abc"),
        Query(port: "54321%40evil.example"),
        Query(port: "54321%2F..%2F"),
        Query(port: ""),
        Query(state: ""),
        Query(state: "a%26code%3Dfremd"),
        Query(state: new string('s', 44)),
        Query(state: new string('s', 129)),
        Query(challenge: ""),
        Query(challenge: "zu-kurz"),
        Query(challenge: new string('c', 44)),
        Query(name: ""),
        Query(name: " "),
        Query(name: new string('n', 81)),
        // Doppelt: Seite und App könnten sonst verschiedene Werte nehmen.
        Query() + "&port=54322",
        Query() + $"&state={State}",
        Query() + $"&challenge={Challenge}",
        Query() + "&name=Anderer",
        Query() + "&Port=54322",
    ];

    [Theory]
    [MemberData(nameof(BadLinks))]
    public void Broken_link_offers_no_button(string address)
    {
        var page = Open(address);

        Assert.Equal("Dieser Link ist unvollständig", page.Find("h1").TextContent);
        Assert.Empty(page.FindAll("button"));
        Assert.Empty(Api.Requests);
    }

    [Theory]
    [InlineData("1024")]
    [InlineData("65535")]
    public void Every_allowed_port_works(string port)
    {
        var page = Open(Query(port: port));

        Button(page, "Verbinden").Click();

        page.WaitForAssertion(() => Assert.StartsWith($"http://127.0.0.1:{port}/?code=", Address));
    }

    [Fact]
    public void Refusal_is_shown_and_can_be_retried()
    {
        Api.WriteError = (HttpStatusCode.BadRequest, "Das Modul „snippets“ ist nicht aktiv.");
        var page = Open(Query());

        Button(page, "Verbinden").Click();

        page.WaitForAssertion(() => Assert.Equal(
            "Das Modul „snippets“ ist nicht aktiv.", page.Find("[role=alert]").TextContent));
        Assert.False(Button(page, "Verbinden").HasAttribute("disabled"));
        Assert.EndsWith(Query(), Address);
    }

    [Fact]
    public void Ended_session_leads_to_the_login_and_back_with_the_query()
    {
        Api.SessionEnded = true;
        var page = Open(Query(name: "Büro & Mac"));

        Button(page, "Verbinden").Click();

        page.WaitForAssertion(() => Assert.EndsWith(
            $"login?returnUrl={Uri.EscapeDataString("/" + Query(name: "Büro & Mac"))}", Address));
    }
}
