using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Die Seite des Moduls "dateien", mit seiner echten API und echten Dateien.</summary>
public abstract class DateienTest(Browsers browsers) : BrowserTest(browsers)
{
    /// <summary>So groß sind die Teile, die die Seite schickt.</summary>
    protected const int Part = 20_000_000;

    private readonly string _own = Directory.CreateTempSubdirectory("dateien-").FullName;

    private protected override ToolboxFactory CreateToolbox() => new(["dateien"])
    {
        Packages = ["probe"],
        Mcp = false,
        // Wie voll die Platte dieses Rechners ist, soll nicht zählen.
        ReplaceModuleServices = services => services.AddKeyedSingleton<Func<string, long>>("dateien", (_, _) => _ => 1L << 40),
    };

    /// <summary>
    /// Greift in Anfragen an die API ein, bevor die Toolbox sie sieht: im Kern statt im Browser, denn WebKit verliert beim Abfangen den
    /// Inhalt der Datei. Der zweite Wert lässt die Anfrage durch.
    /// </summary>
    protected Func<HttpContext, Func<Task>, Task>? Intercept { get; set; }

    protected string Folder => Path.Combine(Toolbox.ModulesDirectory, "dateien", "data", "dateien");

    protected static bool IsPart(HttpContext http) => http.Request.Method == "PUT";

    protected static string NameOf(HttpContext http) => $"{http.Request.Method} {http.Request.Path.Value}{http.Request.QueryString}";

    /// <summary>An welchen Stellen Teile begannen, in der Reihenfolge der Anfragen.</summary>
    protected long[] Offsets => [.. Requests.Where(r => r.StartsWith("PUT /api/dateien/", StringComparison.Ordinal))
        .Select(r => long.Parse(r[(r.IndexOf("offset=", StringComparison.Ordinal) + 7)..], CultureInfo.InvariantCulture))];

    protected int Created => Requests.Count(r => r is "POST /api/dateien/" or "POST /api/dateien");

    /// <summary>Öffnet die Seite, wenn diese Dateien schon da sind.</summary>
    private protected async Task<IFrame> OpenFilesAsync(string browser, int width = 1280, params Stored[] files)
    {
        var others = Toolbox.ReplaceServices;
        Toolbox.ReplaceServices = services =>
        {
            others?.Invoke(services);
            services.AddSingleton<IStartupFilter>(new Interceptor(this));
        };
        return await FilesAsync(await OpenAsync(browser, "/m/dateien", width, prepare: () => AddAsync(files)));
    }

    protected static async Task<IFrame> FilesAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync(".modul:not([hidden]) > iframe[title=Dateien]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForFunctionAsync("() => document.querySelector('.kit-drop') && !document.querySelector('.laden')");
        return frame;
    }

    /// <param name="Size">So groß behauptet der Eintrag zu sein, für die Anzeige.</param>
    private protected sealed record Stored(string Name, byte[]? Content = null, double AgeMinutes = 0, long? Size = null, string User = "anna")
    {
        public Guid Id { get; } = Guid.CreateVersion7(DateTimeOffset.UtcNow.AddMinutes(-AgeMinutes));
    }

