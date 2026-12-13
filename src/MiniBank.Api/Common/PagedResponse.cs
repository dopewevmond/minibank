namespace MiniBank.Api.Common;

public sealed record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int Page,
    int Size,
    long TotalElements,
    int TotalPages);
