using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Toolbox.Client;
using Toolbox.Web;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(_ => new ToolboxClient(
    new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) }));

builder.Services.AddScoped<Session>();
builder.Services.AddScoped<Rights>();
builder.Services.AddScoped<BrowserPage>();
builder.Services.AddPageStates(typeof(App).Assembly);
builder.Services.AddSingleton(_ => new Navigation(typeof(App).Assembly.GetTypes()));
builder.Services.AddSingleton(TimeProvider.System);

await builder.Build().RunAsync();
