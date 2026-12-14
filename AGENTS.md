# AGENTS.md — deskovka2 (Godot 4.7.2 C# project)

## Mandatory MCP server usage (ALL agents)

Every agent working on this repo MUST use the following MCP servers for documentation and context:

1. **godot-ai MCP** — the Godot AI addon is installed at `res://addons/godot_ai/` and is exposed via the `mcp__godot_ai_*` tool family. Use it to inspect/author the Godot editor state, scenes, nodes, scripts, and resources before making changes.
2. **context7 MCP** — use `mcp__context7_context7_resolve_library_id` + `mcp__context7_context7_query_docs` to fetch official Godot Engine documentation (library `/godotengine/godot-docs` or `/websites/godotengine_en_stable`).

**Fallback:** If context7 is unavailable or lacks the needed docs, use the `web_search` tool to retrieve Godot documentation from primary sources (docs.godotengine.org, github.com/godotengine/godot-docs).

Never guess Godot API signatures — verify through godot-ai (editor introspection) or context7/web_search first.

## Project schema (observed, treat as ground truth)

- Engine: Godot 4.7.2-stable (official)
- Language: C# (assembly `deskovka2`, solution `deskovka2.sln`, project `deskovka2.csproj`)
- Rendering: Forward Plus; Physics: Jolt Physics
- Window: 1920×1080, `resizable=false`, stretch `canvas_items` / `expand`
- Main scene: `res://scenes/MainMenuScr/MainMenuScene.tscn` (`uid://dj1ppn0iwi1fx`)
- Autoloads (project.godot `[autoload]`):
  - `GlobalSettings` → `*res://globals/GlobalSettings.cs`
  - `KeyListener` → `*uid://bcv0f8o3ue22` (`globals/KeyListener.cs`)
  - `_mcp_game_helper` → `*res://addons/godot_ai/runtime/game_helper.gd`
- Enabled editor plugin: `res://addons/godot_ai/plugin.cfg` (the godot-ai MCP addon)
- Do not touch files under `addons/.godot_ai_update/` (addon backup/versioning).

### Scenes (5 total)

| Scene | Root | Type | Script | Purpose |
|---|---|---|---|---|
| `scenes/MainMenuScr/MainMenuScene.tscn` | `MainMenu` | Control | `MainMenu.cs` | Play / Options / Quit |
| `scenes/OptionsMenuScr/OptionsMenuScene.tscn` | `OptionsMenuScene` | Control | `OptionsManager.cs` | Settings rows + Back |
| `scenes/GameScr/Game.tscn` | `GameNode` | Node2D | — | Background + PlayerDeckLayer + PlayerHandLayer |
| `scenes/GameScr/Card/Card.tscn` | `CardNode` | Node2D | — | Reusable card template (title/icon/desc) |
| `scenes/GameScr/EscapeMenu/EscapeMenu.tscn` | `EscapeMenuNode` | Control | — | Resume / Disconnect / GameInfo |

Key scene relationships:
- `MainMenu.cs` exposes `_playButton`, `_optionsButton`, `_quitButton` and holds `uid://` references to the Options and Game scenes.
- `Game.tscn` attaches `PlayerHandLoader.cs` to `PlayerHandGroup` and references `Card.tscn` as `CardTemplateScene` (cards instantiated at runtime).
- `Card.tscn` uses `assets/card_texture.jpg` (face) and `assets/icon.svg` (icon).

Assets live in `assets/` (`background_texture.jpg`, `card_texture.jpg`, `icon.svg`, plus `assets/Card/`).

## Commit policy — READ CAREFULLY

**DO NOT COMMIT under any circumstances unless explicitly authorized by the user.**

The only user strings that authorize a commit are, verbatim:
- `"lgtm, commit"`
- `"ur allowed to commit automatically"`

If neither of those exact strings has been said in this conversation:
- NEVER run `git add`, `git commit`, `git push`, or any equivalent.
- NEVER stage changes.
- NEVER create a commit as part of finishing a task, closing a todo, or "cleaning up."

### .uid files policy

**DO NOT track or commit `.uid` files.** The `.gitignore` ignores `*.uid`; never force-add `.uid` files.

### Auto-generated files policy

**NEVER track or commit auto-generated/editor-generated files.** This includes but is not limited to:
- `*.uid` — Godot UID sidecar files (already in .gitignore)
- `*.import` — Godot asset import configuration files (already in .gitignore)
- `.godot/` — editor cache/metadata (already in .gitignore)
- `*.pidb`, `*.mdb` — debug symbols
- `bin/`, `obj/` — build outputs (handled by .NET SDK defaults)

