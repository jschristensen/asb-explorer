---
name: pair-plan
description: Plan a change interactively before implementation. Use when the user wants to shape a plan together, or revise an existing ticket and its tasks.
---

# Pair-plan

Keep the draft in the conversation. Planning does not authorize implementation.

1. **Sketch early.** Use [project-memory](../project-memory/SKILL.md) to recall related decisions and check for a ticket with the same outcome. Scan the relevant code for existing behavior to reuse. Show the intended outcome, your recommended approach, and the most consequential open decision. Distinguish findings from proposals.
2. **Refine together.** Investigate questions the code can answer. For a decision only the user can make, explain the tradeoff, recommend an option, and ask one question. Show what changed after each answer. Move to review as soon as the remaining decisions would not change the handoff.
3. **Review the exact handoff.** Show the complete `outcome` (what success looks like), `plan` (chosen approach and why, relevant files/reuse, scope limits, prerequisites and end-to-end verification), and each task’s `title`, `action` and observable `done_when`. Size each task for one worker. Name prerequisite tasks by action in the plan so ordering is clear before IDs exist. For revisions, identify the existing ticket and show which task IDs change or remain untouched; flag claimed or completed work. Ask: **“Save this ticket and its tasks?”** Agreement on a design choice is not approval of the handoff. After edits, show the revised handoff for approval.
4. **Save once approved.** Use project-memory’s SQLite write command in a single connection. `BEGIN IMMEDIATE`, insert the ticket with both `outcome` and `plan`, and capture its ID before inserting any tasks (e.g. `CREATE TEMP TABLE parent AS SELECT last_insert_rowid() AS id;`). Insert every approved task with that parent ID, title, action and completion criterion; leave new tasks open and unclaimed. For an approved revision, update the existing ticket in place and apply only the agreed task changes. Recheck affected rows against the reviewed state before writing; roll back and return to review if another worker changed them. Commit the whole handoff or none of it.
5. **Stop at the handoff.** Report the ticket and task IDs only after commit succeeds. On failure report the error; don't claim success or retry blindly. Saving is not authorization to dispatch workers or start implementation.
