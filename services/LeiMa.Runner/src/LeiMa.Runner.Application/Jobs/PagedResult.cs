namespace LeiMa.Runner.Application.Jobs;

/// <summary>One page of a list, with the size of the whole list.</summary>
/// <typeparam name="T">The type of the items.</typeparam>
/// <param name="Items">The items of this page; empty when nothing matches or the page is past the end.</param>
/// <param name="Page">The 1-based page number.</param>
/// <param name="PageSize">The number of items a page holds at most.</param>
/// <param name="TotalCount">The number of items in the whole list that match the filters, not only on this page.</param>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);
