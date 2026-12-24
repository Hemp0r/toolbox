using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Web.Layout;

namespace Toolbox.Web.Tests;

public sealed class MainLayoutTests : WebTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Signing_out_removes_the_draft(bool sessionEnded)
    {
        var session = Services.GetRequiredService<Session>();
        session.Draft = "halb getippt";
        Api.SessionEnded = sessionEnded;
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Equal("Abgemeldet", layout.Find("h1").TextContent));
        Assert.Equal("", session.Draft);
        Assert.Equal(1, Calls("sessionStorage.removeItem"));
        Assert.Equal(0, Calls("sessionStorage.setItem"));
    }

    [Fact]
    public void Failed_signing_out_keeps_the_draft()
    {
        var session = Services.GetRequiredService<Session>();
        session.Draft = "halb getippt";
        Api.WriteError = (HttpStatusCode.ServiceUnavailable, "Gerade nicht.");
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Equal("Gerade nicht.", layout.Find("[role=alert]").TextContent));
        Assert.Equal("halb getippt", session.Draft);
    }

    [Fact]
    public void One_hidden_element_announces_results_even_repeated_ones()
    {
        var session = Services.GetRequiredService<Session>();
        var layout = Render<MainLayout>();
        Assert.Equal("", layout.Find("[role=status]").TextContent);

        session.Announce("Kopiert");
        layout.WaitForAssertion(() => Assert.Equal("Kopiert", layout.Find("[role=status]").TextContent));
        var renders = layout.RenderCount;
        session.Announce("Kopiert");

        // Vorleser melden nur Änderungen, deshalb muss auch dieselbe Meldung ein neues Element sein.
        layout.WaitForAssertion(() => Assert.True(layout.RenderCount > renders));
        Assert.Equal("Kopiert", layout.Find("[role=status]").TextContent);
    }
}
