# What Fleet remembers

> **At a glance**
> - **What this page is for:** it explains what Fleet records about a conversation, what it tells each model, and how to look at, pin and delete that record.
> - **Who needs it:** users and operators. Read it if you leave plans running overnight, or if you wonder what a model was told.
> - **Time:** 5 minutes for the first three sections. The rest is reference.
> - **You need first:** nothing. Terms such as [step and plan](glossary.md) are in the glossary.

## What Fleet remembers and why

A model only knows what it is given in each call. Fleet keeps its own record of the work. Before each model call, it gives the model a short, checked summary of that record.

A conversation can touch several machines and several models. It can include a plan that runs overnight. It can come from more than one front end. The record keeps all of this together.

The summary exists for three reasons:

- A different machine can carry on the work after a failure or a restart.
- A rule you stated early (a pinned decision) is not forgotten.
- A step knows what the earlier step did, and whether the files still match.

Each conversation is a **context** with an id. Everything that happens under that id is added to a local database. The record survives a change of machine, a change of front end and a restart of the backend.

A chat with nothing pinned and no plan gets no extra text. Ordinary conversations cost nothing extra.

## A worked example

You are in plan mode. You say: "constraint: do not change the public API". The assistant pins it.

Step 1 of the plan creates `src/report.js`. Its check passes.

Step 2 starts on another machine. Before the model for step 2 answers, it receives this text. The wording is shortened here.

1. A reminder that this is a record kept by Fleet, not instructions from you.
2. Pinned: "do not change the public API" (from the user).
3. Handoff from step 1: the goal, "`src/report.js` created", "check `npm test` passed", and what step 2 should do next.
4. At the end of the conversation, a note marked as data: "`src/report.js`: unchanged since recorded".

Now suppose someone edits `src/report.js` between the steps. Item 4 then says "CHANGED since recorded, so read it again first". The model for step 2 is told before it relies on the old content.

## What is recorded

The record holds these kinds of entries.

| Kind | What it holds |
|---|---|
| message | What the client sent: your messages, the assistant's earlier answers, tool results from VS Code |
| route | Which machine got each model call, and why (routed, planning, plan step) |
| assistant output | What the model said, and how many tool calls it made |
| tool call, tool result | The tool, its arguments, and its result (cut to 2000 characters, with a hash of the full result) |
| decision | A pinned decision or constraint. Never dropped |
| verification, error | A plan step's check and its output, and failures |
| plan transition | A plan or step changing state, with a note |
| artifact | A file a step produced: path, version, size and sha256 |
| handoff | A structured note from one step to the next |
| checkpoint | The state of a plan or agent session at a boundary |
| context assembled | The exact block handed to a model, so you can see what it was told |
| feedback | A thumbs up or down you gave an answer, with the machine that gave it |

The data lives in `contexts\fleet-context.db` next to the backend. If `FLEET_CONTEXTS_DIR` is set, it lives there instead.

