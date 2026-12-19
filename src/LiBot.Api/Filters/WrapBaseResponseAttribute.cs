using System.Text.Json;
using LiBot.Application.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace LiBot.Api.Filters;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class WrapBaseResponseAttribute : Attribute, IAsyncResultFilter
{
    public Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<SkipBaseResponseAttribute>().Any())
        {
            return next();
        }

        switch (context.Result)
        {
            case FileResult:
                break;

            case ObjectResult objectResult:
            {
                var valueType = objectResult.Value?.GetType();
                var isAlreadyWrapped = valueType is not null
                    && valueType.IsGenericType
                    && valueType.GetGenericTypeDefinition() == typeof(BaseResponse<>);

                if (!isAlreadyWrapped)
                {
                    var statusCode = objectResult.StatusCode ?? StatusCodes.Status200OK;
                    if (statusCode is >= 200 and < 300)
                    {
                        objectResult.Value = new BaseResponse<object?>(objectResult.Value, null, true);
                    }
                    else if (statusCode >= 400)
                    {
                        var message = ExtractErrorMessage(objectResult.Value) ?? "Request failed.";
                        objectResult.Value = BaseResponse<object?>.Failure(message);
                    }
                }

                break;
            }

            case StatusCodeResult statusResult when statusResult.StatusCode >= 400:
            {
                var defaultMessage = statusResult.StatusCode == StatusCodes.Status404NotFound
                    ? "Resource not found."
                    : "Request failed.";
                context.Result = new ObjectResult(BaseResponse<object?>.Failure(defaultMessage))
                {
                    StatusCode = statusResult.StatusCode
                };
                break;
            }
        }

        return next();
    }

    private static string? ExtractErrorMessage(object? value)
    {
        if (value is null) return null;
        if (value is string text) return text;
        if (value is ProblemDetails problem) return problem.Detail ?? problem.Title;

        var type = value.GetType();
        var messageProp = type.GetProperty("message") ?? type.GetProperty("Message");
        if (messageProp?.GetValue(value) is string propText && !string.IsNullOrWhiteSpace(propText))
            return propText;

        if (value is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString();
        }

        return value.ToString();
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class SkipBaseResponseAttribute : Attribute
{
}
