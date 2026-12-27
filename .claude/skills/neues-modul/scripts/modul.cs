// Legt ein Modul an oder erzeugt eine Migration. Aufruf ohne Argumente zeigt die Hilfe.
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

const string help = """
    dotnet run .claude/skills/neues-modul/scripts/modul.cs -- <Befehl>

      neu <Modul> [<Eintrag>]
          Legt src/Packages/Toolbox.<Modul> samt Seite und Tests an und trägt es in Toolbox.slnx ein.
          Tests und Image finden es von selbst.
          <Eintrag>  Einzahl der gespeicherten Sache; ohne sie bekommt das Modul keine Datenbank.
          Beispiel: neu Links Link

      migration <Modul> <Name>
          Erzeugt eine EF-Migration und stellt danach den normalen Zustand wieder her. Geht auch mit
          Modulen im Kern und in einem eigenen Ordner neben src.
          Beispiel: migration Links Initial
    """;

// Dieselben wie ModuleCatalog.ReservedIds.
string[] reserved = ["me", "modules", "tokens", "connect", "share", "core"];

try
{
    var root = FindRoot();
    if (args.FirstOrDefault(a => a.StartsWith("--")) is { } unknown)
        throw new UserError($"Unbekannte Option {unknown}.\n\n{help}");

    switch (args)
    {
        case ["neu", var module]:
            Create(root, module, null);
            return 0;
        case ["neu", var module, var entity]:
            Create(root, module, entity);
            return 0;
        case ["migration", var module, var name]:
            return Migrate(root, module, name);
        default:
            Console.Error.WriteLine(help);
            return 1;
    }
}
catch (UserError ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static string FindRoot()
{
    for (var folder = new DirectoryInfo(Environment.CurrentDirectory); folder is not null; folder = folder.Parent)
        if (File.Exists(Path.Combine(folder.FullName, "Toolbox.slnx")))
            return folder.FullName;
    throw new UserError("Bitte im Repository der Toolbox aufrufen (Toolbox.slnx nicht gefunden).");
}

void Create(string root, string module, string? entity)
{
    if (!Regex.IsMatch(module, @"^[A-Z][A-Za-z0-9]*\z"))
        throw new UserError($"\"{module}\" geht nicht: nur A-Z, a-z und 0-9, beginnend mit einem Großbuchstaben, z. B. Links.");
    if (entity is not null && (!Regex.IsMatch(entity, @"^[A-Z][A-Za-z0-9]*\z") || entity == module))
        throw new UserError($"\"{entity}\" geht nicht als Eintrag: gleiche Regeln wie beim Modul, aber ein anderer Name, z. B. Link.");
    var id = module.ToLowerInvariant();
    if (reserved.Contains(id))
        throw new UserError($"Die ID \"{id}\" ist für den Kern reserviert.");

    if (id.Length > 32)
        throw new UserError($"\"{module}\" ist zu lang: höchstens 32 Zeichen.");

    var project = $"src/Packages/Toolbox.{module}";
    var tests = $"tests/Toolbox.Tests/{module}Tests.cs";
    // Ohne Groß-/Kleinschreibung: daraus würde dieselbe ID. In "src" liegen die Teile des Kerns, deren Namensräume
    // schon vergeben sind.
    foreach (var folder in new[] { "src", "src/Modules", "src/Packages" })
        if (Directory.GetDirectories(Path.Combine(root, folder)).Select(Path.GetFileName)
            .FirstOrDefault(name => $"Toolbox.{module}".Equals(name, StringComparison.OrdinalIgnoreCase)) is { } taken)
            throw new UserError($"{folder}/{taken} gibt es schon.");
    if (File.Exists(Path.Combine(root, tests)))
        throw new UserError($"{tests} gibt es schon.");

    // Erst alles im Speicher: fehlt die Stelle zum Eintragen, bleibt das Repository unverändert.
    var files = new Dictionary<string, string>
    {
        [$"{project}/Toolbox.{module}.csproj"] = Fill(Templates.Project),
        [$"{project}/module.json"] = Fill(entity is null ? Templates.Manifest : Templates.DbManifest),
        [$"{project}/Program.cs"] = Fill(Templates.Program),
        [$"{project}/web/index.html"] = Fill(entity is null ? Templates.Page : Templates.DbPage),
        [$"{project}/de.json"] = Fill(entity is null ? Templates.German : Templates.DbGerman),
        [$"{project}/web/seite.js"] = Fill(entity is null ? Templates.Script : Templates.DbScript),
        [$"{project}/{module}Module.cs"] = Fill(entity is null ? Templates.Module : Templates.DbModule),
        [tests] = Fill(entity is null ? Templates.Tests : Templates.DbTests),
        ["Toolbox.slnx"] = AddToSolution(),
    };
    if (entity is not null)
    {
        files[$"{project}/web/texte.js"] = Fill(Templates.DbTexts);
        files[$"{project}/{entity}.cs"] = Fill(Templates.Entity);
        files[$"{project}/{module}DbContext.cs"] = Fill(Templates.DbContext);
        files[$"{project}/{entity}Service.cs"] = Fill(Templates.Service);
        files[$"{project}/{entity}Endpoints.cs"] = Fill(Templates.Endpoints);
        files[$"{project}/{entity}Tools.cs"] = Fill(Templates.Tools);
    }

    foreach (var (path, content) in files)
    {
        var target = Path.Combine(root, path);
        var verb = File.Exists(target) ? "geändert" : "angelegt";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content);
        Console.WriteLine($"{verb}  {path}");
    }
    if (entity is not null)
        Console.WriteLine($"\nNoch ohne Migration. Erst die Felder in {entity}.cs festlegen, dann: migration {module} Initial");

    string Fill(string template) => template
        .Replace("__Module__", module).Replace("__id__", id).Replace("__Entity__", entity) + "\n";

    // Nach dem Alphabet statt am Ende: so treffen sich zwei neue Module seltener in derselben Zeile.
    string AddToSolution()
    {
        const string marker = "<Project Path=\"src/Packages/";
        var text = File.ReadAllText(Path.Combine(root, "Toolbox.slnx"));
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split(newLine).ToList();
        var line = $"    <Project Path=\"{project}/Toolbox.{module}.csproj\" />";
        var last = lines.FindLastIndex(l => l.Contains(marker));
        if (last < 0)
            throw new UserError($"In Toolbox.slnx fehlt eine Zeile mit '{marker}', bei der das Modul eingetragen wird. Nichts geändert.");
        var next = lines.FindIndex(
            l => l.Contains(marker) && string.Compare(l, line, StringComparison.OrdinalIgnoreCase) > 0);
        lines.Insert(next < 0 ? last + 1 : next, line);
        return string.Join(newLine, lines);
    }
}

