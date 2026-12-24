// Legt ein Modul an oder erzeugt eine Migration. Aufruf ohne Argumente zeigt die Hilfe.
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

const string help = """
    dotnet run .claude/skills/neues-modul/scripts/modul.cs -- <Befehl>

      neu <Modul> [<Eintrag>] [--image]
          Legt src/Modules/Toolbox.<Modul> samt Tests an und trägt es überall ein.
          <Eintrag>  Einzahl der gespeicherten Sache; ohne sie bekommt das Modul keine Datenbank.
          --image    Modul fest ins Image aufnehmen (Dockerfile).
          Beispiel: neu Links Link --image

      migration <Modul> <Name>
          Erzeugt eine EF-Migration und stellt danach den normalen Zustand wieder her.
          Beispiel: migration Links Initial
    """;

// Dieselben wie ModuleCatalog.ReservedIds.
string[] reserved = ["me", "modules", "tokens", "connect", "core"];

try
{
    var root = FindRoot();
    var image = args.Contains("--image");
    if (args.FirstOrDefault(a => a.StartsWith("--") && a != "--image") is { } unknown)
        throw new UserError($"Unbekannte Option {unknown}.\n\n{help}");

    switch (args.Where(a => a != "--image").ToArray())
    {
        case ["neu", var module]:
            Create(root, module, null, image);
            return 0;
        case ["neu", var module, var entity]:
            Create(root, module, entity, image);
            return 0;
        case ["migration", var module, var name] when !image:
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

void Create(string root, string module, string? entity, bool image)
{
    if (!Regex.IsMatch(module, @"^[A-Z][A-Za-z0-9]*\z"))
        throw new UserError($"\"{module}\" geht nicht: nur A-Z, a-z und 0-9, beginnend mit einem Großbuchstaben, z. B. Links.");
    if (entity is not null && (!Regex.IsMatch(entity, @"^[A-Z][A-Za-z0-9]*\z") || entity == module))
        throw new UserError($"\"{entity}\" geht nicht als Eintrag: gleiche Regeln wie beim Modul, aber ein anderer Name, z. B. Link.");
    var id = module.ToLowerInvariant();
    if (reserved.Contains(id))
        throw new UserError($"Die ID \"{id}\" ist für den Kern reserviert.");

    var project = $"src/Modules/Toolbox.{module}";
    var tests = $"tests/Toolbox.Tests/{module}Tests.cs";
    // Ohne Groß-/Kleinschreibung: daraus würde dieselbe ID.
    if (Directory.GetDirectories(Path.Combine(root, "src/Modules"))
        .Any(d => Path.GetFileName(d).Equals($"Toolbox.{module}", StringComparison.OrdinalIgnoreCase)))
        throw new UserError($"{project} gibt es schon.");
    if (File.Exists(Path.Combine(root, tests)))
        throw new UserError($"{tests} gibt es schon.");

    // Erst alles im Speicher: fehlt eine Stelle zum Eintragen, bleibt das Repository unverändert.
    var files = new Dictionary<string, string>
    {
        [$"{project}/Toolbox.{module}.csproj"] = Fill(entity is null ? Templates.Project : Templates.DbProject),
        [$"{project}/{module}Module.cs"] = Fill(entity is null ? Templates.Module : Templates.DbModule),
        [tests] = Fill(entity is null ? Templates.Tests : Templates.DbTests),
        ["Toolbox.slnx"] = InsertAfterLast("Toolbox.slnx", "<Project Path=\"src/Modules/",
            $"    <Project Path=\"{project}/Toolbox.{module}.csproj\" />"),
        ["tests/Toolbox.Tests/Toolbox.Tests.csproj"] = InsertAfterLast("tests/Toolbox.Tests/Toolbox.Tests.csproj",
            "<ModuleProject Include=\"..\\..\\src\\Modules\\",
            $"    <ModuleProject Include=\"..\\..\\src\\Modules\\Toolbox.{module}\\Toolbox.{module}.csproj\" />"),
        ["tests/Toolbox.Tests/ModuleFolders.cs"] = InsertAfterLast("tests/Toolbox.Tests/ModuleFolders.cs",
            "\" => \"Toolbox.", $"                \"{id}\" => \"Toolbox.{module}\","),
    };
    if (entity is not null)
    {
        files[$"{project}/{entity}.cs"] = Fill(Templates.Entity);
        files[$"{project}/{module}DbContext.cs"] = Fill(Templates.DbContext);
        files[$"{project}/{entity}Service.cs"] = Fill(Templates.Service);
        files[$"{project}/{entity}Endpoints.cs"] = Fill(Templates.Endpoints);
        files[$"{project}/{entity}Tools.cs"] = Fill(Templates.Tools);
    }
    if (image)
        files["Dockerfile"] = InsertAfterLast("Dockerfile", "dotnet publish src/Modules/",
            $" && dotnet publish {project} -c Release -o /out/app/modules/{id}", continued: true);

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

    string InsertAfterLast(string path, string marker, string line, bool continued = false)
    {
        var text = File.ReadAllText(Path.Combine(root, path));
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split(newLine).ToList();
        var index = lines.FindLastIndex(l => l.Contains(marker));
        if (index < 0)
            throw new UserError($"In {path} fehlt die Zeile mit '{marker}', hinter der das Modul eingetragen wird. Nichts geändert.");
        if (continued)
        {
            // Folgt schon ein weiterer Befehl, geht die Kette hinter der neuen Zeile weiter.
            if (lines[index].EndsWith('\\'))
                line += " \\";
            else
                lines[index] += " \\";
        }
        lines.Insert(index + 1, line);
        return string.Join(newLine, lines);
    }
}

static int Migrate(string root, string module, string name)
{
    var project = $"src/Modules/Toolbox.{module}";
    if (!File.Exists(Path.Combine(root, project, $"{module}DbContext.cs")))
        throw new UserError($"{project}/{module}DbContext.cs gibt es nicht.");

    try
    {
        return Run("tool", "restore") is not 0 and var failed ? failed
            : RunEf("restore", project) is not 0 and var restore ? restore
            : RunEf("ef", "migrations", "add", name, "-p", project);
    }
    finally
    {
        // Sonst baut das Modul weiter mit allen Bibliotheken des Kerns im Ordner.
        if (Run("restore", project) != 0)
            Console.Error.WriteLine($"Bitte von Hand nachholen: dotnet restore {project}");
    }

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
    public const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <EnableDynamicLoading>true</EnableDynamicLoading>
          </PropertyGroup>
          <!-- Der Vertrag kommt aus dem Kern; "native" hält die SQLite-Bibliotheken draußen. -->
          <ItemGroup>
            <ProjectReference Include="..\..\Toolbox.Abstractions\Toolbox.Abstractions.csproj" Private="false" ExcludeAssets="runtime;native" />
          </ItemGroup>
        </Project>
        """;

    public const string DbProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <EnableDynamicLoading>true</EnableDynamicLoading>
          </PropertyGroup>
          <!-- Vertrag, EF Core und SQLite kommen aus dem Kern; "native" hält die SQLite-Bibliotheken draußen. -->
          <ItemGroup Condition="'$(EfTools)' != 'true'">
            <ProjectReference Include="..\..\Toolbox.Abstractions\Toolbox.Abstractions.csproj" Private="false" ExcludeAssets="runtime;native" />
          </ItemGroup>

          <!-- Nur für "dotnet ef": das braucht alle Bibliotheken neben dem Modul, mit eigener Ausgabe. -->
          <PropertyGroup Condition="'$(EfTools)' == 'true'">
            <OutputPath>bin\ef\</OutputPath>
          </PropertyGroup>
          <ItemGroup Condition="'$(EfTools)' == 'true'">
            <ProjectReference Include="..\..\Toolbox.Abstractions\Toolbox.Abstractions.csproj" />
            <PackageReference Include="Microsoft.EntityFrameworkCore.Design" PrivateAssets="all" />
          </ItemGroup>
        </Project>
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
                => group.MapGet("/", (ICurrentUser user) => $"Hallo {user.Name}");

            public void MapTools(ModuleTools tools)
                => tools.Read("__id___gruss", "Begrüßt den Nutzer.", (ICurrentUser user) => $"Hallo {user.Name}");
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
                    throw new RejectedException("Ein Titel ist erforderlich.", field: "title");
                if (request.Title.Length > MaxTitleLength)
                    throw new RejectedException($"Erlaubt sind höchstens {MaxTitleLength} Zeichen.", field: "title");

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
                        $"Je Nutzer sind höchstens {MaxPerUser} Einträge möglich. Bitte zuerst alte löschen.", 409);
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
            private const string IdText = "ID aus __id___list";

            public static void Map__Entity__Tools(this ModuleTools tools)
            {
                tools.Read("__id___list", "Listet die Einträge des Nutzers, neueste zuerst.",
                    (__Entity__Service entries, CancellationToken ct) => entries.ListAsync(ct));

                tools.Read("__id___get", "Liefert einen Eintrag.",
                    ([Description(IdText)] Guid id, __Entity__Service entries, CancellationToken ct) => entries.GetAsync(id, ct));

                tools.Write("__id___create", "Legt einen Eintrag an.",
                    ([Description("Titel, höchstens 200 Zeichen")] string title, __Entity__Service entries, CancellationToken ct)
                        => entries.CreateAsync(new Create__Entity__(title), ct));

                tools.Write("__id___delete", "Löscht einen Eintrag endgültig.",
                    async ([Description(IdText)] Guid id, __Entity__Service entries, CancellationToken ct) =>
                    {
                        await entries.DeleteAsync(id, ct);
                        return "Gelöscht.";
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

                Assert.Equal("Hallo anna", await client.GetStringAsync(Url, Ct));
            }

            [Fact]
            public async Task Agent_can_greet()
            {
                await using var agent = await _factory.CreateMcpClient("anna", "__id__", write: false);

                var result = await agent.CallToolAsync("__id___gruss", cancellationToken: Ct);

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
