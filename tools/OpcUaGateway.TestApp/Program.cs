using OpcUaGateway.TestApp.Components;
using OpcUaGateway.TestApp.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection(GatewayOptions.SectionName));
var gateway = builder.Configuration.GetSection(GatewayOptions.SectionName).Get<GatewayOptions>() ?? new GatewayOptions();

// Appels REST et SSE vers la passerelle. Pas de délai global : les flux SSE restent ouverts,
// les appels ponctuels ont leur propre délai (GatewayClient).
builder.Services.AddHttpClient(GatewayClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = gateway.AcceptAnyServerCertificate
            ? HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            : null,
    });

// Un jeu de paramètres (URL, clé) par onglet / circuit Blazor.
builder.Services.AddScoped<GatewaySession>();
builder.Services.AddScoped<GatewayClient>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