static int Migrate(string root, string module, string name)
{
    // Unter src/Packages, src/Modules oder in einem eigenen Ordner neben "src".
    var project = new[] { Path.Combine(root, "src"), root }.SelectMany(Directory.GetDirectories)
        .Select(folder => Path.GetRelativePath(root, Path.Combine(folder, $"Toolbox.{module}")))
        .FirstOrDefault(folder => File.Exists(Path.Combine(root, folder, $"{module}DbContext.cs")))
        ?? throw new UserError($"Toolbox.{module}/{module}DbContext.cs gibt es in keinem Modulordner.");
    var further = Directory.Exists(Path.Combine(root, project, "Migrations"));

    int code;
    try
    {
        code = Run("tool", "restore") is not 0 and var failed ? failed
            : RunEf("restore", project) is not 0 and var restore ? restore
            : RunEf("ef", "migrations", "add", name, "-p", project);
    }
    finally
    {
        // Sonst baut das Modul weiter mit den Bibliotheken für "dotnet ef".
        if (Run("restore", project) != 0)
            Console.Error.WriteLine($"Bitte von Hand nachholen: dotnet restore {project}");
    }
    if (code == 0 && further && File.Exists(Path.Combine(root, project, "module.json")))
        Console.WriteLine($"\nLief das Modul schon irgendwo? Dann in {project}/module.json \"dataVersion\" und \"version\" "
            + "erhöhen, sonst läuft die Migration dort nie.");
    return code;

    int Run(params string[] arguments) => Start(arguments, ef: false);
    int RunEf(params string[] arguments) => Start(arguments, ef: true);

    int Start(string[] arguments, bool ef)
    {
        var start = new ProcessStartInfo("dotnet", arguments) { WorkingDirectory = root };
        if (ef)
            start.Environment["EfTools"] = "true";
        else
            start.Environment.Remove("EfTools");
        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }
}

