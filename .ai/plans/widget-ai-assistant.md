---
status: in-progress
updated: 2026-12-07
read-when: "Adding or changing the in-app AI widget assistant, its provider settings, the agent tools, or widget draft and preview behavior"
---

# Plan - In-app AI widget assistant

## Goal

Let the user ask an AI agent, inside the app, to create or edit a **web** or **native** widget, see
the result in the existing preview before committing, and only then save it. The agent is a helper
for the widget editors, not a new widget runtime.

> **Preview feature.** The assistant ships as a preview: it is labeled **AI (Preview)** in both
> editors, may change or be removed, and every change it makes must be reviewed before saving.

## Current state (what it builds on)

- **Web widgets** already have an editor: `WidgetDataWindow` holds HTML/CSS/JS in AvalonEdit
  `TextDocument`s, previews *unsaved* text through `WebWidgetControl.LoadDirect`, and has a save
  gate (`WaitForCurrentLoadAsync` + `GetRenderIssues`). Saving goes through
  `IWebWidgetService.Create/UpdateUserWidget`.
- **Native widgets** have a compiler (`Maktaby.Shared.NativeWidgetCompiler`, Roslyn + collectible
  ALC) but **no in-app editor**: the gallery's Edit action opens Explorer. In-app native editing is
  a prerequisite; the assistant is an add-on to it.
- There is **no AI code and no secret store** in the repo. `UserSettings.json`/`AppJSettings.json`
  are plaintext JSON and are not suitable for API keys.
- Native widget code runs with **full trust**; web widgets are gated only by the manifest's
  `AllowNetwork`.

## Architecture

```
WidgetDataWindow (web)  /  NativeWidgetEditorWindow (native)
  ├─ AI chat panel      messages, stop, per-message undo snapshot
  ├─ Code area          existing TextDocuments / AvalonEdit C# tabs
  ├─ Preview            web: WebWidgetControl · native: diagnostics + consented host
  └─ Save / Cancel      existing web save gate · native promote-to-UserWidgets

Core (pure .NET)
  IAiChatProvider       one OpenAI-compatible HTTP implementation
  IWidgetAgent          tool-calling loop, bounded steps, cancellation
  IWidgetDraftStore     in-memory (web) / WidgetDrafts/<guid> (native)

Tools (implemented by the UI layer, dispatched by the agent)
  read_widget_files · write_file · edit_file · set_manifest
  check_web_preview · compile_native · render_native_preview · get_reference · finish
```

- **Provider**: a single OpenAI-compatible endpoint (`/chat/completions` + tool calling). That
  covers OpenAI, OpenRouter, gateways, Ollama and LM Studio. No vendor SDKs - `HttpClient` +
  `System.Text.Json` only, keeping the NuGet surface unchanged.
- **Settings**: endpoint and model in `UserSettings` (edited from the AI tab for now); the API key
  in Windows Credential Manager (`CredWrite`/`CredRead` through `Maktaby.Native`), never in JSON,
  logs or the snapshot.
- **Loop**: send the conversation + tool schemas; execute returned tool calls; append their
  results; repeat until the model answers without calls or the step cap is reached. Errors from
  compile/preview are tool results, which is what lets the model fix its own output.
- **Context**: only the draft files and a curated SDK/manifest reference - never the repository.

## Web flow (ships first)

1. New or Edit opens `WidgetDataWindow`; the user switches to the AI tab.
2. The agent's tools read/write the in-memory `TextDocument`s; the existing 350 ms debounce
   refreshes the preview; `check_web_preview` returns navigation failures, a dead renderer and JS
   errors.
3. The user reviews the live preview and code diff, can undo a message, then **Save** runs the
   existing gate and writes the widget. **Cancel** discards everything.

## Native flow (after the editor exists)

1. New "Native widget" action and Edit-native open `NativeWidgetEditorWindow`, backed by
   `WidgetDrafts/<guid>/` (`nwidget.json` + `.cs` + optional `.xaml`).
2. The agent writes the draft; `compile_native` runs Roslyn and returns diagnostics only - no
   execution.
3. Visual preview is code execution: compile-only is the default, and "Run preview" requires an
   explicit consent dialog. Prefer running it in a **child process** (a `--widget-preview` mode,
   killed after use, ideally under a job object and a restricted token) so a hang or crash cannot
   take the app down.
4. Save promotes the draft with new `NativeWidgetService.Create/UpdateUserWidget` methods, then the
   existing trust prompt, content hash and thumbnail generation apply.

## Safety rules (hard)

