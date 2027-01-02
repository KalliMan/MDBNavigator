# How this project was built

I started MDB Navigator in February 2025 and built its first versions myself. Since late October 2026 I have built it together with AI: [Claude Code](https://claude.com/claude-code), with two of Anthropic's models in different roles. This page describes how that works, what I decide, and how the result is checked. Many of the commits since then name Claude as co-author.

## Who does what

| Step | Who |
|---|---|
| What to build next, and the choices that matter (security, cost, what the demo may do) | me |
| A written plan for each step: options, a recommendation, every design decision | Claude Opus, the stronger model |
| Building the step from the plan | Claude Sonnet, the cheaper model, usually in a fresh session |
| Checking the result: builds, tests, a real browser | Opus, then me |
| Reviewing, and deciding what is merged and published | me: the AI commits only on feature branches, merges only when I say so, and never pushes |

Planning with the stronger model and building with the cheaper one keeps the cost down without lowering quality: the plan makes every decision, so the builder only has to follow it. When a plan is missing something or would force a decision, the builder stops and asks instead of improvising.

## The plans

Every bigger step has a plan in [`docs/plans`](plans), named after its roadmap step. Each one has the same eight sections: goal, decisions, files, patterns to copy, contracts (signatures, routes, status codes, settings), edge cases and don'ts, small steps that each end in a buildable state, and verification with the exact commands and the output that proves it works.

The **Decisions** section separates what I decided from the choices the AI made on its own, which are listed for me to confirm. When building changed something, the plan gets a "Changed while building" section, so the plan stays a true record. Two examples: [2.1 EXPLAIN plan viewer](plans/2.1-explain-plan-viewer.md), and [0.5b1 Guest access](plans/0.5b1-guest-access.md) for the public demo.

UI work starts with [mock-ups on a design canvas](mockups), agreed with me before any code is written.

## The rules the AI works by

[`CLAUDE.md`](../CLAUDE.md), which Claude Code reads at the start of every session, sets the ground rules. Among them:

- Every feature gets its own branch. Commit only there, and never push. Bigger changes, and anything about how the app is deployed, are discussed first: options, a recommendation, a short plan.
- Explain the *why* of non-obvious changes, in code comments and in the summary.
- Keep the README, the API and security docs in step with every behaviour change, in the same change.
- My own PostgreSQL is read-only for checks. Tests use their own throwaway databases.
- The backend's module boundaries: what may reference what. Architecture tests enforce them, so a wrong reference fails the build.
- Permissive licences only, no secrets in configuration files, no personal data in logs.

## How the work is checked

AI-written code is only as good as its checks, so every step has to pass all of these before I commit it:

- **Backend tests:** the PostgreSQL provider's tests, API smoke tests that start their own PostgreSQL container, and architecture tests.
- **UI:** type check, lint with zero warnings, unit tests and the production build.
- **CI** on GitHub runs all of it on every push, and builds and starts the Docker images.
- **An accessibility scan** (axe-core plus keyboard checks, in [`tools/a11y-scan`](../tools/a11y-scan)) must report no violations.
- **A real browser:** scripted checks in Edge, run against the same setup I use day to day, because a test run that differs from it can hide bugs.

The checks catch real problems. While building the public demo, testing showed that a read-only database role could still change its own password, and that the web server's logs kept visitors' IP addresses. Both were found by these checks and fixed.

## Working in parallel

For independent features, several agents work at the same time, each on its own branch in its own git worktree, each from its own plan. I review each branch, and it is merged on its own when I say so: query history, saved queries, autocomplete, the messages panel, auto-reconnect, the ER diagram and the server activity view were built this way.

## What stays with me

- The product: what MDB Navigator is for, and what it leaves out.
- Security trade-offs. For example, guests of the public demo don't connect to their own databases (that would make the server an open relay) but to a locked, read-only sample database.
- Running the public demo: the server, DNS and email. Its secrets are generated on the server and never shown to the AI.
- The final review of every change, and every commit.
