using LeiMa.Common.AspNetCore;
using LeiMa.Runner.Application.Jobs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LeiMa.Runner.Api;

/// <summary>The HTTP endpoints for jobs. Each one calls a use case of the Application layer and maps its result to HTTP.</summary>
internal static class JobEndpoints
{
    /// <summary>Adds the job endpoints under <c>/jobs</c>; the body limit is read from the configured <see cref="RunnerLimitsOptions"/>.</summary>
    /// <param name="app">The route builder of the application.</param>
    /// <returns>The same route builder, for chaining.</returns>
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var limits = app.ServiceProvider.GetRequiredService<IOptions<RunnerLimitsOptions>>().Value;
        var jobs = app.MapGroup("/jobs").WithTags("Jobs");

        // Anonymous on purpose until story #54 adds authorization (there is no identity service yet).
        jobs.MapPost(string.Empty, CreateAsync)
            .WithMetadata(new RequestBodyLimit(limits.MaxRequestBodyBytes))
            .AllowAnonymous()
            .Produces<JobDetails>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        jobs.MapGet(string.Empty, ListAsync)
            .AllowAnonymous()
            .Produces<PagedResult<JobSummary>>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        jobs.MapGet("{id}", GetAsync)
            .AllowAnonymous()
            .Produces<JobDetails>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        jobs.MapDelete("{id}", DeleteAsync)
            .AllowAnonymous()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    /// <summary>Creates a queued job: <c>201 Created</c> with the job and its location, or a ProblemDetails response when the request is refused.</summary>
    /// <param name="command">The request body.</param>
    /// <param name="createJob">The use case.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The HTTP result.</returns>
    private static async Task<IResult> CreateAsync(CreateJobCommand command, CreateJob createJob, CancellationToken cancellationToken)
    {
        var result = await createJob.ExecuteAsync(command, cancellationToken);
        return result.ToHttpResult(job => Results.Created($"/jobs/{job.Id}", job));
    }

    /// <summary>Gets one job with its tasks, including a soft-deleted job: <c>200 OK</c>, or <c>404</c> when no job has the id.</summary>
    /// <param name="id">The id of the job, from the route.</param>
    /// <param name="getJob">The use case.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The HTTP result.</returns>
    private static async Task<IResult> GetAsync(Guid id, GetJob getJob, CancellationToken cancellationToken)
    {
        var result = await getJob.ExecuteAsync(id, cancellationToken);
        return result.ToHttpResult();
    }

    /// <summary>
    /// Deletes a job: soft by default, for good with <c>hard=true</c> (only after a soft delete). <c>204 No Content</c> (also for a job that is
    /// already soft deleted), <c>400</c> for a wrong <c>hard</c>, <c>404</c> when no job has the id, or <c>409</c> when the job is queued or
    /// running, is not soft deleted yet for a hard delete, or was changed while it was being deleted.
    /// </summary>
    /// <param name="id">The id of the job, from the route.</param>
    /// <param name="hard">The <c>hard</c> query value, as sent.</param>
    /// <param name="deleteJob">The use case.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The HTTP result.</returns>
    private static async Task<IResult> DeleteAsync(Guid id, string? hard, DeleteJob deleteJob, CancellationToken cancellationToken)
    {
        var result = await deleteJob.ExecuteAsync(id, hard, cancellationToken);
        return result.ToHttpResult();
    }

    /// <summary>Lists jobs, newest first, with paging and filters: <c>200 OK</c> with the page, or <c>400</c> with an error code for a wrong value.</summary>
    /// <param name="request">The query string, as sent.</param>
    /// <param name="listJobs">The use case.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The HTTP result.</returns>
    private static async Task<IResult> ListAsync([AsParameters] ListJobsRequest request, ListJobs listJobs, CancellationToken cancellationToken)
    {
        var result = await listJobs.ExecuteAsync(request, cancellationToken);
        return result.ToHttpResult();
    }
}