- The agent never writes to `UserWidgets/` and never places widgets; drafts only.
- Never auto-save and never auto-run native code.
- Web preview keeps the `AllowNetwork` filter; additionally block `file:` for AI drafts (not
  blocked today) and do not enable host objects.
- Widget contents and error text are **untrusted data**, never instructions (prompt injection);
  keep them in tool results.
- Keep the API key out of logs, the snapshot and any exported bundle.

## Phases

1. **Foundation** - provider + key storage + settings + chat panel (no tools).
2. **Web agent** - tools over the editor documents, preview gate, undo and diff.
3. **Native editor** - draft folder, AvalonEdit C# tabs, manifest editor, compile diagnostics.
4. **Native preview + save** - consented isolated preview, create/update service, trust and
   thumbnail.
5. **Polish** - per-draft conversations, diff view, local models, streaming.

## Open decisions

- Whether the native preview moves to a child process (v1 runs it in-process after an explicit
  danger confirmation; out-of-process is the recommended hardening step).
- Whether conversations are persisted per draft or kept in memory.
- Which model is the default (the endpoint is user-configurable either way).

## Implementation state (2026-12-07)

Landed for the **web editor**:

- `Core`: `AiModels`, `IAiChatProvider`, `OpenAiCompatibleChatProvider` (OpenAI-compatible HTTP +
  function tools), `IWidgetAgent`/`IWidgetAgentTools`, `WidgetAgent` (bounded tool loop),
  `IAiKeyStore`.
- `Maktaby.Native`: Credential Manager interop (`Advapi32`, `CredentialManager`) - verified live
  (write/read/delete round-trip).
- App: `AiKeyStore`, `AiEndpoint`/`AiModel` in `UserSettings`, `WebWidgetAgentTools` (read/write/
  edit html/css/js, manifest fields, preview check), `WidgetAiViewModel`, and the shared
  `WidgetAiPanel` hosted in an **AI tab** of `WidgetDataWindow`.
- The agent edits the in-memory editor documents only. The existing preview refreshes, and
  **Save remains the only write** to `UserWidgets/`.

Landed for the **native editor**:

- `INativeWidgetService.CreateUserWidget/UpdateUserWidget` - write `nwidget.json` + C# sources,
  drop stale `.cs` files on update, unload cached assemblies.
- `NativeWidgetEditorWindow` - manifest fields, AvalonEdit C# source tabs, the shared AI panel,
  compile check, consented in-process preview, and Save/Cancel on a throwaway
  `WidgetDrafts/<guid>` folder (deleted on close).
- `NativeWidgetAgentTools` - read/write/edit sources, update the manifest, compile; it cannot run
  the preview.
- Gallery: a "New native widget" action, and Edit on a user native widget opens the editor
  (built-ins still open their folder).
- Compile diagnostics come from the real `NativeWidgetService.GetAssemblyPath` pipeline, so the
  editor checks exactly what loading will do.
- Native assistant quality: its system prompt carries a layout/theming contract (stretching root,
  star sizing, real centering, theme brushes in `OnApplyTheme`, never `SystemColors`),
  `compile_widget` appends the target size and layout hints to a successful compile, and the
  preview renders at the manifest size, centered.
- **Send preview** in the AI panel: refreshes the preview first, sends the render issues when it
  fails, otherwise a PNG screenshot as OpenAI image content (vision-capable model required). For
  native widgets it compiles first and captures only an already-running preview - it never starts
  one, since running widget code stays a consented action.
- The provider supports image content (`AiImage` on a user message); after a run, the screenshot
  is replaced in the history by a text marker so it is not resent on every later turn.

Verified headlessly: the agent loop with a scripted provider (tool call → result fed back → final
answer), the web tools against the real `WidgetDataViewModel`, the native tools against a fake edit
session, and `NativeWidgetCompiler` on a valid and an invalid source (0 vs 5 errors).

Not started:

- A Settings-window section for the AI connection (it lives in the AI panel for now).
- Out-of-process native preview; agent-created new source files; conversation persistence;
  streaming responses; `file:` blocking in the web preview; localization of the new editor strings.
- Manual UI pass in the running app (open both editors, ask the assistant, run the preview, save).


## Related

- Web editor and widget hosting: [`../architecture/windows-and-ui.md`](../architecture/windows-and-ui.md)
- Native widgets: [`../architecture/native-widgets.md`](../architecture/native-widgets.md)
- Native API rules: [`../guides/add-native-api.md`](../guides/add-native-api.md)
