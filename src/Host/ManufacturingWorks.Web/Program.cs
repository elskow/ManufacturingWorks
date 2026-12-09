using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SessionStore>();
builder.Services.AddHttpClient<ApiClient>(client =>
{
    var baseUrl = builder.Configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5099";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/api/v1/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

var app = builder.Build();

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