sealed class UserError(string message) : Exception(message);

static class Templates
{
    // Alles Weitere steht in src/Packages/Directory.Build.props und .targets.
    public const string Project = """
        <Project Sdk="Microsoft.NET.Sdk" />
        """;

    public const string Manifest = """
        {
          "contract": "1.0",
          "id": "__id__",
          "name": "__Module__",
          "description": "Greets you.",
          "version": "1.0.0",
          "run": "Toolbox.__Module__.dll",
          "page": "web/index.html",
          "translations": {
            "de": { "description": "Begrüßt dich." }
          }
        }
        """;

    public const string DbManifest = """
        {
          "contract": "1.0",
          "id": "__id__",
          "name": "__Module__",
          "description": "Remembers entries with a title.",
          "version": "1.0.0",
          "run": "Toolbox.__Module__.dll",
          "page": "web/index.html",
          "dataVersion": 1,
          "translations": {
            "de": { "description": "Merkt sich Einträge mit einem Titel." }
          }
        }
        """;

    // Im Code steht Englisch als T($"…"), hier die Übersetzung.
    public const string German = """
        {
          "Hello {0}": "Hallo {0}"
        }
        """;

    public const string DbGerman = """
        {
          "A title is required.": "Ein Titel ist erforderlich.",
          "At most {0} characters are allowed.": "Erlaubt sind höchstens {0} Zeichen.",
          "Deleted.": "Gelöscht.",
          "Each user can have at most {0} entries. Please delete old ones first.": "Je Nutzer sind höchstens {0} Einträge möglich. Bitte zuerst alte löschen."
        }
        """;

    public const string Program = """
        using Toolbox.Module;
        using Toolbox.__Module__;

        return await ModuleProgram.RunAsync(new __Module__Module());
        """;

    public const string Page = """
        <!doctype html>
        <html lang="en">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>__Module__</title>
            <link rel="stylesheet" href="kit/kit.css">
            <script type="module" src="seite.js"></script>
        </head>
        <body>
            <h1>__Module__</h1>
            <div id="gruss"></div>
        </body>
        </html>
        """;

    public const string Script = """
        import { api, language } from './_toolbox/v1/sdk.js';
        import { el, message } from './kit/kit.js';

        document.documentElement.lang = language;
        const greeting = document.getElementById('gruss');

        try {
            greeting.replaceChildren(el('p', null, await (await api.get('')).text()));
        } catch (error) {
            greeting.replaceChildren(message(error.detail, { error: true }));
        }
        """;

    public const string DbPage = """
        <!doctype html>
        <html lang="en">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>__Module__</title>
            <link rel="stylesheet" href="kit/kit.css">
            <script type="module" src="seite.js"></script>
        </head>
        <body hidden>
            <h1>__Module__</h1>
            <form class="kit-form" id="neu">
                <label class="kit-field"><span data-t>Title</span><input name="title" autocomplete="off" required maxlength="200"></label>
                <button class="kit-button primary" data-t>Create</button>
            </form>
            <div id="meldung"></div>
            <ul class="kit-list" id="liste"></ul>
            <p id="leer" hidden data-t>No entries yet.</p>
        </body>
        </html>
        """;

