using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Doorking.Core.Network;

namespace Doorking.Core.ViewModels;

internal readonly record struct ApiCallFailure(string Operation, HttpStatusCode? StatusCode, string ExceptionType);

internal static class ViewModelApiHelper
{
    internal static async Task<T?> TryApiCallAsync<T>(
        Func<Task<T>> action,
        CancellationToken ct,
        Action<ApiCallFailure>? onFailure = null,
        [CallerArgumentExpression(nameof(action))] string operation = "")
        where T : class?
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is DoorkingApiException or HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            var status = ex is DoorkingApiException api ? api.StatusCode : (ex as HttpRequestException)?.StatusCode;
            var failure = new ApiCallFailure(operation, status, ex.GetType().Name);
            Trace.TraceWarning("Optional API request {0} failed ({1}, HTTP {2}).",
                failure.Operation, failure.ExceptionType, (int?)failure.StatusCode);
            onFailure?.Invoke(failure);
            return null;
        }
    }
}
