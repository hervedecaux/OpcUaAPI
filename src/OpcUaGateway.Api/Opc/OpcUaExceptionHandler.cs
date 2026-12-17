using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Opc.Ua;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Traduit les erreurs OPC UA en réponses HTTP ProblemDetails.
/// </summary>
public sealed class OpcUaExceptionHandler(IProblemDetailsService problemDetails, ILogger<OpcUaExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        (int status, string title, string? opcStatus) = exception switch
        {
            OpcUaUnavailableException => (HttpStatus.Status503ServiceUnavailable, "Serveur OPC UA indisponible", null),
            OpcUaGateway.Api.Acquisition.AcquisitionUnavailableException => (HttpStatus.Status503ServiceUnavailable, "Acquisition indisponible", null),
            ArgumentException => (HttpStatus.Status400BadRequest, "Requête invalide", null),
            KeyNotFoundException => (HttpStatus.Status404NotFound, "Introuvable", null),
            ServiceResultException sre => (MapStatus(sre.StatusCode), "Erreur OPC UA", OpcUaClientService.StatusCodeName(sre.StatusCode)),
            _ => (0, string.Empty, null),
        };

        if (status == 0)
        {
            return false; // Laisse le gestionnaire par défaut produire un 500.
        }

        if (status >= 500)
        {
            logger.LogWarning(exception, "{Title}", title);
        }

        context.Response.StatusCode = status;
        var problem = new ProblemDetails { Status = status, Title = title, Detail = exception.Message };
        if (opcStatus is not null)
        {
            problem.Extensions["opcUaStatus"] = opcStatus;
        }

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem, Exception = exception });
    }

    private static int MapStatus(uint statusCode) => statusCode switch
    {
        StatusCodes.BadNodeIdUnknown or StatusCodes.BadNoMatch => HttpStatus.Status404NotFound,
        StatusCodes.BadNodeIdInvalid or StatusCodes.BadTypeMismatch or StatusCodes.BadArgumentsMissing
            or StatusCodes.BadTooManyArguments or StatusCodes.BadInvalidArgument => HttpStatus.Status400BadRequest,
        StatusCodes.BadUserAccessDenied or StatusCodes.BadNotWritable or StatusCodes.BadNotReadable => HttpStatus.Status403Forbidden,
        StatusCodes.BadTimeout or StatusCodes.BadRequestTimeout => HttpStatus.Status504GatewayTimeout,
        StatusCodes.BadNotConnected or StatusCodes.BadConnectionClosed or StatusCodes.BadSessionClosed
            or StatusCodes.BadSessionIdInvalid or StatusCodes.BadSecureChannelClosed => HttpStatus.Status503ServiceUnavailable,
        _ => HttpStatus.Status502BadGateway,
    };
}