    public const string DbScript = """
        import { api, language } from './_toolbox/v1/sdk.js';
        import { confirmButton, el, message } from './kit/kit.js';
        import { t, translatePage } from './texte.js';

        translatePage();

        const form = document.getElementById('neu');
        const field = form.elements.title;
        const button = form.querySelector('button');
        const status = document.getElementById('meldung');
        const list = document.getElementById('liste');
        const empty = document.getElementById('leer');

        form.addEventListener('submit', async event => {
            event.preventDefault();
            button.disabled = true;
            try {
                await api.post('', { title: field.value });
                field.value = '';
                await load();
                show(t('Created.'));
            } catch (error) {
                show(error.detail, true);
            } finally {
                button.disabled = false;
                field.focus();
            }
        });

        await load().catch(error => show(error.detail, true));

        async function load() {
            const entries = await (await api.get('')).json();
            list.replaceChildren(...entries.map(row));
            empty.hidden = entries.length > 0;
        }

        function row({ id, title, createdAt }) {
            // Alle Knöpfe heißen gleich. Welcher Eintrag gemeint ist, sagt Vorlesern "describedBy".
            const name = `titel-${id}`;
            return el('li', null,
                el('span', { class: 'kit-text', id: name }, title),
                el('span', null, new Date(createdAt).toLocaleDateString(language, { dateStyle: 'medium' })),
                confirmButton(t('Delete'), t('Delete this entry?'), async () => {
                    await api.delete(id);
                    await load();
                    show(t('Deleted.'));
                    // Der Knopf mit dem Fokus ist weg.
                    field.focus();
                }, { describedBy: name }));
        }

        function show(text, error = false) {
            status.replaceChildren(message(text, { error }));
        }
        """;

    public const string DbTexts = """
        // Im Code und in index.html steht Englisch, hier die Übersetzung. Was fehlt, erscheint auf Englisch.
        import { language } from './_toolbox/v1/sdk.js';

        const GERMAN = {
            'Create': 'Anlegen',
            'Created.': 'Angelegt.',
            'Delete': 'Löschen',
            'Delete this entry?': 'Diesen Eintrag löschen?',
            'Deleted.': 'Gelöscht.',
            'No entries yet.': 'Noch keine Einträge.',
            'Title': 'Titel',
        };

        /** Für {0} usw. stehen danach die Werte. */
        export function t(english, ...values) {
            const text = language === 'de' ? GERMAN[english] ?? english : english;
            return text.replace(/\{(\d+)\}/g, (_, index) => values[index]);
        }

        /** Übersetzt, was in index.html steht, und zeigt die Seite erst dann. */
        export function translatePage() {
            document.documentElement.lang = language;
            for (const element of document.querySelectorAll('[data-t]'))
                element.textContent = t(element.textContent);
            document.body.hidden = false;
        }
        """;

    public const string Module = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Toolbox.Abstractions;

        namespace Toolbox.__Module__;

        public sealed class __Module__Module : IModule
        {
            public string Id => "__id__";

            public void ConfigureServices(IServiceCollection services, IConfiguration config)
            {
            }

            public void MapEndpoints(RouteGroupBuilder group)
                => group.MapGet("/", (ICurrentUser user) => T($"Hello {user.Name}").ToString());

            public void MapTools(ModuleTools tools)
                => tools.Read("__id___greeting", "Greets the user.", (ICurrentUser user) => T($"Hello {user.Name}").ToString());
        }
        """;

    public const string DbModule = """
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Toolbox.Abstractions;

        namespace Toolbox.__Module__;

        public sealed class __Module__Module : IModule
        {
            public string Id => "__id__";

            public void ConfigureServices(IServiceCollection services, IConfiguration config)
            {
                services.AddModuleDbContext<__Module__DbContext>(Id);
                services.AddScoped<__Entity__Service>();
            }

            public void MapEndpoints(RouteGroupBuilder group) => group.Map__Entity__Endpoints();

            public void MapTools(ModuleTools tools) => tools.Map__Entity__Tools();
        }
        """;

    public const string Entity = """
        namespace Toolbox.__Module__;

        public class __Entity__
        {
            public Guid Id { get; set; }
            public Guid UserId { get; set; }
            public required string Title { get; set; }
            public DateTime CreatedAt { get; set; }
        }

        public sealed record Create__Entity__(string Title);

        public sealed record __Entity__Dto(Guid Id, string Title, DateTime CreatedAt);
        """;

    public const string DbContext = """
        using Microsoft.EntityFrameworkCore;
        using Microsoft.EntityFrameworkCore.Design;
        using Toolbox.Abstractions;

        namespace Toolbox.__Module__;

        public sealed class __Module__DbContext(DbContextOptions<__Module__DbContext> options)
            : ModuleDbContext(options, "__id__")
        {
            public DbSet<__Entity__> __Module__ => Set<__Entity__>();

            protected override void BuildModel(ModelBuilder model)
                => model.Entity<__Entity__>(entity =>
                {
                    // Das Präfix "__id___" setzt ModuleDbContext davor.
                    entity.ToTable("__id__");
                    entity.HasIndex(e => new { e.UserId, e.CreatedAt });
                });
        }