    /// <summary>Direkt in die Datenbank, denn die API kennt kein anderes Alter.</summary>
    private protected async Task AddAsync(params Stored[] files)
    {
        // Ein Konto entsteht erst mit der ersten Anmeldung.
        foreach (var user in files.Select(file => file.User).Where(user => user != "anna").Distinct())
        {
            await SignInAsync(user);
            await SignInAsync("anna");
        }
        foreach (var file in files)
        {
            var created = DateTime.UtcNow.AddMinutes(-file.AgeMinutes);
            Directory.CreateDirectory(Folder);
            if (file.Content is { } content)
                await File.WriteAllBytesAsync(Path.Combine(Folder, $"{file.Id:n}.datei"), content, Ct);
            var size = file.Size ?? file.Content?.Length ?? 0;
            await SqlAsync("INSERT INTO dateien_files (Id, UserId, Name, Size, Received, CreatedAt, ExpiresAt) VALUES ($id, $user, $name, $size, $size, $created, $expires)",
                ("$id", Text(file.Id)), ("$user", Text(await Toolbox.UserId(file.User))), ("$name", file.Name), ("$size", size),
                ("$created", Text(created)), ("$expires", Text(created.AddDays(7))));
        }

        static string Text(object value) => value is DateTime time
            ? time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) : value.ToString()!.ToUpperInvariant();
    }

    /// <summary>Name, Größe, was da ist und die Prüfsumme des Inhalts, in der Reihenfolge der Einträge.</summary>
    protected async Task<string[]> StoredAsync(string user = "anna")
    {
        var rows = await SqlAsync(
            "SELECT Name || '|' || Size || '|' || Received || '|' || Id FROM dateien_files WHERE UserId = $user ORDER BY CreatedAt, Id",
            ("$user", (await Toolbox.UserId(user)).ToString().ToUpperInvariant()));
        return [.. rows.Select(row => row.Split('|')).Select(parts =>
        {
            var file = Path.Combine(Folder, $"{Guid.Parse(parts[3]):n}.datei");
            return $"{parts[0]}|{parts[1]}|{parts[2]}|{(File.Exists(file) ? HashOf(file) : "fehlt")}";
        })];
    }

    /// <summary>So sieht eine Datei aus, die ganz angekommen ist.</summary>
    protected static string Complete(string path)
    {
        var size = new FileInfo(path).Length;
        return $"{Path.GetFileName(path)}|{size}|{size}|{HashOf(path)}";
    }

    protected static string HashOf(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    /// <summary>Eine Datei auf diesem Rechner, wie der Nutzer sie auswählt.</summary>
    protected string OwnFile(string name, long size)
    {
        var path = Path.Combine(_own, name);
        using var file = File.Create(path);
        var random = new Random((int)size);
        var chunk = new byte[1 << 20];
        for (var left = size; left > 0; left -= chunk.Length)
        {
            random.NextBytes(chunk);
            file.Write(chunk, 0, (int)Math.Min(left, chunk.Length));
        }
        return path;
    }

    protected static Task ChooseAsync(IFrame frame, params string[] files)
        => frame.Locator("input[type=file]").SetInputFilesAsync(files);

    protected static ILocator Uploads(IFrame frame) => frame.Locator("#uploads li");

    protected static ILocator Files(IFrame frame) => frame.Locator("#dateien li");

    protected static ILocator Button(ILocator inside, string name)
        => inside.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    /// <summary>Wartet, bis genau diese Zeilen da sind: "Name: Angaben".</summary>
    protected static async Task ShowsAsync(IFrame frame, string section, params string[] expected)
    {
        const string rows = "section => [...document.querySelectorAll(`#${section} li .kit-text`)].map(row => `${row.querySelector('strong').textContent}: ${row.querySelector('.kit-note, .kit-message').textContent}`)";
        try
        {
            await frame.WaitForFunctionAsync(
                $"([section, all]) => JSON.stringify(({rows})(section)) === JSON.stringify(all)", new object[] { section, expected }, new() { PollingInterval = 50 });
        }
        catch (TimeoutException)
        {
            Assert.Equal(expected, await frame.EvaluateAsync<string[]>(rows, section));
        }
    }

    /// <summary>Die Pausen vor neuen Versuchen dauern sonst zusammen eine halbe Minute.</summary>
    protected static Task HurryAsync(IFrame frame)
        => frame.EvaluateAsync("() => { const wait = window.setTimeout; window.setTimeout = (run, time) => wait(run, time / 50); }");

    protected static Task HeardAsync(IPage page, string text)
        => page.WaitForFunctionAsync("text => document.querySelector('.nur-vorleser[role=status]').textContent === text", text);

    /// <summary>Was den Fokus hat: der Text eines Knopfs, sonst die id.</summary>
    protected static Task<string> FocusAsync(IFrame frame)
        => frame.EvaluateAsync<string>("() => document.activeElement.id || document.activeElement.textContent");

    /// <summary>Wechselt innerhalb der Toolbox zu einer anderen Seite.</summary>
    protected static async Task LeaveAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = "Tokens" }).ClickAsync();
        await page.WaitForURLAsync("**/tokens");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Neues Token" }).WaitForAsync();
    }

    protected static async Task<IFrame> ReturnAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = "Dateien" }).ClickAsync();
        return await FilesAsync(page);
    }

    protected static Task RefuseAsync(HttpContext http, int status, string? detail)
    {
        // Ohne "detail" wie von einem Proxy.
        http.Response.StatusCode = status;
        http.Response.ContentType = detail is null ? "text/html" : "application/problem+json";
        return http.Response.WriteAsync(detail is null ? "<h1>nginx</h1>" : System.Text.Json.JsonSerializer.Serialize(new { status, detail }));
    }

    /// <summary>Die Anfrage kommt an und wirkt, nur die Antwort geht verloren.</summary>
    protected static async Task LoseAnswerAsync(HttpContext http, Func<Task> next)
    {
        http.Features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(Stream.Null));
        await next();
        http.Abort();
    }

    protected async Task<List<string>> SqlAsync(string sql, params (string Name, object Value)[] values)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Toolbox.ModulesDirectory, "dateien", "data", "module.db"), Pooling = false,
        }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
            rows.Add(reader.GetString(0));
        return rows;
    }

    private sealed class Interceptor(DateienTest test) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, pipeline) => test.Intercept is { } intercept && http.Request.Path.StartsWithSegments("/api/dateien")
                ? intercept(http, () => pipeline(http)) : pipeline(http));
            next(app);
        };
    }
}
