using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Toolbox.Host;

namespace Toolbox.Tests;

public class RequestLanguageTests
{
    [Theory]
    [InlineData("en;q=0.5,de", "de")]
    [InlineData("de;q=0.5,en-GB;q=0.8", "en-GB")]
    [InlineData("fr-FR,fr;q=0.9,de;q=0.2", "de")]
    [InlineData("fr", "en")]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("*", "en")]
    [InlineData(";;;", "en")]
    [InlineData("de;q=0", "en")]
    [InlineData("de;q=quatsch", "en")]
    public void Header_decides(string? header, string expected)
    {
        var context = new DefaultHttpContext();
        if (header is not null)
            context.Request.Headers.AcceptLanguage = header;

        Assert.Equal(expected, RequestLanguage.Choose(context.Request).Name);
    }

    [Fact]
    public async Task Two_requests_at_once_keep_their_language()
    {
        await using var toolbox = new ToolboxFactory();
        var client = await toolbox.CreateAdminClient("anna");

        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            // Geht dem Header des Clients vor.
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/modules/uploads/{Guid.NewGuid()}");
            request.Headers.Add("Accept-Language", i % 2 == 0 ? "de" : "en");
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }));

        Assert.All(answers.Index(), answer => Assert.Contains(
            answer.Index % 2 == 0 ? "Das gibt es nicht" : "This does not exist", answer.Item));
    }
}
