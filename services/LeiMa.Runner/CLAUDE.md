# LeiMa.Runner

Runs jobs made of ordered tasks against external provider APIs and keeps their state in PostgreSQL, so jobs survive restarts. Decisions: [ADR 0003](../../docs/adr/0003-runner-service-architecture.md) (architecture) and [ADR 0004](../../docs/adr/0004-runner-execution-model.md) (execution model). Tracking: feature #33.

**State:** skeleton, persistence, job creation, reading, deleting, task types and executing tasks with their placeholders, and running queued jobs (Stories #36, #41, #42, #43, #45, #46, #48, #49 and #50). The layers, health endpoints, local setup, job and task domain model, `IJobRepository` with its EF Core implementation, `IJobReadStore` for reads, the migrator, the integration tests, `POST /jobs`, `GET /jobs/{id}`, `GET /jobs`, `DELETE /jobs/{id}`, the configured task types (`ITaskProvider`), the task API contract, the HTTP task client with its retries, the placeholder resolution (`PlaceholderResolver`), the `TaskExecutor` and the [job runner](#job-runner) exist; the other job features (update, lease and resume, control, authorization) are in the backlog (stories #44, #47 and #51 to #54).

## Responsibilities
- Owns jobs and tasks: their definition, status, queue, execution and history.
- Owns the task API contract that providers must follow (action call plus status polling, ADR 0004).
- Does not own provider credentials or user identity: tokens come from LeiMa.Identity.Api (not built yet) through `ITokenProvider`.

## Public API / events
- Now: `/health/live` and `/health/ready` (anonymous), `POST /jobs`, `GET /jobs/{id}`, `GET /jobs` and `DELETE /jobs/{id}`. Unknown routes return a ProblemDetails response.
- Planned: update, stop, cancel and restart for jobs. No events yet.
- **Authorization:** the job endpoints are anonymous until story #54 (there is no identity service yet). This is a deliberate exception to "authorization on every endpoint"; do not expose the Runner beyond local development before #54.

### POST /jobs
Creates a queued job. Request:
```json
{
  "name": "Nightly sync",
  "description": "optional",
  "tasks": [
    { "taskType": "provider.list", "parameters": { "page": 1 }, "timeoutSeconds": 90 },
    { "taskType": "provider.sync", "parameters": { "customerId": "{{tasks.1.output.items[0].id}}" } }
  ]
}
```
- Positions are the order of `tasks` (1 to n). `parameters` is optional (stored as `{}`) and must be a JSON object; `timeoutSeconds` is optional (the task type's default applies, ADR 0004). Names are at most 200 characters, descriptions 2000, task types 100.
- Success: `201 Created`, header `Location: /jobs/{id}` and the job, in the same shape as `GET /jobs/{id}` (below): status `Queued`, task statuses `Pending`, placeholders as sent.
- Refused requests return ProblemDetails with the `code` extension and store nothing: `400` for the rules below, `413` for a body over the limit, `415` for a body that is not JSON. Malformed JSON and an empty body are `400`.
- Every task type must be configured (see [Task types](#task-types-configuration)): the first task whose type is not is refused. The type is compared after trimming, exactly and case-sensitively, so `Provider.List` is not `provider.list`.

| Code | Refused when |
|---|---|
| `job.name_required`, `job.name_too_long`, `job.description_too_long` | the name is missing or blank, or the name or description is too long |
| `job.tasks_required`, `job.too_many_tasks` | there are no tasks, or more than `MaxTasksPerJob` |
| `task.required` | an item of `tasks` is `null` |
| `task.type_required`, `task.type_too_long` | the task type is missing or too long |
| `task.type_unknown` | the task type is not configured (also when no task types are configured at all); the message names the task and the type, cut at 100 characters |
| `task.parameters_invalid` | `parameters` is not a JSON object (a string, number, `true` or an array) |
| `task.timeout_invalid`, `task.timeout_too_long` | the timeout is zero or negative, or above `MaxTaskTimeoutSeconds` |
| `task.placeholder_invalid` | a placeholder is not well formed |
| `task.placeholder_reference_invalid` | a placeholder refers to the same task, a later task or a task that does not exist |

Error messages name the task (`Task 2: ...`). They and the logs never contain the request itself (names and parameters may hold sensitive data); the log has job ids, task counts and error codes.

```mermaid
flowchart LR
    C["Client"] -->|"POST /jobs"| E["JobEndpoints<br/>(Api)"]
    E --> U["CreateJob<br/>(Application)"]
    U -->|"Job.Create validates"| D["Job, JobLimits<br/>(Domain)"]
    U -->|"GetAsync per task type"| T["ITaskProvider<br/>(configured task types)"]
    U -->|"Add, SaveChangesAsync"| R["IJobRepository<br/>(PostgreSQL)"]
    E -->|"201 or ProblemDetails"| C
```

### GET /jobs/{id}
Returns one job with its tasks. Soft-deleted jobs are returned too, with their `deletedAt`.
```json
{
  "id": "0198…",
  "name": "Nightly sync",
  "description": "optional",
  "status": "Queued",
  "createdAt": "2026-12-01T10:00:00+00:00",
  "updatedAt": "2026-12-01T10:00:00+00:00",
  "startedAt": null,
  "finishedAt": null,
  "deletedAt": null,
  "tasks": [
    {
      "position": 1,
      "taskType": "provider.list",
      "parameters": { "page": 1 },
      "timeoutSeconds": 90,
      "status": "Pending",
      "startedAt": null,
      "finishedAt": null
    }
  ]
}
```
- Tasks come in `position` order. `parameters` are as stored, so placeholders are still unresolved. `timeoutSeconds` is `null` when the task type's default applies.
- `startedAt` is when the current run started and `finishedAt` is when it reached `Succeeded`, `Failed` or `Cancelled`; both are `null` otherwise. The [job runner](#job-runner) sets them; a restart (#52, not built yet) clears them.
- An unknown id is `404` with the code `job.not_found`. An id that is not a GUID is `400` from ASP.NET Core, without a `code`.

```mermaid
flowchart LR
    C["Client"] -->|"GET /jobs/{id}"| E["JobEndpoints<br/>(Api)"]
    E --> U["GetJob<br/>(Application)"]
    U -->|"GetAsync, no tracking"| R["IJobReadStore<br/>(PostgreSQL)"]
    E -->|"200, or 404 job.not_found"| C
```

### GET /jobs
Lists jobs as a page of summaries, newest first (`createdAt`, then `id`). Every parameter is optional.
```json
{
  "items": [
    {
      "id": "0198…",
      "name": "Nightly sync",
      "description": "optional",
      "status": "Queued",
      "taskCount": 2,
      "createdAt": "2026-12-01T10:00:00+00:00",
      "updatedAt": "2026-12-01T10:00:00+00:00",
      "startedAt": null,
      "finishedAt": null,
      "deletedAt": null
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```
- An item has no `tasks` and no parameters; get the job for those. No match is `200` with `items: []` and `totalCount: 0`; a page past the end is the same with the real `totalCount`.
- **Paging:** `page` (default 1) and `pageSize` (default 20, at most `MaxPageSize`, see Limits). `totalCount` counts the jobs that match the filters, not all jobs.
- **Deleted jobs:** soft-deleted jobs are left out unless `includeDeleted=true` (`false` is the default).
- **Filters** combine with AND, apply before the count and the paging, and ignore surrounding spaces; a blank text filter is no filter.

| Parameter | Keeps jobs where |
|---|---|
| `name`, `description` | the text contains the value, ignoring case; `%` and `_` are ordinary characters |
| `status` | the status is any of the values, ignoring case; repeat it: `status=Queued&status=Running` |
| `taskType` | a task has exactly this type (case-sensitive) |
| `taskStatus` | a task has this status, ignoring case |
| `createdFrom`, `createdTo`, `updatedFrom`, `updatedTo`, `startedFrom`, `startedTo`, `finishedFrom`, `finishedTo`, `deletedFrom`, `deletedTo` | the time is in the range (see below) |

- `taskType` and `taskStatus` together must hold **on the same task**: `taskType=x&taskStatus=Failed` is a job whose task of type `x` failed, not a job with some `x` task and some failed task. A job with several matching tasks is listed and counted once.
- **Dates** are ISO 8601: `2026-12-01`, `2026-12-01T10:30Z`, `2026-12-01T10:30:00Z` or `2026-12-01T10:30:00.123+02:00`, converted to UTC. A date without a time is midnight UTC, and a time without an offset is UTC. `From` is **included** and `To` is **excluded**, and either can be used alone. `From` must be before `To`, so equal bounds are refused.
- A job that has no value for the field (not started, not finished, not deleted) never matches a range on it. `deletedFrom` and `deletedTo` only match deleted jobs, so they return them even without `includeDeleted`.
- In a URL a `+` is a space: write the offset as `%2B02:00`, or use `Z`.

| Code (all `400`) | Refused when |
|---|---|
| `query.page_invalid`, `query.page_size_invalid` | the number is not a whole number from 1 up to the largest `int` (`page`) or to `MaxPageSize` (`pageSize`); the message gives the valid range |
| `query.include_deleted_invalid` | `includeDeleted` is not `true` or `false` |
| `query.status_invalid`, `query.task_status_invalid` | the status does not exist; the message lists the valid ones |
| `query.date_invalid` | a date is not in the formats above; the message names the parameter |
| `query.date_range_invalid` | `From` is not before `To` |

Messages quote at most 40 characters of the client's value, and no request value is logged.

```mermaid
flowchart LR
    C["Client"] -->|"GET /jobs?filters"| E["JobEndpoints<br/>(Api)"]
    E --> U["ListJobs<br/>(Application)"]
    U -->|"JobListQueryParser<br/>raw strings to JobListQuery"| Q["JobListQuery"]
    U -->|"ListAsync(query)"| R["IJobReadStore<br/>(PostgreSQL)"]
    R -->|"count, then one page"| U
    E -->|"200 PagedResult, or 400 query.*"| C
```

### DELETE /jobs/{id}
Deletes a job in two steps, so that a permanent delete is always deliberate. The response is `204 No Content` with no body.
- **Soft delete** (`DELETE /jobs/{id}`, or `hard=false`): sets `deletedAt` to now and moves `updatedAt`. The job and its tasks stay in the database: the job is left out of `GET /jobs` unless `includeDeleted=true`, and `GET /jobs/{id}` still returns it. Deleting a job that is already soft-deleted is `204` and changes nothing (`deletedAt` keeps its first value), so a retry is safe.
- **Hard delete** (`DELETE /jobs/{id}?hard=true`): removes the job and its tasks for good (the foreign key cascades), and only works on a job that was soft-deleted first. `GET /jobs/{id}` is `404` afterwards. There is no restore.
- Only a job that is `Stopped`, `Succeeded`, `Failed` or `Cancelled` can be deleted. A `Queued` or `Running` job is refused (ADR 0004): stop it, or cancel it if it has not started (#52, not built yet), then delete it.
- `hard` is `true` or `false`, ignoring case and spaces; missing or blank means `false`.

| Code | Response | Refused when |
|---|---|---|
| `job.not_found` | `404` | no job has the id |
| `job.not_deletable` | `409` | the job is `Queued` or `Running` |
| `job.not_soft_deleted` | `409` | `hard=true` on a job that was not soft-deleted |
| `job.concurrency_conflict` | `409` | someone changed the job after it was loaded, for example a worker that claimed it; nothing is changed, so retry |
| `query.hard_invalid` | `400` | `hard` is not `true` or `false`; the message does not repeat the value |

An id that is not a GUID is `400` from ASP.NET Core, without a `code`. The log has job ids and error codes only.

```mermaid
stateDiagram-v2
    [*] --> Live: POST /jobs
    Live --> SoftDeleted: DELETE, if not Queued or Running
    SoftDeleted --> SoftDeleted: DELETE again, no change
    SoftDeleted --> [*]: DELETE with hard=true
```

### Placeholders
A string in `parameters` (also nested in objects and lists) can use `{{tasks.<n>.output.<path>}}` (ADR 0004): `<n>` is the 1-based position of an **earlier** task and `<path>` is names joined by dots, each optionally followed by `[index]` (0-based), for example `items[0].id`. Names use letters, digits, `_` and `-`; spaces inside the braces are not allowed. A literal `{{` is written `\{{`. Property names are not checked. Creation validates the syntax and the reference; the values are resolved when the task runs, with the same `PlaceholderParser`.

**At run time** `PlaceholderResolver` (Domain) resolves them just before the action call, from the outputs of the earlier tasks of the job that `Succeeded`. The stored parameters keep the placeholders; the resolved values are sent and not stored.
- A string that is exactly one placeholder becomes the referenced JSON value with its type: a number stays a number, an object stays an object.
- Inside a longer string the value is inserted as text: a string as it is, any other value as compact JSON (`2`, `true`, `null`, `{"a":1}`).
- A task that did not succeed, a property or list element that the output does not have (names are case-sensitive), or a result nested deeper than 64 levels fails the task with `ParameterResolutionFailed`. The provider is not called and it is not retried. The message never holds a path or an output value.
- A resumed task without an `executionId` resolves again from the same stored outputs; one with an `executionId` resolves nothing.

For example, when task 1 ended with the output `{ "total": 2, "items": [ { "id": "c-101" } ] }`:

| Parameters of task 2 | Sent to the provider |
|---|---|
| `{ "count": "{{tasks.1.output.total}}" }` | `{ "count": 2 }` |
| `{ "note": "customer {{tasks.1.output.items[0].id}}" }` | `{ "note": "customer c-101" }` |

```mermaid
flowchart LR
    S["Stored parameters<br/>with placeholders"] --> R["PlaceholderResolver"]
    O["Outputs of earlier<br/>succeeded tasks"] --> R
    R -->|"resolved"| C["Action call"]
    R -->|"cannot resolve"| F["Failed:<br/>ParameterResolutionFailed"]
```

### Task types (configuration)
A task type says which provider API runs a task. The types are a list in `Runner:TaskTypes`, read once at startup (changing them needs a restart; live reload comes with #53). A list of objects, so that it also works with environment variables (`Runner__TaskTypes__0__Type`).
```json
{
  "Runner": {
    "TaskTypes": [
      {
        "Type": "provider.sync",
        "ActionUrl": "https://provider.example.com/tasks/sync",
        "StatusUrl": "https://provider.example.com/tasks/{executionId}",
        "PollingIntervalSeconds": 2,
        "DefaultTimeoutSeconds": 600
      }
    ]
  }
}
```

| Key | Required | Rule |
|---|---|---|
| `Type` | yes | the name used in a job's tasks; at most 100 characters, no spaces at the start or end, unique (compared case-sensitively) |
| `ActionUrl` | yes | absolute `http` or `https` URL, without credentials |
| `StatusUrl` | yes | like `ActionUrl`, and it contains `{executionId}`, where the execution id goes (escaped, so it cannot change the URL) |
| `PollingIntervalSeconds` | no | at least 1; `5` if missing |
| `DefaultTimeoutSeconds` | no | from 1 to `MaxTaskTimeoutSeconds`; if missing, `3600` or `MaxTaskTimeoutSeconds` when that is lower. A task's own `timeoutSeconds` wins (ADR 0004) |

- **Checked at startup:** a wrong entry stops the service with a message that names the entry by position and type, for example `Runner:TaskTypes:1 ('provider.sync'): ActionUrl is required.` The first wrong entry is reported. The messages and logs never contain the configured URLs; tokens are never configured (they come from `ITokenProvider`).
- **No types configured is valid:** the service starts, but every type is unknown, so `POST /jobs` refuses every job with `task.type_unknown`.
- **Jobs already stored** keep their tasks even if a type is later removed from the configuration; only creation checks the types.
- **Development:** `appsettings.Development.json` in the Api has two sample types (`sample.list`, `sample.sync`) on the placeholder host `provider.example.com`. They do not exist as real providers.
- **In code:** `ITaskProvider.GetAsync(type)` (Application, `TaskTypes/` folder) returns a `TaskTypeDefinition` (action URL, status URL template, polling interval, default timeout) or the not-found error `task.type_unknown`. `TaskTypeCatalog` checks the entries and is the configuration-based implementation; the Api's `TaskTypesOptions` binds the list and validates it on start.

```mermaid
flowchart LR
    C["Runner:TaskTypes<br/>(configuration)"] -->|"bound at startup"| O["TaskTypesOptions<br/>(Api)"]
    O -->|"checked by"| K["TaskTypeCatalog<br/>(Application)"]
    K -->|"implements"| P["ITaskProvider"]
    P -->|"unknown type: task.type_unknown"| U["CreateJob"]
    P -->|"definition (later)"| X["task execution (#48)"]
```

### Task API contract (for providers)
Every provider API that runs tasks must follow this contract (ADR 0004); one that does not needs an adapter in front of it. Runner owns the contract and publishes it here, never in a shared package. The two URLs of a task type come from its configuration ([Task types](#task-types-configuration)).

**Action call** starts the task: `POST` to the task type's `ActionUrl`, body = the task's `parameters` (placeholders already resolved).

| Header | Value |
|---|---|
| `Idempotency-Key` | `<taskId>:<run>`. The same for every retry, resume and takeover of one run of a task, and new only after a restart (the run number grows) |
| `X-Correlation-Id` | `<jobId>-<position>-<run>`. The same for every call of one run of a task; different per task and per run |
| `Authorization` | `Bearer <token>`, only when the token provider gives one (none yet: story #54) |

- Success is `200` or `202` with `{ "executionId": "<string>" }` (1 to 200 characters, kept as sent).
- The provider must remember each key with its `executionId`: a call with a key it knows starts nothing and returns the stored `executionId`. The same key with a different body should be refused (`422`). Keys are kept at least as long as the longest task timeout, plus a margin.

**Status call** asks how the execution is going: `GET` to the `StatusUrl` with `{executionId}` filled in, with the same `X-Correlation-Id` and `Authorization` headers. Success is `200` with:
```json
{ "status": "Running" }
{ "status": "Succeeded", "output": { "items": [ { "id": "c-101" } ] } }
{ "status": "Failed", "error": { "code": "quota", "message": "Out of quota" } }
```
- `status` is required and compared exactly. `output` is optional (a missing one is stored as JSON `null`, so a task that only reports success, like a ping, is valid) and any JSON value is accepted, up to `Runner:Execution:MaxOutputBytes`. `error` and its two fields are optional; a `Failed` without a code is stored with the code `Unknown`.
- A `404` means the provider does not know the execution.

**What Runner does with an answer.** Calls are retried by the HTTP resilience handler with exponential backoff and jitter (settings under [Execution](#execution-configuration)); `Retry-After` is honoured.

| Answer | Class | Result |
|---|---|---|
| `200`/`202` with an `executionId` (start), `200` with a valid `status` (status call) | success | the task goes on |
| `408`, `429`, any `5xx`, a network error or a call timeout | transient | the call is retried; if it still fails: the start call fails the task with `provider.unavailable`, while a status call is asked again at the next poll |
| any other status (400, 401, 403, 404 on the start call, 422, ...) | permanent | not retried; the task fails with `provider.rejected` |
| `404` on the status call | unknown execution | the task fails with `ExecutionNotFound` |
| `200` whose body breaks the contract (not a JSON object, no valid `executionId` or `status`) | permanent | the task fails with `provider.invalid_response` |
| `Failed` with an `error` | the provider's own failure | the task fails with the provider's `code` and `message` |

Failure messages and logs hold status numbers and codes only, never the URL, the headers, the body or the text of an exception (they can hold sensitive data).

```mermaid
sequenceDiagram
    participant R as Runner
    participant P as Provider task API
    R->>P: POST ActionUrl + parameters (Idempotency-Key, X-Correlation-Id)
    P-->>R: 202 { executionId }
    loop every polling interval until finished or timeout
        R->>P: GET StatusUrl (executionId)
        P-->>R: 200 { status: Running }
    end
    P-->>R: 200 { status: Succeeded, output } or { status: Failed, error }
```

### Task execution
`TaskExecutor` (Application, `TaskExecution/` folder) runs **one task**: `ExecuteAsync(jobId, position, cancellationToken)`. The [job runner](#job-runner) calls it for each task of a claimed job.

- **Pending task:** it is marked `Running` and saved first, so `StartedAt` is the time the Runner began. Then the action call is made, the `executionId` is saved, and the status is polled.
- **Running task** (the Runner stopped while it ran): `StartedAt` is kept, so the timeout still counts from the first start. A task **with** an `executionId` is only polled, the action is not called again. A task **without** one repeats the action call with the same `Idempotency-Key`, so a provider that did get the first call returns the same execution.
- **Finished task:** nothing happens and the result is success.
- **Polling** waits the task type's `PollingIntervalSeconds` before every status call. The interval is fixed: backing it off up to a maximum (ADR 0004) is a later refinement.
- **Result of `ExecuteAsync`:** success once the task is saved as `Succeeded` **or** `Failed` (a failed task is not an error of the executor; read the task). An error is returned for `job.not_found`, `task.not_found`, a move the task does not allow (`task.invalid_state`) and a save that lost against another writer (`job.concurrency_conflict`).

| The task fails with | When |
|---|---|
| the provider's `code` (`Unknown` if it sent none) | the status call says `Failed` |
| `task.type_unknown` | the task type is no longer configured |
| `ParameterResolutionFailed` | a placeholder in the parameters cannot be resolved (see [Placeholders](#placeholders)); the provider is not called |
| `provider.unavailable`, `provider.rejected`, `provider.invalid_response` | the action call fails, or a status call fails permanently (see the [contract](#task-api-contract-for-providers)) |
| `ExecutionNotFound` | the **status** call answers `404`: the provider does not know the execution (a `404` on the start call is `provider.rejected`) |
| `TimedOut` | the deadline passed and the provider has not finished (or did not answer) |
| `OutputTooLarge` | the output is over `Runner:Execution:MaxOutputBytes` |

**Timeout:** the task's own `timeoutSeconds`, else the task type's default. It runs from the saved `StartedAt` and covers the action call and the polling. It is checked after each poll that says `Running` or fails transiently, so it is noticed one polling interval late at most, and a provider that finishes at the deadline still counts. It is never retried.
The time is wall-clock time, also while the Runner is down: after a long stop the resumed task asks the provider first. A task the provider finished meanwhile counts as finished, but one that still says `Running` fails with `TimedOut` at once, even if the provider is fine. Pausing the clock during downtime would need more state and is not done.

**Who fails the task, and who does not.** A task that cannot run is failed and saved. An illegal move or a lost save is returned and the task is **not** failed: it is no longer in the state this worker knew, so writing more to it would work against whoever owns it now (ADR 0004: a worker that lost its job writes nothing further), and a second save of our stale copy would hit the same conflict. The executor does not retry: the task stays as last saved (`Running`, with its `executionId` if one was saved) and the caller, the [job runner](#job-runner), leaves the job `Running`; claiming it again, which resumes the task, comes with #51. A technical save failure (the database is down) is an exception, not a returned error: EF's retry strategy tries first, and if it still throws the task is likewise left `Running`. Cancelling the caller's `CancellationToken` throws `OperationCanceledException` and leaves the task `Running` (with its `executionId` once the provider gave one), so that the next worker can resume it.

```mermaid
flowchart LR
    P["Pending"] -->|"started:<br/>StartedAt saved first"| R["Running<br/>executionId saved, then polled"]
    R -->|"provider says Succeeded:<br/>output stored"| S["Succeeded"]
    R -->|"provider failure, rejected call,<br/>unknown execution, timeout,<br/>output too large"| F["Failed"]
```

### Job runner
Each Api instance runs queued jobs in the background (ADR 0004); nothing has to be called after `POST /jobs`.

- **Claiming** (`JobQueueService` in Infrastructure, `IJobQueue`): while a slot is free, the oldest queued job (`createdAt`, then `id`; soft-deleted jobs are left out) is locked with `FOR UPDATE SKIP LOCKED`, set to `Running`, leased to the instance and saved in one transaction, so two instances never get the same job. When the queue is empty it looks again after `QueuePollSeconds`; when all slots are busy it waits for a job to end.
- **Running** (`JobRunner` in Application): the tasks run one at a time in position order with the `TaskExecutor` ([Task execution](#task-execution)). Each job has its own DI scope.
- **Outcome:** the job is `Succeeded` when every task succeeded. It is `Failed` at the first failed task, and the later tasks stay `Pending`.
- **Errors:** a claim that throws is tried again after the poll interval. A job that cannot be run to its end (an error result or an exception) is logged with its id and a code or exception type, and stays `Running`. Neither stops the other jobs.
- **Shutdown:** nothing more is claimed and the running jobs are cancelled. They stay `Running`, and so does a task that was in progress.
- **Not there yet:** nothing picks up a `Running` job again, also not after a restart. Lease, heartbeat and resume are #51; stop, cancel and restart are #52. Until then see the [FAQ](../../docs/FAQ.md).

```mermaid
flowchart LR
    Q[("jobs<br/>Queued")] -->|"claim oldest,<br/>set Running"| S["JobQueueService<br/>(free slot)"]
    S -->|"one scope per job"| R["JobRunner"]
    R -->|"tasks in order"| X["TaskExecutor"]
    R -->|"all succeeded"| OK["Succeeded"]
    R -->|"first failed task"| KO["Failed"]
```

Settings, read from `Runner` and checked at startup (a wrong value stops the service):

| Key | Default | Allowed | Meaning |
|---|---|---|---|
| `RunJobs` | `true` | `true`, `false` | whether this instance runs jobs; with `false` it only serves the endpoints |
| `MaxConcurrentJobs` | 4 | 1 to 100 | jobs one instance runs at once |
| `QueuePollSeconds` | 5 | 1 to 60 | wait before looking again at an empty queue |
| `LeaseSeconds` | 60 | 5 to 3600 | how long a claim on a job holds without being renewed (ADR 0007); not renewed yet (#51) |

### Limits (configuration)
Read from `Runner:Limits` (`appsettings.json` in the Api, any configuration source can override). Out-of-range values stop the service at startup.

| Key | Default | Allowed | Applies to |
|---|---|---|---|
| `MaxTasksPerJob` | 100 | 1 to 1000 | tasks in one job |
| `MaxTaskTimeoutSeconds` | 86400 | 1 to 604800 | `timeoutSeconds` of a task |
| `MaxRequestBodyBytes` | 1048576 | 1024 to 104857600 | the body of `POST /jobs` (HTTP 413 above it) |
| `MaxPageSize` | 100 | 1 to 1000 | `pageSize` of `GET /jobs`; also its default when lower than 20 |

The first two become `JobLimits`, which the domain applies; `MaxPageSize` becomes `JobListLimits` (Application); the body limit is an HTTP concern and stays in the Api (`RequestBodyLimit` endpoint metadata, since `[RequestSizeLimit]` takes only constants).

### Execution configuration
Read from `Runner:Execution` (`appsettings.json` in the Api, any configuration source can override; the section lists the defaults and a test keeps the file equal to the class). Out-of-range values stop the service at startup.

| Key | Default | Allowed | Applies to |
|---|---|---|---|
| `MaxOutputBytes` | 1048576 | 1 to 1048576 | the output of a task; a larger one fails the task with `OutputTooLarge` |
| `MaxRetries` | 2 | 0 to 10 | retries of one call after the first attempt (0 = no retry) |
| `RetryDelaySeconds` | 1 | 1 to 600 | the delay before the first retry; it doubles for each next one, with jitter |
| `AttemptTimeoutSeconds` | 30 | 1 to 600 | one attempt of a call; a provider that takes longer is treated like one that is not reachable (transient) |

- **One call** (an action or a status call) may take at most `AttemptTimeout × (MaxRetries + 1) + RetryDelay × (2^MaxRetries − 1) × 2`: every attempt at its timeout, plus twice the backoff (the second time is the room for jitter). That is 96 seconds with the defaults. This total also ends a wait that a very long `Retry-After` of the provider would make: the call then fails as transient.
- **A response larger than 1 MiB** is read no further and counts as a transient failure of the call (so it is retried, then fails or is polled again like any unreachable provider). The limit is fixed, not configured.
- **Logging:** the client factory's own log lines are switched off (`RemoveAllLoggers`), because they hold the method and the URL of every request, and URLs and headers can hold secrets. The task client logs what is safe: the kind of call, the status code and the type of the exception, never a URL, header, body or the text of an exception. A test checks that no URL reaches the logs.
- The polling interval and the task timeout are not here: they belong to the task type ([Task types](#task-types-configuration)).

```mermaid
flowchart LR
    C["Runner:Execution<br/>(configuration)"] -->|"bound and checked at startup"| O["RunnerExecutionOptions<br/>(Api)"]
    O -->|"MaxOutputBytes"| X["TaskExecutor<br/>(Application)"]
    O -->|"MaxRetries, RetryDelay,<br/>AttemptTimeout"| H["HttpTaskClient pipeline<br/>(Infrastructure)"]
    H -->|"total timeout, retries,<br/>attempt timeout"| P["Provider task API"]
```

## Data
- PostgreSQL, database `runner` (one database per service), connection string name `runner`.
- Tables: `jobs` (name, description, status, soft-delete time) and `job_tasks` (job, `Position`, task type, `Parameters` and `Output` as `jsonb`, timeout, status, `Run`, `ExecutionId`, error code and message). Statuses are stored as text. Both tables have `CreatedAt` / `UpdatedAt` (UTC `timestamptz`, filled from `TimeProvider`) and the `xmin` concurrency token. `(JobId, Position)` is unique.
- Access goes through `IJobRepository` (Application, `Repository/` folder): `Add`, `GetAsync` (the job with its tasks ordered by `Position`, ordered explicitly in the query), `Remove` (the job and its tasks, by the cascade) and `SaveChangesAsync`, which returns the conflict error `job.concurrency_conflict` (HTTP 409) when someone else changed the job after it was loaded. The change tracker is the unit of work: one scope, one `SaveChangesAsync`.
- Reads go through `IJobReadStore` (Application, `ReadStore/` folder), not through the repository: it returns read models (`JobDetails`, `JobSummary`, `PagedResult<T>`) built from explicit column selections without change tracking, so no entity and no ORM type crosses the boundary (ADR 0003). The Infrastructure implementation is `JobReadStore`.
- Schema changes: add an EF Core migration in `Infrastructure/Persistence/Migrations` and keep the model and migrations in step (a test fails otherwise). Migrations run in `LeiMa.Runner.Migrator` (ADR 0005), never in the Api. The AppHost starts the migrator first and the Api waits for it to finish. Concurrent migrators are serialised by a PostgreSQL advisory lock held for the whole run (ADR 0006), so the migrator needs a direct connection to PostgreSQL (port 5432 on Azure Database for PostgreSQL Flexible Server), not a connection pooler in transaction mode such as the built-in PgBouncer on port 6432.
- `job_leases` (job, `Owner`, `ExpiresAt`), one row per job at most, deleted with its job; it is apart from `jobs` so that renewing a lease leaves the job's `xmin` alone ([ADR 0007](../../docs/adr/0007-runner-job-lease-and-attempts.md)). A claim writes it; renewing it and claiming expired ones follow (#51).

## Dependencies
```mermaid
flowchart LR
    Host["aspire/LeiMa.AppHost<br/>local development"] -. starts .-> Migrator["LeiMa.Runner.Migrator"]
    Host -. starts after the migrator .-> Runner["LeiMa.Runner.Api"]
    Host -. starts .-> PG[("PostgreSQL<br/>database runner")]
    Migrator -->|"applies migrations"| PG
    Runner --> PG
    Runner -->|"tokens (planned)"| Identity["LeiMa.Identity.Api<br/>(not built yet)"]
    Runner -->|"task action and status calls"| Providers["Provider task APIs"]
```
- `LeiMa.Common.AspNetCore` (logging, telemetry, ProblemDetails, correlation ids, health), `LeiMa.Common.EntityFrameworkCore` (UTC conventions, `xmin`, audit timestamps) and, in the integration tests, `LeiMa.Common.Testing`, all from GitHub Packages through `services/nuget.config`.

## Project layout
```
LeiMa.Runner.slnx
src/LeiMa.Runner.Domain          Job, JobTask, JobLimits, the placeholder parser and resolver and their rules (validated in Job.Create; Job.Delete for the soft delete), no dependencies
src/LeiMa.Runner.Application     use cases (Jobs/CreateJob, GetJob, ListJobs, DeleteJob with their commands and read models), the task types (TaskTypes/: ITaskProvider, TaskTypeDefinition, TaskTypeCatalog) and ports (Repository/IJobRepository, ReadStore/IJobReadStore, TaskTypes/ITaskProvider), the task execution (TaskExecution/: TaskExecutor, TaskExecutionOptions and the ports ITaskClient and ITokenProvider), the job execution (JobExecution/: JobRunner; Queue/: the port IJobQueue), depends on Domain
src/LeiMa.Runner.Infrastructure  Persistence/ (DbContext, mapping, repository, read store, Migrations/), Http/ (HttpTaskClient, its retry pipeline and response parsing), Tokens/ (NoTokenProvider), Queue/ (JobQueueService, the background service, and JobQueueOptions); depends on Application
src/LeiMa.Runner.Api             endpoints (JobEndpoints), options (RunnerLimitsOptions, TaskTypesOptions, RunnerExecutionOptions, RunnerJobOptions) and composition root; depends on Application and Infrastructure
src/LeiMa.Runner.Migrator        console app that applies the migrations; composition root, depends on Application and Infrastructure
tests/LeiMa.Runner.UnitTests         domain rules, no database
tests/LeiMa.Runner.IntegrationTests  repository, migrations and the HTTP endpoints against a real PostgreSQL container (needs Docker)
tests/LeiMa.Runner.ArchitectureTests layer dependencies
```

## Run / test
```bash
# Everything locally (PostgreSQL, the Runner and the Aspire dashboard at http://localhost:15888); needs Docker
dotnet run --project aspire/LeiMa.AppHost

# Only the Api, without PostgreSQL (health endpoints; the job endpoints need the database).
# Set Runner__RunJobs=false, or a failed claim is logged at every poll
dotnet run --project services/LeiMa.Runner/src/LeiMa.Runner.Api

dotnet test services/LeiMa.Runner/LeiMa.Runner.slnx

# Add a migration (the tool version is pinned in dotnet-tools.json; run `dotnet tool restore` once).
# The connection string only has to exist, nothing connects to it (see the FAQ)
ConnectionStrings__runner="Host=localhost;Database=design_time_only" dotnet ef migrations add <Name> --project services/LeiMa.Runner/src/LeiMa.Runner.Infrastructure --startup-project services/LeiMa.Runner/src/LeiMa.Runner.Migrator --output-dir Persistence/Migrations
```
The integration tests start a PostgreSQL container: locally they are skipped when Docker is not running, on CI they fail without it.
Restoring needs `LEIMA_NUGET_OWNER` and `LEIMA_NUGET_TOKEN` (see [LeiMa.Common](../../libs/dotnet/LeiMa.Common/CLAUDE.md)). Problems with Docker, tokens or the AppHost are in the [FAQ](../../docs/FAQ.md).

## Conventions / gotchas
- Every code element, public or not, needs an XML documentation comment (`GenerateDocumentationFile` plus StyleCop rule SA1600 only, in `src`); the build fails without it.
- References point inward only. Domain and Application must not use an ORM, ASP.NET Core or a cloud SDK; the architecture tests enforce this. Persistence and cloud access go behind ports in Application (ADR 0003).
- Keep it light: no mediator library, no generic repositories, no separate persistence model (ADR 0003). The Api binds straight to the Application command records and returns `JobDetails`, so there are no copy records in the Api.
- Integration tests have two hosts: `RunnerPersistenceHost` (the Runner's services on a test database, no HTTP; repository and migration tests) and `RunnerApiHost` (the whole Api in memory with an `HttpClient`; endpoint tests). Both use the shared PostgreSQL fixture and a fake clock. `RunnerApiHost.CreateAsync` configures placeholder task types for the ones the tests use (`a`, `b`, `c`, `t`, `x`, `y` and `provider.*`); `CreateWithoutTaskTypesAsync` starts the Api with none. `CreateWithProviderAsync` starts it with the task client talking to `FakeProvider`, a small provider that follows the task API contract, and `ExecuteTaskAsync` runs the `TaskExecutor` on one task while it advances the fake clock, so polling waits and retries take no real time (`TaskExecutionTests`); a task execution test that does not advance the clock never finishes. `RunnerApiHost` leaves the background service off (`Runner:RunJobs` is `false`), so it does not take the jobs a test runs itself; `QueuedJobTests` turns it on and waits with `WaitForJobAsync`, which advances the clock.
- Never log or echo request data (names, descriptions, parameters); log ids, counts and error codes (see `CreateJob`).
- A task start must be idempotent: the key sent to providers is `<taskId>:<run>` (ADR 0004; the [task API contract](#task-api-contract-for-providers) has the headers).
- Stop never interrupts a running task; cancel only applies to jobs that are not running (ADR 0004).
