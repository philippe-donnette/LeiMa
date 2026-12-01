# 0006. Serialise Runner migrations with a PostgreSQL advisory lock

- Status: accepted
- Date: 2026-12-01
- Deciders: project maintainers
- Related: issues #33, #115, #116, [0005](0005-runner-migrator-project.md)

## Context and problem statement
[ADR 0005](0005-runner-migrator-project.md) chose a separate migrator and said concurrent starts are protected, because EF Core 9 and later take a database-wide lock for the whole run. It also said we had not verified the Npgsql implementation. Adding the second migration (#108) showed the claim does not hold: with two migrations pending and three migrators started together, one failed with `relation "IX_jobs_CreatedAt_Id" already exists`. A SQL trace explains it. The second migrator reads the applied migrations after the first has finished migration 1, plans migration 2, waits for EF's lock, and runs migration 2 after the first has already applied it. The lock is taken per migration, after the pending list was read. The loser rolls back, so no data is damaged, but it fails and exits with an error. A test with a single migration cannot show this, which is why the earlier check passed.

## Decision drivers
- Concurrent migrators must all succeed: one applies the migrations, the others find nothing to do
- No dependency on how many migrations are pending
- A crashed migrator must never leave the database locked
- Keep ADR 0005's rule of no explicit transaction (EF Core manages its own)
- Small, testable code on PostgreSQL, with no extra tooling or schema objects

## Considered options
1. Keep EF Core's lock only and run exactly one migrator by design
2. Tolerate the race: when a run fails, check the pending list again and succeed if nothing is pending
3. A PostgreSQL session-level advisory lock held for the whole run
4. A lock row or table in the schema

## Decision outcome
Chosen option: **3, a session-level advisory lock held for the whole run**, because it removes the race at its cause (the pending list is read inside the lock), is released by the database if the process dies, needs no schema object and no transaction, and is a few lines in the one place that already knows PostgreSQL.

- **Where**: `RunnerDatabase.MigrateAsync` in Infrastructure, which the migrator and the integration tests both call. Infrastructure may use PostgreSQL types (ADR 0003).
- **How**: open a dedicated connection from the context's connection string, run `SELECT pg_advisory_lock(key)` (it blocks until the lock is free), then read the pending migrations and apply them with `MigrateAsync`, and in a `finally` run `pg_advisory_unlock(key)`. The key is a fixed constant that nothing else uses.
- **Order matters**: the pending list is read only after the lock is held. A run that waited therefore sees what the first run applied and has nothing left to do.
- **Not a transaction**: it is a session lock on its own connection, so ADR 0005's "no explicit transaction" still holds. EF Core's own lock still applies inside and is harmless.
- **Crash safety**: a session-level advisory lock is released when its connection ends, so a killed migrator does not block the next one.
- **Tests**: with two or more migrations, three concurrent runs all succeed and each migration is recorded once; a run waits while another session holds the lock and continues when it is released.

```mermaid
sequenceDiagram
    participant A as Migrator A
    participant B as Migrator B
    participant DB as PostgreSQL
    A->>DB: pg_advisory_lock(key)
    B->>DB: pg_advisory_lock(key)
    Note over B,DB: B waits
    A->>DB: read pending, apply migrations 1 and 2
    A->>DB: pg_advisory_unlock(key)
    DB-->>B: lock granted
    B->>DB: read pending: none
    B->>DB: pg_advisory_unlock(key)
```

### Consequences
- Good: concurrent migrators all succeed, whatever the number of pending migrations; this is verified by a test that fails without the lock.
- Good: no schema object, no transaction, released automatically if the process dies.
- Bad: the migration code now depends on PostgreSQL features. It already depends on PostgreSQL through the provider, and the code is in Infrastructure.
- Bad: a waiting migrator blocks until the holder finishes. A stuck migration blocks the others; the cancellation token still cancels the wait.
- Bad: session-level advisory locks do not work through a connection pooler in transaction mode (for example PgBouncer), because the server connection that holds the lock can change between transactions. The migrator must connect to the database directly. On Azure Database for PostgreSQL Flexible Server that means the direct port 5432, never the built-in PgBouncer on port 6432, whose default pool mode is transaction. If the Api later connects through the pooler, the migrator gets its own connection string (ADR 0005 already allows separate credentials).
- Follow-ups: implement it and correct the FAQ entry (#115); ADR 0005 keeps its text, and its status points here for the concurrency claim.

## Pros and cons of the options
### 1. Keep EF Core's lock only and run one migrator by design
- Good: no code.
- Bad: fails the moment two instances start together with several migrations pending; relies on deployment discipline.

### 2. Tolerate the race
- Good: small code, no lock.
- Bad: hides real failures (a migration that fails for another reason looks like a race until the second check); the loser still did wasted work and logs errors.

### 3. A PostgreSQL session-level advisory lock (chosen)
- Good: removes the race at its cause; crash safe; no schema change.
- Bad: PostgreSQL specific; does not survive a transaction-mode pooler.

### 4. A lock row or table in the schema
- Good: works without advisory locks.
- Bad: needs a schema object created before migrations can run, which has the same bootstrapping race, and a stale row after a crash needs cleaning up.
