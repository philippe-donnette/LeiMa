# 0007. Keep the job lease in its own table and stop jobs after too many attempts

- Status: proposed
- Date: 2026-12-30
- Deciders: project maintainers
- Related: issues #51, #202; amends [0004](0004-runner-execution-model.md)

## Context and problem statement
[ADR 0004](0004-runner-execution-model.md) lets an interrupted job be claimed again when its lease expires, and puts the lease on the job row. The row's `xmin` concurrency token changes with every update, so each heartbeat would make the worker's own final save of the job fail. ADR 0004 also sets no limit on claims: a job that crashes its worker every time would be run forever.

## Decision drivers
- A heartbeat must not conflict with the worker's own writes
- A job that never makes progress must end up where someone can see it
- Normal shutdowns and long jobs must not be counted as failures
- Simple rules, no new infrastructure

## Considered options
### Where the lease is stored
1. On the job row, as in ADR 0004
2. In a `job_leases` table, one row per job

### Jobs that keep being interrupted
3. No limit
4. A count of claims without progress, with a limit

## Decision outcome
Chosen options: **2 and 4**. The rest of ADR 0004 stays as it is.

### Lease table
`job_leases` holds, per job: the job id, the owner, the expiry and the attempts count. Its row is deleted with the job. Lease and attempts change only there, so the job's `xmin` still changes only when the job itself does.

```mermaid
flowchart LR
    H["Claim, heartbeat,<br/>shutdown"] -->|"update"| L[("job_leases<br/>owner, expiry, attempts")]
    R["Job runner"] -->|"status"| J[("jobs")]
    L -->|"one row per job"| J
```

- **Claim:** takes the oldest job that is `Queued`, or `Running` with an expired or missing lease, and writes the lease in the same transaction.
- **Heartbeat:** every third of `Runner:LeaseSeconds` (default 60) the owner moves the expiry. If no row of its own is updated, the lease is lost and the worker stops at once, writing nothing more. If the database cannot be reached, it keeps trying and stops when the lease has expired.
- **Shutdown:** the worker expires its leases, so the jobs can be claimed at once.

### Attempts
- Each claim adds one, saved before any work, so a crash counts.
- A task that succeeds resets the count to zero. A normal shutdown gives the attempt back.
- A claim that finds the count already at `Runner:MaxAttempts` (default 3) does not run the job: it sets it to `Stopped`, with the new job column `StopReason` set to `AttemptsExceeded`. A task that was running stays `Running`.
- The status records the decision, so raising the limit does not revive a stopped job. Restarting it (#52) resets the count.

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Running: claimed
    Running --> Running: lease expired, claimed again
    Running --> Stopped: no attempts left
    Running --> Succeeded
    Running --> Failed
```

### Consequences
- Good: heartbeats and the job's concurrency check do not interfere.
- Good: a job that keeps crashing its worker is stopped after a few tries and is visible with `GET /jobs?status=Stopped`.
- Bad: claiming joins and writes two tables.
- Bad: a job can be stopped for reasons outside itself, for example repeated crashes of the host, and must then be restarted by hand.
- Follow-ups: the lease, claim, heartbeat, shutdown and attempts tasks of #51; showing the reason and restarting stopped jobs in #52.

## Pros and cons of the options
### 1. Lease on the job row
- Good: one table, claimed in one statement.
- Bad: every heartbeat changes `xmin`; the job would need another concurrency token or a reload before each save.

### 2. Lease table (chosen)
- Good: the job row and its token are left alone.
- Bad: one more table and migration.

### 3. No limit
- Good: nothing to add.
- Bad: a job that always crashes its worker repeats forever and can take the other jobs of the instance down with it.

### 4. Limit on claims without progress (chosen)
- Good: catches the loop early, without punishing long jobs.
- Bad: a count, a setting and a reason to maintain.