        /// <summary>Nur für "dotnet ef": erzeugt Migrationen, ohne den Kern zu starten.</summary>
        internal sealed class __Module__DbContextFactory : IDesignTimeDbContextFactory<__Module__DbContext>
        {
            public __Module__DbContext CreateDbContext(string[] args)
            {
                var options = new DbContextOptionsBuilder<__Module__DbContext>()
                    .UseSqlite(
                        "Data Source=design-time.db",
                        sqlite => sqlite.MigrationsHistoryTable("__id_____EFMigrationsHistory"));
                return new __Module__DbContext(options.Options);
            }
        }
        """;

    public const string Service = """
        using Microsoft.EntityFrameworkCore;
        using Toolbox.Abstractions;

        namespace Toolbox.__Module__;

        /// <summary>
        /// Alles, was man mit den eigenen Einträgen tun kann, für Routen und MCP-Werkzeuge gleich.
        /// Lehnt mit <see cref="RejectedException"/> ab.
        /// </summary>
        internal sealed class __Entity__Service(__Module__DbContext db, ICurrentUser user, TimeProvider time)
        {
            private const int MaxTitleLength = 200;
            private const int MaxPerUser = 1000;

            public async Task<__Entity__Dto> CreateAsync(Create__Entity__ request, CancellationToken ct)
            {
                // Aus JSON kann trotz des Typs auch null ankommen.
                if (string.IsNullOrWhiteSpace(request.Title))
                    throw new RejectedException(T($"A title is required."), field: "title");
                if (request.Title.Length > MaxTitleLength)
                    throw new RejectedException(T($"At most {MaxTitleLength} characters are allowed."), field: "title");

                var entry = new __Entity__
                {
                    Id = Guid.CreateVersion7(),
                    UserId = user.Id,
                    Title = request.Title,
                    CreatedAt = time.GetUtcNow().UtcDateTime,
                };

                // Sperrt SQLite von Anfang an zum Schreiben: gleichzeitige Anfragen prüfen nacheinander.
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                if (await Own().CountAsync(ct) >= MaxPerUser)
                    throw new RejectedException(
                        T($"Each user can have at most {MaxPerUser} entries. Please delete old ones first."), 409);
                db.__Module__.Add(entry);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return ToDto(entry);
            }

            public async Task<__Entity__Dto[]> ListAsync(CancellationToken ct)
            {
                var entries = await Own()
                    .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
                    .ToListAsync(ct);
                return [.. entries.Select(ToDto)];
            }

            public async Task<__Entity__Dto> GetAsync(Guid id, CancellationToken ct)
                => ToDto(await Own().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw RejectedException.NotFound());

            public async Task DeleteAsync(Guid id, CancellationToken ct)
            {
                if (await Own().Where(e => e.Id == id).ExecuteDeleteAsync(ct) == 0)
                    throw RejectedException.NotFound();
            }

            /// <summary>Jede Abfrage geht hierüber, damit niemand fremde Einträge sieht.</summary>
            private IQueryable<__Entity__> Own() => db.__Module__.Where(e => e.UserId == user.Id);

            private static __Entity__Dto ToDto(__Entity__ e) => new(e.Id, e.Title, e.CreatedAt);
        }
        """;

    public const string Endpoints = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Routing;

        namespace Toolbox.__Module__;

        /// <summary>Die Routen unter /api/__id__.</summary>
        internal static class __Entity__Endpoints
        {
            public static void Map__Entity__Endpoints(this RouteGroupBuilder group)
            {
                group.MapPost("/", async (Create__Entity__ request, __Entity__Service entries, CancellationToken ct) =>
                {
                    var created = await entries.CreateAsync(request, ct);
                    return Results.Created($"/api/__id__/{created.Id}", created);
                });
                group.MapGet("/", (__Entity__Service entries, CancellationToken ct) => entries.ListAsync(ct));
                group.MapGet("/{id:guid}", (Guid id, __Entity__Service entries, CancellationToken ct) => entries.GetAsync(id, ct));
                group.MapDelete("/{id:guid}", async (Guid id, __Entity__Service entries, CancellationToken ct) =>
                {
                    await entries.DeleteAsync(id, ct);
                    return Results.NoContent();
                });
            }
        }
        """;

