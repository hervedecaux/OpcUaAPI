using Microsoft.AspNetCore.SignalR;
using System.Text.Json.Serialization;
using OpcUaGateway.Api.Acquisition;
using OpcUaGateway.Api.Opc;
using OpcUaGateway.Api.Options;
using OpcUaGateway.Api.Realtime;
using OpcUaGateway.Api.Security;

var builder = WebApplication.CreateBuilder(args);

// Configuration
builder.Services.Configure<OpcUaOptions>(builder.Configuration.GetSection(OpcUaOptions.SectionName));
builder.Services.Configure<ApiSecurityOptions>(builder.Configuration.GetSection(ApiSecurityOptions.SectionName));

// OPC UA : une session partagée (singleton), ouverte au démarrage, reconnexion automatique.
builder.Services.AddSingleton<OpcUaTelemetry>();
builder.Services.AddSingleton<OpcUaSessionManager>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OpcUaSessionManager>());
builder.Services.AddSingleton<OpcUaClientService>();
builder.Services.AddSingleton<OpcUaExplorer>();
builder.Services.AddSingleton<OpcUaSubscriptionService>();

// Acquisition : enregistrement des échantillons dans InterSystems IRIS.
builder.Services.Configure<AcquisitionOptions>(builder.Configuration.GetSection(AcquisitionOptions.SectionName));
builder.Services.AddSingleton<ISampleStore, IrisSampleStore>();
builder.Services.AddSingleton<AcquisitionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AcquisitionService>());

// Temps réel SignalR : un abonnement OPC UA partagé entre tous les clients du hub.
builder.Services.Configure<RealtimeOptions>(builder.Configuration.GetSection(RealtimeOptions.SectionName));
builder.Services.AddSingleton<SharedSubscriptionManager>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SharedSubscriptionManager>());
builder.Services.AddSignalR(o => o.AddFilter<OpcUaHubFilter>())
    .AddJsonProtocol(o => o.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);

// API
builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<OpcUaExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddCheck<OpcUaHealthCheck>("opcua");
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    // AllowCredentials : requis par le client SignalR JavaScript en cross-origin (withCredentials par défaut).
    p.WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? []).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();

// Indique dans les journaux quel environnement et quel serveur OPC UA sont utilisés.
app.Logger.LogInformation("Environnement : {Environment}, serveur OPC UA : {Endpoint}",
    app.Environment.EnvironmentName, app.Configuration["OpcUa:EndpointUrl"]);

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "OPC UA Gateway API"));
}

app.UseCors();
app.UseMiddleware<ApiKeyMiddleware>();
app.MapControllers();
app.MapHub<OpcUaHub>("/hubs/opcua");
app.MapHealthChecks("/health");

app.Run();

// Exposé pour les tests d'intégration (WebApplicationFactory).
public partial class Program;
