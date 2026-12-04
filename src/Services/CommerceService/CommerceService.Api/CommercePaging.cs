namespace His.Hope.CommerceService.Api;

/// <summary>Page/pageSize query parameters of commerce list endpoints.</summary>
internal static class CommercePaging
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 500;

    public static (int Page, int PageSize) Normalize(int? page, int? pageSize) =>
        (Math.Max(page ?? 1, 1), Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize));
}