    public const string Tools = """
        using System.ComponentModel;
        using Toolbox.Abstractions;

        namespace Toolbox.__Module__;

        /// <summary>Was KI-Agenten damit tun können. Den MCP-Server stellt der Kern.</summary>
        internal static class __Entity__Tools
        {
            private const string IdText = "ID from __id___list";

            public static void Map__Entity__Tools(this ModuleTools tools)
            {
                tools.Read("__id___list", "Lists the user's entries, newest first.",
                    (__Entity__Service entries, CancellationToken ct) => entries.ListAsync(ct));

                tools.Read("__id___get", "Returns one entry.",
                    ([Description(IdText)] Guid id, __Entity__Service entries, CancellationToken ct) => entries.GetAsync(id, ct));

                tools.Write("__id___create", "Creates an entry.",
                    ([Description("Title, at most 200 characters")] string title, __Entity__Service entries, CancellationToken ct)
                        => entries.CreateAsync(new Create__Entity__(title), ct));

                tools.Write("__id___delete", "Deletes an entry permanently.",
                    async ([Description(IdText)] Guid id, __Entity__Service entries, CancellationToken ct) =>
                    {
                        await entries.DeleteAsync(id, ct);
                        return T($"Deleted.");
                    },
                    destructive: true);
            }
        }
        """;

    public const string Tests = """
        using System.Net;
        using ModelContextProtocol.Protocol;

        namespace Toolbox.Tests;

        public sealed class __Module__Tests : IDisposable
        {
            private const string Url = "/api/__id__";

            private readonly ToolboxFactory _factory = new(["good", "__id__"]);

            public void Dispose() => _factory.Dispose();

            private static CancellationToken Ct => TestContext.Current.CancellationToken;

            [Fact]
            public async Task Greets_the_signed_in_user()
            {
                var client = await _factory.CreateTokenClient("anna", "__id__");

                Assert.Equal("Hello anna", await Greet(client, "en"));
                Assert.Equal("Hallo anna", await Greet(client, "de"));
            }

            private static async Task<string> Greet(HttpClient client, string language)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, Url) { Headers = { { "Accept-Language", language } } };
                return await (await client.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct);
            }

            [Fact]
            public async Task Agent_can_greet()
            {
                await using var agent = await _factory.CreateMcpClient("anna", "__id__", write: false);

                var result = await agent.CallToolAsync("__id___greeting", cancellationToken: Ct);

                Assert.Equal("Hallo anna", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            }

            [Fact]
            public async Task Requires_a_token_for_this_module()
            {
                var other = await _factory.CreateTokenClient("anna", "good");

                Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().GetAsync(Url, Ct)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Url, Ct)).StatusCode);
            }
        }
        """;

