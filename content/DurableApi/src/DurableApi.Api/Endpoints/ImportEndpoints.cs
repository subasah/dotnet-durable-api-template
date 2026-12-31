using System.Diagnostics;
using System.Security.Claims;
using DurableApi.Application.Imports;
using DurableApi.Domain.Imports;
using Microsoft.AspNetCore.Mvc;

namespace DurableApi.Api.Endpoints;

public static class ImportEndpoints
{
    public const string TenantIdClaimType = "tenant_id";
    public const string RequiredScope = "orders.import";

    public static IEndpointRouteBuilder MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup("/api")
            .RequireAuthorization()
            .AddEndpointFilter(RequireTenantAndScopeAsync);

        group.MapPost("/imports", SubmitImportAsync)
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(2 * 1024 * 1024))
            .WithName("SubmitImport")
            .Produces<OperationContract>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/operations/{id:guid}", GetOperationAsync)
            .WithName("GetOperation")
            .Produces<OperationContract>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone);

        group.MapGet("/operations/{id:guid}/errors", GetOperationErrorsAsync)
            .WithName("GetOperationErrors")
            .Produces<PagedRowErrorsContract>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone);

        group.MapDelete("/operations/{id:guid}", CancelOperationAsync)
            .WithName("CancelOperation")
            .Produces<OperationContract>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone);

        return app;
    }

    private static async ValueTask<object?> RequireTenantAndScopeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return Results.Unauthorized();
        }

        if (!TryGetTenantId(user, out _) || !HasRequiredScope(user, RequiredScope))
        {
            return Results.Unauthorized();
        }

        return await next(context).ConfigureAwait(false);
    }

    private static async Task<IResult> SubmitImportAsync(
        HttpContext httpContext,
        SubmitImportCommandHandler handler,
        IHostApplicationLifetime lifetime)
    {
        if (!TryGetTenantId(httpContext.User, out var tenantId))
        {
            return Results.Unauthorized();
        }

        var (file, readError) = await ReadSingleFileAsync(httpContext).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        var (bytes, sizeError) = await ReadBoundedBytesAsync(file!, httpContext.RequestAborted).ConfigureAwait(false);
        if (sizeError is not null)
        {
            return sizeError;
        }

        var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault();
        var traceParent = Activity.Current?.Id;

        // Do not abort durable persistence if the client disconnects after sending the payload.
        var command = new SubmitImportCommand(tenantId, idempotencyKey, file!.FileName, bytes!, traceParent);
        var result = await handler.HandleAsync(command, lifetime.ApplicationStopping).ConfigureAwait(false);

        return MapSubmitResult(httpContext, result);
    }

    private static async Task<(IFormFile? File, IResult? Error)> ReadSingleFileAsync(HttpContext httpContext)
    {
        if (!httpContext.Request.HasFormContentType)
        {
            return (null, Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "INVALID_CONTENT_TYPE",
                detail: "Request must be multipart/form-data."));
        }

        IFormCollection form;
        try
        {
            form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
        {
            return (null, Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "INVALID_MULTIPART_BODY",
                detail: "Unable to parse multipart/form-data request."));
        }

        var matchingFiles = form.Files.GetFiles("file");
        if (matchingFiles.Count != 1 || form.Files.Count != 1)
        {
            return (null, Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "INVALID_FILE_FIELD",
                detail: "Multipart request must contain exactly one file field named 'file'."));
        }

        return (matchingFiles[0], null);
    }

    private static async Task<(byte[]? Bytes, IResult? Error)> ReadBoundedBytesAsync(
        IFormFile file,
        CancellationToken cancellationToken)
    {
        if (file.Length > CsvLimits.MaxFileBytes)
        {
            return (null, FileTooLargeProblem());
        }

        var stream = file.OpenReadStream();
        await using var _ = stream.ConfigureAwait(false);
        using var memory = new MemoryStream((int)Math.Min(file.Length, CsvLimits.MaxFileBytes + 1));
        var buffer = new byte[16 * 1024];
        var totalRead = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > CsvLimits.MaxFileBytes)
            {
                return (null, FileTooLargeProblem());
            }

            await memory.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return (memory.ToArray(), null);
    }

    private static IResult FileTooLargeProblem() =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "FILE_TOO_LARGE",
            detail: $"The uploaded CSV file exceeds the maximum allowed size of {CsvLimits.MaxFileBytes} bytes.");

    private static IResult MapSubmitResult(HttpContext httpContext, SubmitImportResult result)
    {
        switch (result.Outcome)
        {
            case SubmitImportOutcome.ValidationFailed:
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: result.ErrorCode,
                    detail: result.ErrorMessage);

            case SubmitImportOutcome.IdempotencyConflict:
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: result.ErrorCode,
                    detail: result.ErrorMessage);

            case SubmitImportOutcome.Created:
            case SubmitImportOutcome.Replayed:
                var operation = result.Operation!;
                var location = $"/api/operations/{operation.Id}";
                httpContext.Response.Headers.RetryAfter = "2";
                return Results.Accepted(location, operation);

            default:
                return Results.Problem(statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> GetOperationAsync(
        Guid id,
        HttpContext httpContext,
        GetOperationQueryHandler handler,
        CancellationToken cancellationToken)
    {
        if (!TryGetTenantId(httpContext.User, out var tenantId))
        {
            return Results.Unauthorized();
        }

        var result = await handler.HandleAsync(tenantId, id, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            OperationLookupOutcome.Found => Results.Ok(result.Operation),
            OperationLookupOutcome.ExpiredTombstone => Results.Problem(
                statusCode: StatusCodes.Status410Gone,
                title: "OPERATION_EXPIRED",
                detail: "The operation has expired."),
            _ => Results.NotFound(),
        };
    }

    private static async Task<IResult> GetOperationErrorsAsync(
        Guid id,
        HttpContext httpContext,
        GetOperationErrorsQueryHandler handler,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 100)
    {
        if (!TryGetTenantId(httpContext.User, out var tenantId))
        {
            return Results.Unauthorized();
        }

        var result = await handler.HandleAsync(tenantId, id, page, pageSize, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            OperationLookupOutcome.Found => Results.Ok(result.Errors),
            OperationLookupOutcome.ExpiredTombstone => Results.Problem(
                statusCode: StatusCodes.Status410Gone,
                title: "OPERATION_EXPIRED",
                detail: "The operation has expired."),
            _ => Results.NotFound(),
        };
    }

    private static async Task<IResult> CancelOperationAsync(
        Guid id,
        HttpContext httpContext,
        CancelOperationCommandHandler handler,
        IHostApplicationLifetime lifetime)
    {
        if (!TryGetTenantId(httpContext.User, out var tenantId))
        {
            return Results.Unauthorized();
        }

        var result = await handler.HandleAsync(tenantId, id, lifetime.ApplicationStopping).ConfigureAwait(false);
        return result.Outcome switch
        {
            OperationLookupOutcome.Found => Results.Accepted($"/api/operations/{id}", result.Operation),
            OperationLookupOutcome.ExpiredTombstone => Results.Problem(
                statusCode: StatusCodes.Status410Gone,
                title: "OPERATION_EXPIRED",
                detail: "The operation has expired."),
            _ => Results.NotFound(),
        };
    }

    private static bool TryGetTenantId(ClaimsPrincipal user, out string tenantId)
    {
        var value = user.FindFirstValue(TenantIdClaimType);
        if (string.IsNullOrWhiteSpace(value))
        {
            tenantId = string.Empty;
            return false;
        }

        tenantId = value;
        return true;
    }

    internal static bool HasRequiredScope(ClaimsPrincipal user, string requiredScope)
    {
        foreach (var claim in user.Claims)
        {
            if (!string.Equals(claim.Type, "scope", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(claim.Type, "scp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var scopes = claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (scopes.Contains(requiredScope, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
