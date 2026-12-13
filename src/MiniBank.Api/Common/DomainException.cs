namespace MiniBank.Api.Common;

public sealed class DomainException : Exception
{
    public DomainException(string errorCode, string message, int statusCode = StatusCodes.Status422UnprocessableEntity)
        : base(message)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
    }

    public string ErrorCode { get; }

    public int StatusCode { get; }

    public static DomainException BadRequest(string errorCode, string message) =>
        new(errorCode, message, StatusCodes.Status400BadRequest);

    public static DomainException Unauthorized(string errorCode, string message) =>
        new(errorCode, message, StatusCodes.Status401Unauthorized);

    public static DomainException Forbidden(string message = "You do not have permission to access this resource.") =>
        new(ErrorCodes.Forbidden, message, StatusCodes.Status403Forbidden);

    public static DomainException NotFound(string message) =>
        new(ErrorCodes.NotFound, message, StatusCodes.Status404NotFound);

    public static DomainException Conflict(string errorCode, string message) =>
        new(errorCode, message, StatusCodes.Status409Conflict);

    public static DomainException Unprocessable(string errorCode, string message) =>
        new(errorCode, message, StatusCodes.Status422UnprocessableEntity);
}