    public const string DbTests = """
        using System.Net;
        using System.Net.Http.Json;
        using System.Text.Json;
        using ModelContextProtocol;
        using ModelContextProtocol.Client;
        using ModelContextProtocol.Protocol;

        namespace Toolbox.Tests;

        public sealed class __Module__Tests : IDisposable
        {
            private const string Url = "/api/__id__";

            private readonly ToolboxFactory _factory = new(["good", "__id__"]);

            public void Dispose() => _factory.Dispose();

            // Bewusst nachgebaut statt aus dem Modul referenziert: das prüft die Form der API.
            private sealed record Create__Entity__(string? Title);

            private sealed record __Entity__Dto(Guid Id, string Title, DateTime CreatedAt);

            private static CancellationToken Ct => TestContext.Current.CancellationToken;

            [Fact]
            public async Task Created_entries_are_listed_newest_first()
            {
                var client = await Client();

                var first = await Create(client, new Create__Entity__("eins"));
                _factory.Clock.Advance(TimeSpan.FromSeconds(1));
                var second = await Create(client, new Create__Entity__("zwei"));

                Assert.Equal([second, first], await List(client));
                Assert.Equal(first, await client.GetFromJsonAsync<__Entity__Dto>($"{Url}/{first.Id}", Ct));
            }

            [Fact]
            public async Task Foreign_entry_returns_404()
            {
                var anna = await Client();
                var ben = await Client("ben");
                var created = await Create(anna, new Create__Entity__("privat"));
                var url = $"{Url}/{created.Id}";

                Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync(url, Ct)).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync(url, Ct)).StatusCode);
                Assert.Empty(await List(ben));
                Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(url, Ct)).StatusCode);
                Assert.Empty(await List(anna));
            }

            [Fact]
            public async Task Invalid_input_returns_400()
            {
                var client = await Client();

                foreach (var title in new[] { null, "", " ", new string('t', 201) })
                {
                    var response = await client.PostAsJsonAsync(Url, new Create__Entity__(title), Ct);

                    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                    Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
                }
                Assert.Empty(await List(client));
            }

            [Fact]
            public async Task At_most_1000_entries_per_user_even_in_parallel()
            {
                var client = await Client();

                var codes = new System.Collections.Concurrent.ConcurrentBag<HttpStatusCode>();
                await Parallel.ForAsync(0, 1005, Ct, async (i, ct) => codes.Add(
                    (await client.PostAsJsonAsync(Url, new Create__Entity__($"{i}"), ct)).StatusCode));

                Assert.Equal(1000, codes.Count(code => code == HttpStatusCode.Created));
                Assert.Equal(5, codes.Count(code => code == HttpStatusCode.Conflict));
                await Create(await Client("ben"), new Create__Entity__("x"));
            }

            [Fact]
            public async Task Agent_works_with_own_entries_only()
            {
                await using var anna = await _factory.CreateMcpClient("anna", "__id__", write: true);
                await using var ben = await _factory.CreateMcpClient("ben", "__id__", write: true);
                var client = await Client();

                await Call(anna, "__id___create", new() { ["title"] = "eins" });
                var entry = Assert.Single(await List(client));
                var id = new Dictionary<string, object?> { ["id"] = entry.Id };

                Assert.Equal([entry], Read<__Entity__Dto[]>(await Call(anna, "__id___list")));
                Assert.Equal(entry, Read<__Entity__Dto>(await Call(anna, "__id___get", id)));
                Assert.Empty(Read<__Entity__Dto[]>(await Call(ben, "__id___list")));
                Assert.True((await Call(ben, "__id___get", id)).IsError);
                Assert.True((await Call(ben, "__id___delete", id)).IsError);
                Assert.True((await Call(anna, "__id___create", new() { ["title"] = "" })).IsError);
                Assert.Equal([entry], await List(client));
                await Call(anna, "__id___delete", id);
                Assert.Empty(await List(client));
            }

            [Fact]
            public async Task Read_only_agent_cannot_change_anything()
            {
                await using var agent = await _factory.CreateMcpClient("anna", "__id__", write: false);

                Assert.Equal(["__id___get", "__id___list"],
                    (await agent.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order());
                await Assert.ThrowsAnyAsync<McpException>(
                    () => Call(agent, "__id___create", new() { ["title"] = "eins" }));
                Assert.Empty(await List(await Client()));
            }

            [Fact]
            public async Task Requires_a_token_for_this_module()
            {
                var other = await _factory.CreateTokenClient("anna", "good");

                Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateAnonymousClient().GetAsync(Url, Ct)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Url, Ct)).StatusCode);
            }

            private Task<HttpClient> Client(string name = "anna") => _factory.CreateTokenClient(name, "__id__");

            private static async Task<CallToolResult> Call(
                McpClient agent, string tool, Dictionary<string, object?>? arguments = null)
                => await agent.CallToolAsync(tool, arguments, cancellationToken: Ct);

            private static T Read<T>(CallToolResult result)
                => JsonSerializer.Deserialize<T>(
                    Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, JsonSerializerOptions.Web)!;

            private static async Task<__Entity__Dto> Create(HttpClient client, Create__Entity__ request)
            {
                var response = await client.PostAsJsonAsync(Url, request, Ct);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<__Entity__Dto>(Ct))!;
            }

            private static async Task<__Entity__Dto[]> List(HttpClient client)
                => (await client.GetFromJsonAsync<__Entity__Dto[]>(Url, Ct))!;
        }
        """;
}
