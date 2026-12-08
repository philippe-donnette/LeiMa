---
name: git-commits
description: Commit message, branch, and PR conventions for LeiMa. Use when creating commits, naming branches, or writing pull request descriptions.
---

# Git commits

## When to use
Whenever committing, branching, or opening a PR (only when the user asks).

## Conventions
- Commit format: `type: <ID> - <summary>`, e.g. `feat: 12345 - add retry policy to task orchestrator`.
  - Types: feat, fix, refactor, test, docs, chore, build, ci, perf.
  - `<ID>` is the GitHub issue number of the story, task, feature or bug the change belongs to (see `github-workflow`). It is required.
  - Summary in imperative mood, ≤ 72 chars total subject, no trailing period. Body (optional) explains why and may mention the service.
  - If the ID is unknown, ask the user instead of guessing. Repo chores with no work item: `chore: 0 - <summary>`.
- Breaking changes: `type!: <ID> - <summary>` and a `BREAKING CHANGE:` footer.
- Branches: `<type>/<ID>-<short-kebab-description>`, e.g. `feat/12345-provider-credentials`.
- Small, atomic commits; one logical change each (see "Work in small pieces" below). Don't mix formatting with behavior.
- No AI attribution: never add `Co-Authored-By`, Claude/Anthropic emails, or "Generated with Claude Code" lines to commit messages, PR descriptions or pushes. The author is the configured git user only.
- Include the CLAUDE.md/doc update in the same commit as the change that requires it.

## Work in small pieces (a habit before any work)
Review is the bottleneck, so every issue is built and shown in tiny pieces:
1. **Before writing code**, tell the user the split: a numbered list of pieces, each with its files and what to review. A piece is one concept (a port, one value type with its tests, one endpoint), a few files and quick to review at a glance (roughly under 100 lines of non-test code).
2. **Write only the first piece**, run its tests (it must build and pass alone), and present it with a suggested commit message. Do not write the next piece before the user has said to commit this one.
3. **Commit locally on "commit"**, stage only that piece's files, then propose the next piece.
4. Never write a whole issue in one go and split it afterwards. If a piece turns out bigger than planned, stop and split it.

## PR description template
```
Title: type: <ID> - summary
## Work items
Closes #<ID>   (or Refs #<ID> when the PR doesn't finish the item)
## What
## Why
## How to test
## Notes (migrations, config, breaking changes)
```

## Checklist
- [ ] Tests and build pass
- [ ] No secrets or generated files staged
- [ ] Message follows format and includes the work item ID

## Don'ts
- No force-push to shared branches, no `--no-verify`.
- No commits unless the user asked for them, and not before the user has reviewed the changes: leave them uncommitted, show what changed, and commit only after approval. The same goes for pushes and PRs.
- No co-author trailers or AI-generated footers, ever.
