using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Die Seite des Moduls "snippets", mit seiner echten API.</summary>
public abstract class SnippetsTest(Browsers browsers) : BrowserTest(browsers)
{
    private protected override ToolboxFactory CreateToolbox() => new(["snippets"]) { Packages = ["probe"], Mcp = false };

    private protected sealed record Row(
        string Content, string? Title = null, double AgeMinutes = 0, bool Pinned = false);

    protected static ILocator Rows(IFrame frame) => frame.Locator(".zeile");

    protected static ILocator Button(ILocator inside, string name)
        => inside.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    protected static ILocator Button(IFrame inside, string name)
        => inside.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    protected static ILocator Field(IFrame frame) => frame.GetByRole(AriaRole.Textbox, new() { Name = "Neues Snippet" });

    protected static ILocator Alerts(IFrame frame) => frame.Locator(".fehler, .kit-message.error");

    /// <summary>Öffnet die Seite, wenn diese Snippets schon da sind.</summary>
    private protected async Task<IFrame> OpenSnippetsAsync(string browser, params Row[] rows)
        => await SnippetsAsync(await OpenAsync(browser, "/m/snippets", prepare: () => AddAsync(rows)));

    protected static async Task<IFrame> SnippetsAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync("iframe[title=Snippets]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForFunctionAsync("() => document.querySelector('.kasten') && !document.querySelector('.laden')");
        return frame;
    }

    /// <summary>Direkt in die Datenbank, denn die API kennt kein anderes Alter, und Hunderte einzeln dauern.</summary>
    private protected async Task AddAsync(params Row[] rows)
    {
        if (rows.Length == 0)
            return;
        var user = await Toolbox.UserId("anna");
        await using var connection = await ConnectAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        foreach (var row in rows)
        {
            var created = DateTime.UtcNow.AddMinutes(-row.AgeMinutes);
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO snippets_snippets (Id, UserId, Content, Size, Title, CreatedAt, ExpiresAt) "
                + "VALUES ($id, $user, $content, 1, $title, $created, $expires)";
            command.Parameters.AddWithValue("$id", Guid.CreateVersion7(created).ToString().ToUpperInvariant());
            command.Parameters.AddWithValue("$user", user.ToString().ToUpperInvariant());
            command.Parameters.AddWithValue("$content", row.Content);
            command.Parameters.AddWithValue("$title", (object?)row.Title ?? DBNull.Value);
            command.Parameters.AddWithValue("$created", Text(created));
            command.Parameters.AddWithValue("$expires", row.Pinned ? DBNull.Value : Text(created.AddDays(7)));
            await command.ExecuteNonQueryAsync(Ct);
        }
        await transaction.CommitAsync(Ct);

        static string Text(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
    }

    protected async Task<string[]> StoredAsync(string column = "Content")
    {
        await using var connection = await ConnectAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM snippets_snippets ORDER BY CreatedAt DESC, rowid DESC";
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct))
            values.Add(reader.IsDBNull(0) ? "–" : reader.GetString(0));
        return [.. values];
    }

    /// <summary>Was ein anderes Gerät inzwischen tut.</summary>
    protected async Task ElsewhereAsync(string sql)
    {
        await using var connection = await ConnectAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    protected static Task<string[]> PreviewsAsync(IFrame frame)
        => frame.EvaluateAsync<string[]>("() => [...document.querySelectorAll('.vorschau')].map(e => e.textContent)");

    /// <summary>Wartet, bis genau diese Vorschauen in dieser Reihenfolge da sind.</summary>
    protected static async Task ShowsAsync(IFrame frame, params string[] expected)
    {
        try
        {
            await frame.WaitForFunctionAsync(
                "all => JSON.stringify([...document.querySelectorAll('.vorschau')].map(e => e.textContent)) === JSON.stringify(all)", expected);
        }
        catch (TimeoutException)
        {
            Assert.Equal(expected, await PreviewsAsync(frame));
        }
    }

    protected static async Task ExpandAsync(IFrame frame, int row = 0) => await Button(Rows(frame).Nth(row), "Mehr").ClickAsync();

    /// <summary>Der Tab wird wieder sichtbar.</summary>
    protected static Task ReturnAsync(IFrame frame)
        => frame.EvaluateAsync("() => { document.dispatchEvent(new Event('visibilitychange')); }");

    /// <summary>Hält passende Anfragen an, bis der Test sie freigibt. Zurück kommt, wie viele schon warten.</summary>
    protected static async Task<Func<int>> HoldAsync(IPage page, string method, Task gate, int? status = null)
    {
        var held = 0;
        await page.RouteAsync("**/api/snippets**", async route =>
        {
            if (route.Request.Method != method)
            {
                await route.FallbackAsync();
                return;
            }
            Interlocked.Increment(ref held);
            await gate;
            if (status is { } code)
                await route.FulfillAsync(Problem(code, "Gerade nicht."));
            else
                await route.ContinueAsync();
        });
        return () => Volatile.Read(ref held);
    }

    protected static RouteFulfillOptions Problem(int status, string detail) => new()
    {
        Status = status,
        ContentType = "application/problem+json",
        Body = System.Text.Json.JsonSerializer.Serialize(new { status, detail }),
    };

    protected Task RefuseAsync(string method, int status, string detail)
        => Context.RouteAsync("**/api/snippets**", route => route.Request.Method == method
            ? route.FulfillAsync(Problem(status, detail)) : route.FallbackAsync());

    protected static Task HeardAsync(IPage page, string text)
        => page.WaitForFunctionAsync("text => document.querySelector('.nur-vorleser[role=status]').textContent === text", text);

    private async Task<SqliteConnection> ConnectAsync()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Toolbox.ModulesDirectory, "snippets", "data", "module.db"), Pooling = false,
        }.ConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }
}
