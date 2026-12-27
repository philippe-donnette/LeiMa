# FAQ

Answers to questions and problems that come up while working on LeiMa locally. Add an entry when you solve something that cost you time. Keep answers short and say why the fix works.

## Dependencies and Dependabot

### Why does Dependabot not propose the 11.x versions of some packages?
**Short answer:** those packages moved to version 11 to match .NET 11, and LeiMa is on .NET 10. We closed the PRs and told Dependabot to ignore that major version. Minor and patch updates of the 10.x line still arrive.

**What was ignored** (closed with `@dependabot ignore this major version`):
- `Microsoft.Extensions.TimeProvider.Testing` 11.0.0 ([#62](https://github.com/philippe-donnette/LeiMa/pull/62)).
- `Serilog.AspNetCore` 11.0.0 ([#69](https://github.com/philippe-donnette/LeiMa/pull/69)).

**Why not just merge them:** the `LeiMa.Common*` packages are published and used by services that run on .NET 10. `Serilog.AspNetCore` 11.0.0 has a net10.0 build, but it needs `Serilog.Extensions.Hosting` 11.0.0, which in turn requires the 11.0.0 versions of `Microsoft.Extensions.DependencyInjection.Abstractions`, `Hosting.Abstractions` and `Logging.Abstractions` (checked in the package metadata on nuget.org). Every service would then get .NET 11 libraries next to a .NET 10 runtime and 10.x packages such as `Microsoft.AspNetCore.Authentication.JwtBearer`. That mix often works but is not a supported combination, and the CI of the Common library alone would not show a problem in a service. The 11.0.0 release notes of `TimeProvider.Testing` said it ships alongside .NET 11 and also carried draft and validation-not-passed comments. We gain nothing from either update today.

**See what is ignored:** comment on any Dependabot PR (or a closed one) `@dependabot show <package name> ignore conditions`. To undo an ignore, reopen the closed PR.

**Checklist for the move to .NET 11** (not planned yet):
1. Change `TargetFramework` in the `Directory.Build.props` files of `libs/dotnet/LeiMa.Common`, `services/LeiMa.Runner` and `aspire/LeiMa.AppHost`, and the .NET version in the `setup-dotnet` steps of `ci.yml` and `publish-common.yml`.
2. Reopen #62 and #69 (or raise the packages by hand) and bump the packages that follow .NET, such as `Microsoft.AspNetCore.*` and `Microsoft.Extensions.*`.
3. Run all tests, including the Docker ones, and start the AppHost.
4. Release the Common packages with a major version bump (the target framework changes for consumers), then move each service to the new version and framework.
This list is a starting point; revise it when the move is planned.

## GitHub token and secrets

### Restoring `LeiMa.Common*` fails with 401 Unauthorized, or Dependabot reports a feed authentication error
**Cause:** the GitHub personal access token (classic) with `read:packages` has expired or was revoked. The `LeiMa.Common*` packages are on GitHub Packages, which needs a token to restore even though the repository is public. (I have not reproduced the exact NuGet error text for an expired token; a 401 from the feed is the sign.)

**Check the token** without printing it. A valid token answers with `302` (a redirect to the package file), an invalid or expired one with `401`:
```bash
curl -s -o /dev/null -w "%{http_code}\n" -u "$LEIMA_NUGET_OWNER:$LEIMA_NUGET_TOKEN" "https://nuget.pkg.github.com/$LEIMA_NUGET_OWNER/download/leima.common/0.1.0/leima.common.0.1.0.nupkg"
```
Do not use the feed's `index.json` for this check: it answers `200` even with a wrong token.

**Fix: create a new token and update the two places that use it.**
1. Create it at https://github.com/settings/tokens (Developer settings, Personal access tokens, Tokens (classic), Generate new token (classic)). Name it for what it does (for example `leima-nuget-read`), pick an expiration, tick only `read:packages`, generate it and copy it. GitHub shows it once. Never paste it into a chat, a file in the repository or an issue.
2. Update your machine (PowerShell; the input is hidden):
   ```powershell
   $t = Read-Host 'Token' -AsSecureString; [Environment]::SetEnvironmentVariable('LEIMA_NUGET_TOKEN',[System.Net.NetworkCredential]::new('',$t).Password,'User')
   ```
   Then restart the terminal, the IDE and the Claude app so they pick up the new value.
3. Update the Dependabot secret in the repository (Settings, Secrets and variables, **Dependabot**, `LEIMA_NUGET_TOKEN`, Update), or from a terminal (it prompts for the value):
   ```bash
   gh secret set LEIMA_NUGET_TOKEN --app dependabot
   ```
4. Check again with the command above, then run `dotnet restore --force --no-cache` in `services/LeiMa.Runner`. Dependabot picks the new secret up on its next run; you can trigger one from the repository's Insights, Dependency graph, Dependabot page.

**What does not need changing:** CI and the release workflow use the built-in `GITHUB_TOKEN`, which GitHub creates for every run, so they never expire. `LEIMA_NUGET_OWNER` is your GitHub username and does not change. Pick an expiration you can live with and put a reminder in your calendar, because a classic token stops working silently on its expiry date.

### Which GitHub settings and secrets does LeiMa use?
| Where | Name | Purpose |
|---|---|---|
| Your machine (user environment variables) | `LEIMA_NUGET_OWNER`, `LEIMA_NUGET_TOKEN` | restore `LeiMa.Common*` from GitHub Packages through `services/nuget.config` |
| Repository, Dependabot secrets | `LEIMA_NUGET_OWNER`, `LEIMA_NUGET_TOKEN` | the same restore, for Dependabot's update jobs |
| GitHub Actions | `GITHUB_TOKEN` (automatic) | restore in CI (`packages: read`) and publish in the release workflow |

Dependabot secrets are separate from Actions secrets: a value set in one is not visible in the other.

## Local development (Aspire AppHost)

### The AppHost fails to start because the container name `leima-postgres` is already in use
**Symptom:** starting `aspire/LeiMa.AppHost` fails with a Docker error that the name `leima-postgres` is already taken.

**Cause:** the AppHost gives the PostgreSQL container the fixed name `leima-postgres`, so it is easy to find in Docker. Aspire normally removes the container when the AppHost stops. If the AppHost was killed or crashed, the old container stays, and Docker refuses a second container with the same name.

**Fix:**
```bash
docker rm -f leima-postgres
```
`-f` stops the container if it is still running and then removes it. The data is not lost: it lives in the Docker volume (name starts with `leima.apphost-`), which this command does not touch, so the next start reuses it.

### How do I reset the local database?
Remove the container and then the volume, so the next start creates an empty database:
```bash
docker rm -f leima-postgres
docker volume ls --filter name=leima.apphost
docker volume rm <volume name from the list>
```
This deletes all local job and task data. The volume name contains a hash, so list it first. The generated database password is kept in the AppHost user secrets and is reused, so you do not need to touch it.

### The AppHost reports `Container runtime 'docker' could not be found` or `context deadline exceeded`
**Cause:** Aspire checks the container runtime at startup, including `docker network ls`. When Docker Desktop's network component is stuck, that command hangs. Other commands such as `docker ps` can still work, which makes the problem confusing.

**Check:**
```bash
docker network ls
```
If this hangs and never prints a table, Docker Desktop is stuck.

**Fix:** restart Docker Desktop (this stops your other running containers) and start the AppHost again.

### Windows asks whether to trust a `localhost` certificate the first time I run the AppHost
**Cause:** `dotnet run` on the AppHost goes through the Aspire CLI, which trusts the ASP.NET Core HTTPS development certificate for your user account (the same as `dotnet dev-certs https --trust`). It only applies to `localhost` on your machine.

**Undo:**
```bash
dotnet dev-certs https --clean
```
The next run creates and trusts the certificate again.

### `dotnet run` on the AppHost fails with "cannot find LeiMa.AppHost.exe"
**Cause:** the Aspire CLI starts the Debug build. A Release-only build is not found.

**Fix:** build without `-c Release` (`dotnet build`), then run it again.

## Runner database and migrations

### The migrator logs two errors on its first run against an empty database
**Symptom:** the first start of `LeiMa.Runner.Migrator` on a new, empty database logs two `Failed executing DbCommand` errors for `__EFMigrationsHistory`, and then reports success and exits with code 0.

**Cause:** EF Core first looks for the migrations history table to see which migrations were applied. On a new database it does not exist yet, so PostgreSQL answers with an error, which EF logs and handles by creating the table. Nothing is wrong. The errors do not appear on later runs.

**What to do:** nothing, as long as the migrator ends with exit code 0 and the Api starts. If it does not, read the first error that is *not* about `__EFMigrationsHistory`.

### Can two migrators run at the same time?
Yes, since the fix for #115. `RunnerDatabase.MigrateAsync` holds a PostgreSQL advisory lock for the whole run and reads the pending migrations only after taking it, so a second migrator waits and then finds nothing to do (ADR 0006). `MigrationTests` checks that a run waits while another session holds the lock and continues when it is released, and that three runs at once apply each migration once.

**Why EF Core's own lock is not enough:** it is taken per migration, after the pending list was read. With two or more pending migrations, a second migrator could plan a migration that the first finished meanwhile and fail with `relation ... already exists` (the loser rolls back, so the database stays correct, but the run exits with an error). Our earlier claim that EF's lock covers the whole run was only checked with one migration.

**Connect directly, not through a pooler:** the lock is a session-level lock, so the migrator must use a direct connection. On Azure Database for PostgreSQL Flexible Server that is port 5432, never the built-in PgBouncer on port 6432 (transaction mode by default), which can move the lock to another server connection. If the Api connects through a pooler, give the migrator its own connection string.

### `dotnet ef` fails with "The connection string 'runner' is not configured"
**Cause:** the tool builds the startup project (`LeiMa.Runner.Migrator`) to find the `DbContext`, and the Runner reads its connection string `runner` from configuration, which is not set when you run the tool by hand. The AppHost normally provides it.

**Fix:** set a placeholder; the tool does not connect for `migrations add` or `migrations list --no-connect`:
```bash
ConnectionStrings__runner="Host=localhost;Database=design_time_only" dotnet ef migrations list --no-connect \
  --project services/LeiMa.Runner/src/LeiMa.Runner.Infrastructure \
  --startup-project services/LeiMa.Runner/src/LeiMa.Runner.Migrator
```
In PowerShell, set the variable first: `$env:ConnectionStrings__runner = "Host=localhost;Database=design_time_only"`. The tool version is pinned in `dotnet-tools.json` (run `dotnet tool restore`).

### The integration tests are skipped on my machine
**Cause:** they need Docker (Testcontainers starts PostgreSQL). Locally they are skipped when Docker is not running; on CI they fail instead, so they are never silently skipped. Start Docker Desktop and run `dotnet test services/LeiMa.Runner/LeiMa.Runner.slnx` again. If `docker` hangs, see the Docker Desktop entry under Local development.

### Tasks come back in the wrong order after a database change
`GetAsync` orders the tasks by `Position` in the query. Without it, EF orders only by the job id and PostgreSQL happens to return the tasks in position order because of the unique `(JobId, Position)` index, which is not guaranteed. A test drops that index and reverses the stored positions to prove the explicit ordering works. Keep the `OrderBy` when changing the query.

## Runner API

### The Api refuses to start with "DataAnnotation validation failed for 'RunnerLimitsOptions'"
**Cause:** a value under `Runner:Limits` is outside its allowed range, for example `MaxTasksPerJob` set to `0` or `MaxRequestBodyBytes` under 1024. The limits are checked when the service starts, so a wrong value stops it at once instead of causing odd refusals later.

**Fix:** correct the value in `appsettings.json`, the environment (`Runner__Limits__MaxTasksPerJob`) or whichever source sets it. The message names the setting and the allowed range. The keys, defaults and ranges are listed in the Runner `CLAUDE.md`.

### My job is refused with `task.placeholder_invalid` or `task.placeholder_reference_invalid`
A placeholder has the form `{{tasks.<n>.output.<path>}}`, for example `{{tasks.1.output.items[0].id}}`.
- `task.placeholder_invalid`: the text is not well formed. Common causes: spaces inside the braces (`{{ tasks.1.output.id }}`), a missing closing `}}`, `output` without a path, or a task number of `0` or a letter. To write the characters `{{` as plain text, use `\{{`.
- `task.placeholder_reference_invalid`: `<n>` must be the position of an **earlier** task. A task cannot use its own output or the output of a later one, and the task must exist.

The message names the task (`Task 2: ...`). Placeholders are checked when the job is created; whether the output really has that path is only known when the task runs.

### A test that sends a request over the size limit gets 201, not 413
**Cause:** the in-memory test server used by `WebApplicationFactory` does not enforce request body size limits. Kestrel, the real server, does.

**What to do:** do not try to prove the 413 in an integration test. Test what the endpoint declares (its `IRequestSizeLimitMetadata`, as `JobEndpointTests` does) and check the real behaviour by hand: start the Api and post a body over the limit with `curl`; it answers `413` with ProblemDetails.

### My date filter on `GET /jobs` is refused with `query.date_invalid` although the date looks right
**Cause:** in a URL a `+` means a space, so `updatedFrom=2026-12-01T10:00:00+02:00` reaches the Api as `2026-12-01T10:00:00 02:00`, which is not an ISO 8601 date.

**Fix:** write the offset as `%2B02:00` (`updatedFrom=2026-12-01T10:00:00%2B02:00`), or use UTC with `Z`. HTTP clients that build the query from parameters do this encoding for you. A date without a time is midnight UTC, `From` is included and `To` is excluded.

### `GET /jobs?deletedFrom=...` returns deleted jobs although I did not ask for them
A range on `deleted` can only match deleted jobs, so `deletedFrom` and `deletedTo` imply `includeDeleted=true`. Live jobs have no deletion time and never match. To list live and deleted jobs together without a range, use `includeDeleted=true`.

### `GET /jobs` with a page number past the end returns 200, not an error
An empty `items` with the real `totalCount` is the answer, not a failure. A bad number (`page=0`, `page=abc`) is `400` with `query.page_invalid`; the limit of `pageSize` is `Runner:Limits:MaxPageSize`.

### `taskType` and `taskStatus` on `GET /jobs` return fewer jobs than I expected
Both must hold on the **same task**: `taskType=x&taskStatus=Failed` returns jobs whose task of type `x` failed, not jobs that have an `x` task and, somewhere, a failed task. Use one filter alone for the looser question. A job with several matching tasks is still listed and counted once.

### The Api refuses to start with "Body was inferred but the method does not allow inferred body parameters"
**Cause:** an endpoint parameter bound with `[AsParameters]` has a property type that ASP.NET Core cannot read from the query string, such as `IReadOnlyList<string>`; it then assumes a request body, which a `GET` cannot have. The Api fails at startup, so every integration test fails at once.

**Fix:** use an array (`string[]`) for repeated query values like `status=A&status=B`. `ListJobsRequest` does this.

### CI fails with `NU1903: Package '...' has a known high severity vulnerability`
**Cause:** NuGet audit reports a security advisory that was published after the last green build, and warnings are errors, so a build that did not change can start failing. It is often a transitive package (not listed in a `.csproj`). `dotnet list <project> package --vulnerable --include-transitive` shows which package and which advisory.

**Fix:** move the package that brings it in to a patched version, or pin the transitive package: in `libs/dotnet/LeiMa.Common/Directory.Packages.props` `CentralPackageTransitivePinningEnabled` is on, so a `PackageVersion` entry for the package sets the version of the transitive one too (see `Microsoft.Bcl.Cryptography`, which `Microsoft.IdentityModel.Tokens` asks for at a vulnerable version). Remove the pin once the package that brings it in has moved past it. Pinning is not on in the service solutions: it turns every centrally managed direct version that is lower than a transitive one into an error (NU1109), so enable it there only together with that cleanup. The AppHost has no central package management, so there a transitive package is pinned with a direct `PackageReference` (see `YamlDotNet` in `LeiMa.AppHost.csproj`).

### `DELETE /jobs/{id}` is refused with `job.not_deletable`
**Cause:** the job is `Queued` or `Running`. ADR 0004 does not allow deleting a job that is waiting for a worker or being executed, because a worker may claim or run it at any moment.

**Fix:** stop the job, or cancel it if it has not started, and delete it once it is `Stopped`, `Cancelled`, `Failed` or `Succeeded`. Stop and cancel come with story #52; until then a queued job cannot be removed through the API. Allowing the delete of a queued job that no worker has picked up would change ADR 0004, so it needs a new ADR first.

### `DELETE /jobs/{id}?hard=true` is refused with `job.not_soft_deleted`
A job is removed for good only in a second, deliberate step: call `DELETE /jobs/{id}` first (it only marks the job as deleted and keeps its data), then `DELETE /jobs/{id}?hard=true`. This also protects against a mistyped `hard=true` on a live job. A hard delete removes the job and its tasks and cannot be undone; there is no restore.

### A delete returns `409` with `job.concurrency_conflict`
Someone changed the job between the moment the Api loaded it and the moment it saved the delete, for example a worker that claimed it. Nothing was deleted. Call the endpoint again: the job is loaded in its new state, so a job that is now `Running` is refused with `job.not_deletable`, and one that is still deletable is deleted. Deleting a job that is already soft-deleted is `204` and changes nothing, so repeating the call is always safe.

### A configured task type entry is silently ignored instead of refused
**Cause:** the configuration binder fills a record through its constructor, and when a constructor parameter without a default value has no configuration value, it skips the whole list item instead of passing `null`. An entry that forgot `ActionUrl` then never reached the checks, and the service started without it.

**Fix:** every parameter of `TaskTypeEntry` has a default (`= null`), so a missing value arrives as `null` and the catalog refuses the entry by name. Keep this for any record bound from a configuration list.

### `POST /jobs` returns `400` with `task.type_unknown`
**Cause:** the task type is not in `Runner:TaskTypes`. Types are compared exactly, after trimming, and case-sensitively (`Provider.List` is not `provider.list`). With no task types configured every job is refused. In development the types are the samples in `appsettings.Development.json`; in other environments set them through configuration, for example `Runner__TaskTypes__0__Type`, `Runner__TaskTypes__0__ActionUrl` and `Runner__TaskTypes__0__StatusUrl`.

**Fix:** add the type to the configuration and restart the Api (the list is read at startup only). The message names the task and the type, for example `Task 2: No task type 'provider.nope' is configured.`

### The Api stops at startup with `Runner:TaskTypes:<n> (...)`
**Cause:** an entry of `Runner:TaskTypes` is wrong; the message says which one (by position and type) and what is wrong, such as a missing `ActionUrl`, a `StatusUrl` without `{executionId}`, a URL with credentials, a duplicate type or a `DefaultTimeoutSeconds` above `Runner:Limits:MaxTaskTimeoutSeconds`. The first wrong entry is reported. URLs are not repeated in the message.

**Fix:** correct the entry; see the table in the Runner `CLAUDE.md` (Task types). In a list set through environment variables the position is the number in the name (`Runner__TaskTypes__1__...` is `Runner:TaskTypes:1`).

### A task fails with `ParameterResolutionFailed`
**Cause:** a `{{tasks.<n>.output.<path>}}` placeholder in the task's parameters could not be resolved when the task was about to start (the provider was not called). The message says which kind of problem it is:
- `task <n>, which has no output`: that task has not succeeded (it is pending, running or failed).
- `no property` or `no list element`: the path does not exist in that output. Names are case-sensitive (`Id` is not `id`). List indexes start at 0 (`items[0]` is the first element), while task numbers start at 1 (`tasks.1` is the first task).
- `nested too deeply`: the outputs put into the parameters make them deeper than 64 levels.

The message never quotes the path or the output, because both can hold sensitive data.

**Fix:** compare the placeholder in the task's parameters (`GET /jobs/{id}` shows them unresolved) with what the earlier task really returned (the `job_tasks` table; the Api does not return outputs), then create the job again with the right path. See [Placeholders](../services/LeiMa.Runner/CLAUDE.md#placeholders).

### A task fails with `provider.invalid_response`
**Cause:** the provider answered `200` or `202`, but the body does not follow the [task API contract](../services/LeiMa.Runner/CLAUDE.md#task-api-contract-for-providers): it is not a JSON object, the start answer has no `executionId` of 1 to 200 characters, or the status answer has no `status` that is exactly `Running`, `Succeeded` or `Failed` (compared exactly, so `succeeded` is refused). The failure is permanent and is not retried, because asking again would give the same answer. The message never repeats the body (it comes from outside and can hold sensitive data).

**Fix:** correct the provider, or put an adapter in front of it. To see what it sends, call it yourself with the same headers; Runner does not log bodies.

### A task fails with `provider.unavailable`, `provider.rejected`, `ExecutionNotFound` or `TimedOut`
**Cause:** the code says which rule ended the task; the table in the Runner `CLAUDE.md` ([Task execution](../services/LeiMa.Runner/CLAUDE.md#task-execution)) has all of them.
- `provider.unavailable`: the start call kept failing transiently (`408`, `429`, `5xx`, a network error or a timeout) through all its retries.
- `provider.rejected`: any other non-success status; the message has the number. A `404` on the start call is this one, not `ExecutionNotFound`.
- `ExecutionNotFound`: the status call answered `404`, so the provider does not know the execution (it forgot it, or the Runner asked for the wrong one).
- `TimedOut`: the task did not finish within its `timeoutSeconds` (or its task type's default), counted from the first start and also while the Runner was down. A provider that is only slow needs a longer timeout on the task.

**Fix:** read the code and the status number in the task's error code and message (the `job_tasks` table; `GET /jobs/{id}` does not return them yet), then check the provider for that status. The settings that govern retries are in [Execution configuration](../services/LeiMa.Runner/CLAUDE.md#execution-configuration).

### A test of the task executor never finishes
**Cause:** the executor waits the task type's polling interval on the injected `TimeProvider`, which in the integration tests is a fake clock that only moves when the test moves it. Retry waits of the HTTP client use the same clock.

**Fix:** run the task with `RunnerApiHost.ExecuteTaskAsync`, which advances the fake clock one second at a time while the executor runs. A test that calls the executor itself must do the same (`Advance` in a loop with a short real `Task.Delay`).

### The tests pass after a change, but they ran the old code
**Cause:** a compile error in a test file (for example a missing `using`) makes `dotnet test` stop at the build, but a filter on the output such as `grep Passed` can still show the results of the last successful run.

**Fix:** read the build output before the test result, or search for `error` as well as `Passed`. A failing build never counts as a pass.

### A job stays `Running` and nothing happens
**Cause:** no instance is working on it any more, and until #51 nothing picks up a `Running` job again, also not after a restart. It was left like this because the instance stopped while running it, or the run ended early: the log has `Job <id> was interrupted by the shutdown`, `Job <id> stopped with <exception type>` or `Job <id> was not run to its end: <code>` (nothing at all if the process was killed).

**Find them:** `GET /jobs?status=Running`, and check `updatedAt` and the log. A long task also keeps a job `Running`, so an old `updatedAt` alone does not prove it is abandoned.

**Fix:** queue the job again by hand. Do this **only when no instance is still running it**, or it runs twice at the same time. There is no Api call for it yet, so use SQL on the `runner` database (locally: `docker exec -it leima-postgres sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -U postgres -d runner'`):
```sql
UPDATE jobs SET "Status" = 'Queued', "UpdatedAt" = now()
WHERE "Id" = '<job id>' AND "Status" = 'Running';
```
Leave the tasks as they are. The job is claimed again, succeeded tasks are not run again, and a `Running` task resumes: with an `executionId` it is only polled, without one the action call is repeated with the same `Idempotency-Key`. Its timeout still counts from the first start, so after a long stop a task the provider still reports as running fails with `TimedOut`.

### A new job stays `Queued`
**Cause and fix**, by what the log of the Api says:
- `Running jobs is turned off`: `Runner:RunJobs` is `false` on this instance.
- `Running queued jobs, at most <n> at once`, and `n` jobs are already `Running`: the job waits for a free slot (`Runner:MaxConcurrentJobs`). Jobs left `Running` by a stopped instance do **not** take a slot.
- `Claiming a job failed with <exception type>`, repeated: the database cannot be reached, or its migrations were not applied. See [Runner database and migrations](#runner-database-and-migrations).
- Otherwise the queue is taken oldest first, so older jobs go before it; an idle instance can also take up to `Runner:QueuePollSeconds` to notice it.
