using System.Net;
using Doorking.Core.Models;

namespace Doorking.Core.Network;

public sealed class DoorkingApiException : Exception
{
    public DoorkingApiException(
        HttpStatusCode statusCode,
        string message,
        ApiErrorResponse? errorResponse = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorResponse = errorResponse;
    }

    public HttpStatusCode StatusCode { get; }
    public ApiErrorResponse? ErrorResponse { get; }
    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
    public bool IsStepUpRequired => ErrorResponse?.StepUp == true;
    public bool IsMustChangePassword => ErrorResponse?.MustChangePassword == true;
    public bool IsSettingsChanged =>
        StatusCode == HttpStatusCode.Conflict
        && string.Equals(ErrorResponse?.Code, "SETTINGS_CHANGED", StringComparison.Ordinal);
}
