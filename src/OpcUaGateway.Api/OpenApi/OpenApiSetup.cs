using System.Reflection;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace OpcUaGateway.Api.OpenApi;

/// <summary>
/// Réglages de la spec OpenAPI (servie sur /openapi/v1.json et générée au build dans /openapi) :
/// titre, OpenAPI 3.0 (compatible NSwag, Kiota, Postman...), operationId stables "Contrôleur_Action"
/// (noms des méthodes du client généré) et déclaration de la clé d'API.
/// </summary>
public static class OpenApiSetup
{
    public const string SecuritySchemeName = "ApiKey";

    private static readonly NullabilityInfoContext Nullability = new();

    public static IServiceCollection AddGatewayOpenApi(this IServiceCollection services)
        => services.AddOpenApi(options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;

            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "OPC UA Gateway API";
                document.Info.Description =
                    "Accès REST à un serveur OPC UA (lecture, écriture, navigation, méthodes, acquisition IRIS). " +
                    $"Temps réel : flux SSE GET /{SseStream.Route} et hub SignalR /{OpcUaHubContract.Route} " +
                    "(contrats dans le package OpcUaGateway.Contracts).";

                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[SecuritySchemeName] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.ApiKey,
                    In = ParameterLocation.Header,
                    Name = ApiKey.HeaderName,
                    Description = $"Clé d'API (en-tête {ApiKey.HeaderName}, ou paramètre ?{ApiKey.QueryParameter}= pour EventSource). " +
                                  "Facultative si l'API n'a aucune clé configurée.",
                };
                document.Security ??= [];
                document.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(SecuritySchemeName, document)] = [],
                });
                return Task.CompletedTask;
            });

            options.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.ActionDescriptor is ControllerActionDescriptor action)
                {
                    operation.OperationId = $"{action.ControllerName}_{action.ActionName}";
                }

                // Paramètres de requête obligatoires (type non nullable, sans valeur par défaut, ex. nodeId) :
                // "required" dans la spec, donc paramètres non optionnels dans les clients générés.
                foreach (var description in context.Description.ParameterDescriptions)
                {
                    if (description.ParameterDescriptor is ControllerParameterDescriptor { ParameterInfo: var info }
                        && description.Source == BindingSource.Query
                        && !info.HasDefaultValue
                        && Nullability.Create(info).ReadState == NullabilityState.NotNull
                        && (!info.ParameterType.IsValueType || Nullable.GetUnderlyingType(info.ParameterType) is null)
                        && operation.Parameters?.FirstOrDefault(p => p.Name == description.Name) is OpenApiParameter parameter)
                    {
                        parameter.Required = true;
                    }
                }
                return Task.CompletedTask;
            });
        });
}
