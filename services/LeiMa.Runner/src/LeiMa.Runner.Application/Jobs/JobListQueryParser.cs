using System.Globalization;
using LeiMa.Common;
using LeiMa.Runner.Application.ReadStore;

namespace LeiMa.Runner.Application.Jobs;

/// <summary>Checks a <see cref="ListJobsRequest"/> and turns it into a <see cref="JobListQuery"/>; the first wrong value is reported.</summary>
internal static class JobListQueryParser
{
    /// <summary>The error code for a page number that is not a whole number of 1 or more.</summary>
    public const string PageInvalidCode = "query.page_invalid";

    /// <summary>The error code for a page size that is not a whole number from 1 to the maximum.</summary>
    public const string PageSizeInvalidCode = "query.page_size_invalid";

    /// <summary>The error code for an <c>includeDeleted</c> value that is neither <c>true</c> nor <c>false</c>.</summary>
    public const string IncludeDeletedInvalidCode = "query.include_deleted_invalid";

    /// <summary>The longest piece of the client's value quoted back in an error message.</summary>
    private const int QuoteLength = 40;

    /// <summary>Converts the request, applying the defaults and the limits.</summary>
    /// <param name="request">What the client sent.</param>
    /// <param name="limits">The paging limits.</param>
    /// <returns>The query, or a validation error naming the value that is wrong and what is valid.</returns>
    public static Result<JobListQuery> Parse(ListJobsRequest request, JobListLimits limits)
    {
        var page = ParseNumber(request.Page, 1, 1, int.MaxValue, "page", PageInvalidCode);
        if (page.IsFailure)
        {
            return page.Error;
        }

        var pageSize = ParseNumber(
            request.PageSize,
            Math.Min(JobListLimits.DefaultPageSize, limits.MaxPageSize),
            1,
            limits.MaxPageSize,
            "pageSize",
            PageSizeInvalidCode);
        if (pageSize.IsFailure)
        {
            return pageSize.Error;
        }

        var includeDeleted = ParseBool(request.IncludeDeleted);
        if (includeDeleted.IsFailure)
        {
            return includeDeleted.Error;
        }

        return new JobListQuery(page.Value, pageSize.Value, includeDeleted.Value, Clean(request.Name), Clean(request.Description));
    }

    /// <summary>Trims a text filter; blank means no filter.</summary>
    /// <param name="text">What the client sent.</param>
    /// <returns>The trimmed text, or <see langword="null"/> if it is missing or blank.</returns>
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Cuts what the client sent so that an error message does not repeat a long value.</summary>
    /// <param name="text">The client's value.</param>
    /// <returns>The value in quotes, shortened if needed.</returns>
    private static string Quote(string text) =>
        text.Length <= QuoteLength ? $"'{text}'" : $"'{text[..QuoteLength]}...'";

    /// <summary>Parses a whole number parameter.</summary>
    /// <param name="text">What the client sent; missing or blank gives the default.</param>
    /// <param name="defaultValue">The value used when nothing was sent.</param>
    /// <param name="min">The smallest allowed value.</param>
    /// <param name="max">The largest allowed value.</param>
    /// <param name="name">The parameter name for the message.</param>
    /// <param name="code">The error code.</param>
    /// <returns>The number, or a validation error.</returns>
    private static Result<int> ParseNumber(string? text, int defaultValue, int min, int max, string name, string code)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return defaultValue;
        }

        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
        {
            return value;
        }

        var allowed = max == int.MaxValue ? $"{min} or more" : $"from {min} to {max}";
        return Error.Validation(code, $"{name} must be a whole number {allowed}; got {Quote(text)}.");
    }

    /// <summary>Parses <c>includeDeleted</c>.</summary>
    /// <param name="text">What the client sent; missing or blank means <c>false</c>.</param>
    /// <returns>The value, or a validation error.</returns>
    private static Result<bool> ParseBool(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return bool.TryParse(text.Trim(), out var value)
            ? value
            : Error.Validation(IncludeDeletedInvalidCode, $"includeDeleted must be true or false; got {Quote(text)}.");
    }
}
