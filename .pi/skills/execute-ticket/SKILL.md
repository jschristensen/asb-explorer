---
name: execute-ticket
description: Implement or resume an approved ticket, coordinate worker subagents, and verify tasks before closing them. Use when asked to execute ticket-backed work or assigned a claimed task.
---

# Execute a ticket

Saving or displaying a ticket is not a request to execute it. Start on an explicit implementation request. Use the repository’s development conventions for edits, tests, and branches. Use the project’s task store for state transitions (here: [project-memory](../project-memory/SKILL.md)); the widget is only a view.

## Coordinator

1. **Establish scope.** Read the ticket outcome, plan, and current tasks. If resuming, check existing claims and handoffs before assigning anything. `open` means unclaimed, not ready: check the prerequisites in the plan. If a necessary change would alter the approved scope or acceptance criteria, pause for a decision.
2. **Claim before dispatch.** Choose a distinct worker ID per assignment and atomically claim the ready task. Dispatch only if the claim succeeds. Give the worker its ID, ticket and task IDs, action, `done_when`, relevant plan context, intended checkout, and edit scope. Parallelize only independent tasks with nonconflicting edits. For one small task, you can claim it yourself and apply the same verification rules without spawning a worker.
3. **Verify before closing.** Inspect the returned change in the intended checkout and check the reported evidence against `done_when`. A worker commit on a different branch is not evidence that the change landed. Once verified, mark the task `done` **only if still claimed by that worker**. If the update changes no row, reread the task rather than overwriting another assignment.
4. **Recover unfinished work.** If dispatch fails or work is blocked, record the blocker, partial changes and their location in the handoff. Release the claim only after confirming the worker is no longer working on it; use the same ownership check as for completion. Never infer that a worker stopped merely because it has not reported back.
5. **Verify the outcome.** For a whole-ticket request, run the plan’s end-to-end check on the combined changes. Report the result and any remaining blockers; a full task count is not an integration test. For a single-task request, stop after verifying that task and report what remains.

## Assigned worker

Read your assignment and confirm the claim is yours. Implement only its action using the repo’s required test workflow. If a prerequisite is missing or scope must change, stop and tell the coordinator. Return the task ID, changed files, branch/commit or checkout location, and the check you ran with its result. Leave the claim intact: the coordinator verifies and closes it.