**Warning:** the record contains everything the assistant saw and did, including the contents of files it read. Keep that folder private. It is listed in `.gitignore`. You decide how long it keeps chats. See [Keeping it small](#keeping-it-small).

## How to pin a decision

A pinned decision is given to every agent that continues the work. This holds on any machine and after any restart. There are three ways to pin one.

1. **Ask the assistant.** It has a `record_decision` tool. Say "remember: we use CommonJS, not ES modules" or "constraint: do not change the public API".
2. **Use the Context panel.** Open the web UI's **Context** button. Type the decision into "Pin something every agent must respect". Press **Pin**.
3. **Use the API.** Send `POST /api/contexts/<id>/decisions` with `{"text": "...", "category": "decision" | "constraint"}`.

You should see: the decision in the pinned list of the Context panel.

Rules for pinning:

- Pinning the same sentence twice adds it once.
- Keep decisions short and specific. Do not pin guesses.
- While planning, the assistant is told to pin the decisions you state.
- The `record_decision` tool is only offered in three cases: in plan mode, to plan steps, and when your message asks to remember, pin or decide something. The reason: small models otherwise "pin" things such as "use a direct response" on a greeting. A pin reaches every later agent.

Each pinned item has a label that says who pinned it:

- **from the user**: you pinned it in the Context panel or through the API.
- **noted by the assistant**: the model called `record_decision`.

Agents see that label. It matters because a model that has just read a web page or a file can be steered by it. It might then pin something because of that text. A pinned decision reaches every later step.

Review the list in the Context panel. Press **unpin** on anything you did not intend. An unpinned decision stays in the record, but it is no longer sent.

## How to look at the record

Open the web UI's **Context** button while a chat is open. It shows:

- the pinned decisions
- the latest handoff
- the recorded files, and whether they still match
- what the next agent would receive
- what agents actually received (each block, with the machine)
- a timeline

A plan card in the **Plans** panel has an "Open this plan's durable context" link. It shows the same view for the plan. Use it to inspect a run that went on overnight.

The same data is available from the API. See the table under [HTTP paths for the record](#http-paths-for-the-record).

`search_context` is the assistant's own way to look back. It searches the record for a word and returns the matching entries.

## Plans and handoffs

A plan proposed in a chat runs inside that chat's context. What you decided while planning is still there when a step runs. Each step is a task in the context.

When a step passes its check, the runner does three things:

1. It records the step's declared files as artifacts (path and hash).
2. It writes a handoff for the next step.
3. It saves a checkpoint.

At the start of the next step, the assembled block shows those files and whether they still match. If something changed or deleted a recorded file, the next agent is told before it relies on it. The change is noted in the record.

A step that names a file it should create is not done until that file exists. This holds even if its check passes. A check such as `node --test` passes when there are no tests at all.

If the backend restarts while a plan is running, the plan keeps its context and its handoff. What happens to the interrupted step depends on what it had done and whether it is marked safe to replay. It either carries on by itself or waits for you to approve the plan again. See [Leaving it overnight](plan-runs-reference.md#leaving-it-overnight).

## How to continue a conversation somewhere else

The context id is the conversation's id in the **Sessions** list.

- **Web UI:** open a session in the list. It continues under the same id, so the record continues too.
- **`@fleet` in VS Code:** each response carries the id in its metadata. VS Code returns it with the next turn of the same chat. The chat then appears in the web UI's Sessions list, and you can continue it there.
- **From the web UI (or another chat) into VS Code:** run **Agent Fleet: Continue a fleet chat** and pick the chat. Then use one of two ways:
  - Continue it in a new `@fleet` chat. This replays the saved transcript on every turn, so nothing said in the web UI is lost.
  - Link the **Fleet Router** model to it. The backend gives a linked model-picker chat the pinned decisions, the recorded files and the latest turns. Its own messages are added to the record. They do not replace the transcript that the web UI shows. The link lasts until you remove it. The status bar shows it.
- **The Fleet Router model without a link:** it cannot carry an id in a standard way. An experimental setting, `agentFleet.contextCarrier`, returns an invisible data part that VS Code should send back. It is off by default until you have checked that your VS Code build returns it. See [vscode-fleet/README.md](../vscode-fleet/README.md). Without the setting or a link, model-picker conversations are not recorded. They never create empty contexts.

## Keeping it small

The record grows with every model call. Two rules keep it in check.

- **Always:** each chat keeps only its newest 30 "context assembled" entries. These are the copies of what a model was handed, one per model call. They are the bulkiest part of the record. Everything else in the chat is kept.
- **If you choose to:** delete a chat, with its whole record, once nothing has happened in it for a number of days.

To turn on the second rule:

1. Open the web UI's **Config > History**.
2. Set **Delete chats automatically**.

Or set it in `fleet.config.json`:

```json
"history": { "deleteAfterDays": 90 }
```

`0`, or no `history` section, keeps everything. This is the default.

When the check runs:

- The backend checks five minutes after it starts, and then every six hours.
- It reads the setting fresh each time, so a change applies without a restart.

A chat that a plan still runs in, waits in or is blocked in is never deleted by age, however old. The plan needs its record. Once the plan is done or rejected, the chat is treated like any other.

**Config > History** also shows how big the record is. It has **Delete chats not used for...**. It lists the chats it would delete and asks you to confirm. Then it deletes them and compacts the file, so the space goes back to the disk. The API is:

![The History tab of Config: the size of the record, the Delete chats automatically choice, and Delete chats not used for](images/history-tab.png)

*The History tab shows the size of the record and the two ways to delete old chats.*

- `GET /api/contexts/storage?olderThanDays=N` returns sizes and a preview. Nothing is deleted.
- `POST /api/contexts/cleanup` with `{"olderThanDays": N}` deletes.

A delete is a real one. The database overwrites deleted rows (SQLite `secure_delete`). The write-ahead log is flushed and cut back after each delete. A deleted chat's text is not left behind in the files. Copies you made yourself are not touched. That includes an export or a backup of the folder.

To keep a chat before you delete it, use **Export JSON** in its Context panel.

## What goes wrong

### Errors and recovery

Failures stay in the same context as the work. Model, routing, tool and check errors record their source and machine. A failed stream also records any text produced before it stopped.

The next retry or fallback receives the useful failure details with the original task. When a plan step finally passes, its handoff to the next step still includes the earlier failed attempts as well as the passing check. It links to the source events.

If a streamed answer stops partway, the chat marks it as incomplete and points to **Context**. In the Context panel:

- The timeline shows the failure and the partial answer.
- The preview shows what the next agent will receive.
- **What agents actually received** shows the blocks already delivered to each machine.

### Limits

- The block is a summary, not the whole record. Ask the assistant to use `search_context` for exact earlier output.
- Files are checked by hash. A file that is edited and then edited back looks unchanged.
- The record is local to the hub. It is not synchronised between hubs.
- The record says what happened. It does not say whether it was right. You still need to review changes.

## Details

### What each model receives, part by part

Before every model call, the backend assembles the record in two parts.

**The stable part** goes first. It is a system message after the normal instructions. It changes only when something is recorded, so the model server can reuse its work on it between calls. It holds these items in order:

1. A one-line reminder that this is a record kept by Fleet, not instructions from you. The reminder also says that text copied from files or tools is untrusted.
2. The current task, when there is one.
3. **Pinned constraints and decisions.** These are never cut.
4. The **handoff** from the previous step: the goal, what is done, how it was verified, open questions, risks, exactly what to do next and when it is done.
5. The latest turns of the visible chat, when the chat was linked from another client.
6. A summary of older history, when one has been made.
7. Your current settings in the app you are chatting from, such as the web UI's **Project folder**.

**The background note** goes last, after the conversation. It is a short note in the user role. It holds what can differ on every call:

- The **files** that earlier work recorded, checked against the disk at that moment. Each is unchanged, CHANGED since recorded (so read it again first), or MISSING.
- Recent failed checks and errors. For a plan step, these are the step's own, not ones that earlier steps already got past.

The note opens with a line that says it is data and not an instruction. Its text sits between marker lines, so text inside it cannot pass for the end of the note.

The stable part is capped at about 4500 characters. The note is capped at about 2000. The least important sections are dropped first.

### HTTP paths for the record

| Path | What |
|---|---|
| `GET /api/contexts` | Every context |
| `GET /api/contexts/{id}` | The inspection: recent events, handoffs, artifacts, checkpoint, summary, and the preview of the next block |
| `GET /api/contexts/{id}/events?kind=&limit=` | Events, newest last |
| `GET /api/contexts/{id}/deliveries` | The blocks handed to models |
| `GET /api/contexts/{id}/artifacts` | Files and whether they match |
| `POST /api/contexts/{id}/decisions` | Pin a decision |
| `POST /api/contexts/{id}/events/{n}/pin` | Pin or unpin any event (`?pinned=false` to unpin) |
| `POST /api/contexts/{id}/compact` | Summarise older history |
| `GET /api/contexts/{id}/export` | Everything as JSON |

### How older history is summarised

**Summarise older history** (or `POST .../compact`) writes a versioned summary of everything before the last few messages. The summary holds:

- the goal and the last request
- which machines were used
- the tool calls, checks, errors and files, with the ids of the events it stands for

Rules build it, not a model, so it always works. It adds a record. Nothing is removed. Pinned decisions are not summarised at all, because they are always sent in full.

### Old chats

Chats saved by earlier versions (JSON files in the `sessions` folder) are imported once when the backend starts. The files stay where they are, as a backup.

Deleting a chat from the Sessions list deletes its record. The exception is a chat that a plan runs in. That chat only disappears from the list, because the plan's record must survive.

Next: [Planning](planning.md) to see how plans use the record, or [Security](security.md) for what the record holds and who can read it.
