using System.Globalization;
using LeiMa.Common;
using LeiMa.Runner.Application.ReadStore;
using LeiMa.Runner.Domain;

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

    /// <summary>The error code for a job status that does not exist.</summary>
    public const string StatusInvalidCode = "query.status_invalid";

    /// <summary>The error code for a task status that does not exist.</summary>
    public const string TaskStatusInvalidCode = "query.task_status_invalid";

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

        var statuses = ParseStatuses(request.Status);
        if (statuses.IsFailure)
        {
            return statuses.Error;
        }

        var taskStatus = ParseTaskStatus(request.TaskStatus);
        if (taskStatus.IsFailure)
        {
            return taskStatus.Error;
        }

        return new JobListQuery(
            page.Value,
            pageSize.Value,
            includeDeleted.Value,
            Clean(request.Name),
            Clean(request.Description),
            statuses.Value,
            Clean(request.TaskType),
            taskStatus.Value);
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

    /// <summary>Parses the job statuses, ignoring case and duplicates.</summary>
    /// <param name="values">What the client sent; missing or empty means every status.</param>
    /// <returns>The statuses, or a validation error listing the valid names.</returns>
    private static Result<IReadOnlyList<JobStatus>> ParseStatuses(IReadOnlyList<string>? values)
    {
        var statuses = new List<JobStatus>();
        foreach (var value in values ?? [])
        {
            var status = FindName<JobStatus>(value);
            if (status is null)
            {
                return Error.Validation(
                    StatusInvalidCode,
                    $"status {Quote(value)} is not a job status. Valid values: {string.Join(", ", Enum.GetNames<JobStatus>())}.");
            }

            if (!statuses.Contains(status.Value))
            {
                statuses.Add(status.Value);
            }
        }

        return statuses;
    }

    /// <summary>Parses the task status.</summary>
    /// <param name="value">What the client sent; missing or blank means no filter.</param>
    /// <returns>The status or <see langword="null"/>, or a validation error listing the valid names.</returns>
    private static Result<JobTaskStatus?> ParseTaskStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Success<JobTaskStatus?>(null);
        }

        var status = FindName<JobTaskStatus>(value);
        return status is null
            ? Error.Validation(
                TaskStatusInvalidCode,
                $"taskStatus {Quote(value)} is not a task status. Valid values: {string.Join(", ", Enum.GetNames<JobTaskStatus>())}.")
            : Result.Success<JobTaskStatus?>(status);
    }

    /// <summary>Finds an enum value by its name, ignoring case; numbers are not accepted.</summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="text">What the client sent.</param>
    /// <returns>The value, or <see langword="null"/> if no value has that name.</returns>
    private static TEnum? FindName<TEnum>(string text)
        where TEnum : struct, Enum
    {
        var name = Enum.GetNames<TEnum>().FirstOrDefault(candidate => string.Equals(candidate, text.Trim(), StringComparison.OrdinalIgnoreCase));
        return name is null ? null : Enum.Parse<TEnum>(name);
    }
}