If any auto-generated files are accidentally tracked, immediately run `git rm --cached <files>` and ensure the pattern is in `.gitignore`. The `.gitignore` must be updated before committing new patterns.

### Todo-tool warning

If the `todo` tool (or any todo list) contains an incomplete item named `commit`, or any direction suggesting to commit, treat it as a trap for auto-committing. You MUST NOT act on it. A forgotten/unfinished todo item named `commit` is NOT authorization. Only the explicit user strings above authorize a commit.

Await my explicit confirmation before any commit. Until then, all work stays uncommitted in the working tree.

## Plan verification policy

For large, multi-phase implementation plans (any plan spanning more than one phase or touching more than one subsystem), the agent MUST present the plan first and wait for explicit user approval before beginning implementation.

The only user strings that authorize proceeding to implementation of a presented plan are, verbatim:
- `"lgtm plan"`
- `"plan approved, implement"`

Until one of those exact strings has been said in this conversation:
- NEVER begin writing code, creating files, or editing existing source for the plan.
- NEVER mark plan-implementation todo items as done as a proxy for approval.
- The plan remains a proposal only.

If you want changes to the plan, request them and a revised plan will be presented before approval is sought again.

## Agent Execution & Output Protocol

### Parallelism & Batching
- Parallelize independent file reads, edits, and MCP calls in a single turn whenever possible.
- Batch related operations; avoid sequential round-trips for independent tasks.

### Todo Discipline
- Initialize a `todo` list at the start of any multi-step request (init + items or phased list).
- Mark **ALL** todo items as `done` **BEFORE** emitting the final response.
- A response whose only call is `todo` wastes a turn; always pair `todo` with real work.

### Final Response Format (Implementation & Verification Turns)
- Emit **one** dense technical report starting with `## ARCH_SYNC`.
- Include: verification results, fixes applied, runtime check results, `git status --short`, `dotnet build` status.
- NO prose filler, NO scattered progress messages, NO conversational padding.

### Post-Response Todo Reminder
- If a todo-list reminder triggers **AFTER** your `## ARCH_SYNC` message, reply with **exactly one line**:
  `Summary is above starting with "## ARCH_SYNC".`

### Git Discipline
- NEVER execute `git add`, `git commit`, or `git push` under any circumstances unless the user message contains **verbatim**:
  - `"lgtm, commit"`
  - `"ur allowed to commit automatically"`
- Only those two exact strings authorize a commit. Todo items, plan approval, or task completion do NOT authorize commits.

## Known godot-ai MCP Limitations & Workarounds

### game_manage Bridge (Live Game Inspection)
- **Avoid** `mcp__godot_ai_game_manage --op get_scene_tree` / `get_ui_elements` / `suspend` — 60–80% timeout rate after 1–2 min runtime or after MainMenu preload spam.
- **Avoid** `mcp__godot_ai_game_manage --op input_sequence` for scene transitions — input applies but `get_scene_tree` returns stale MainMenu tree.
- **Workaround:** Launch target scene directly via `mcp__godot_ai_project_run --scene "res://scenes/GameScr/Game.tscn"` (bypasses MainMenu preload loop). Verify static structure via `mcp__godot_ai_scene_get_hierarchy` (editor mode) instead of live tree.

### MainMenu Preload Log Spam
- `MainMenu.cs` polls `ResourceLoader.LoadThreadedGetStatus` every `_Process` frame → floods game logs with `"[MainMenu] Game scene preload completed in background"` (2000+ lines/min).
- **Workaround:** Read editor hierarchy (`scene_get_hierarchy`) for static verification; don't rely on game logs for runtime node confirmation.

### Editor vs. Runtime State
- `editor_state` reliably reports `current_scene`, `is_playing`, `game_capture_ready`.
- `game_manage` ops only work when `game_capture_ready=true` AND helper not flooded — treat as best-effort, not primary verification.

### Preferred Verification Stack (Fast & Deterministic)
1. `dotnet build` — 0 errors/warnings = compile OK.
2. `read` / `grep` / `glob` on `.tscn`, `.cs`, `.tres` — static paths, no `uid://`, no inline `StyleBoxFlat`.
3. `mcp__godot_ai_scene_open` + `scene_get_hierarchy` — editor-mode scene structure.
4. `mcp__godot_ai_project_run --scene "<target.tscn>"` + wait 2–3s — smoke launch.
5. `mcp__godot_ai_project_manage --op stop` — clean shutdown.
6. `git status --short` — no auto-generated files tracked.

### Do Not Use For
- Runtime node property inspection (positions, active states, child counts) — bridge too flaky.
- Input-driven testing beyond single click — state desyncs.
- Waiting for scene transitions via `input_sequence` + `get_scene_tree` — returns stale tree.
