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

- Whether conversations should be scoped per draft instead of per saved widget (today an
  unsaved new widget starts a fresh chat each time the editor opens).
- Which model is the default (the endpoint is user-configurable either way).

## Implementation state (2026-12-07)

Landed:

- **Core**: `AiModels` (text, images, tool calls), `IAiChatProvider`,
  `OpenAiCompatibleChatProvider` (OpenAI-compatible HTTP, function tools, **SSE streaming**),
  `IWidgetAgent`/`IWidgetAgentTools`, `WidgetAgent` (bounded tool loop), `IAiKeyStore`,
  `IAiConversationStore` + `AiConversationStore` (per-target JSON history, images never stored).
- **Maktaby.Native**: Credential Manager interop (`Advapi32`, `CredentialManager`) - verified live
  (write/read/delete round-trip).
- **Secrets/settings**: `AiKeyStore` (Credential Manager), `AiEndpoint`/`AiModel` in
  `UserSettings`, and a **Settings → AI Assistant (Preview)** section with endpoint, model and the
  key box.
- **Web editor** (`WidgetDataWindow`): the shared `WidgetAiPanel` in an AI tab, with
  `WebWidgetAgentTools` (read/write/edit html/css/js, manifest fields, preview check).
- **Native editor** (`NativeWidgetEditorWindow`): manifest fields, AvalonEdit C# tabs (the AI can
  **create new source files**), compile diagnostics, isolated preview, save/trust flow, and
  `NativeWidgetAgentTools` (read/write/edit sources, manifest, compile).
- **Attach preview**: refreshes the preview and attaches it to the next message for review - the
  render issues as editable draft text when it fails, else a **PNG screenshot** shown as a removable
  thumbnail in the composer (web: WebView2 capture; native: `PrintWindow` of the isolated preview
  window). Nothing reaches the model until the user presses **Send**.
- **Streaming**: assistant text appears as it arrives, and the history persists per widget
  (`web:<slug>` / `native:<slug>`) so reopening the editor resumes the chat.
- **Isolated preview**: `Run preview` launches `Maktaby.exe --widget-preview <draft>`; the child
  skips the single-instance guard and its `OnExit` returns early (no snapshot save, no icon
  restore). Verified live: the child window hosted a compiled probe widget and the capture
  produced a PNG.
- **Localization**: the new AI panel and native editor strings are in `Langs/en.xlf` and
  `Langs/ar.xlf` (445 units each, same key set).

Verified headlessly: the agent loop with a scripted provider (tool call → result fed back → final
answer), the web tools against the real `WidgetDataViewModel`, the native tools against a fake edit
session, SSE parsing (text deltas + tool-call fragments), conversation persistence, streaming UI
updates, and `NativeWidgetCompiler` on a valid and an invalid source (0 vs 5 errors).

Remaining:

- **Manual UI pass** in the running app: open both editors, ask the assistant, send a preview,
  run the isolated preview, save.
- The Arabic translations of the new strings are authored but not reviewed by a native speaker.
- `WidgetSlugRules` validation messages are still English-only.
- The web preview still allows `file:` requests from AI drafts.


## Related

- Web editor and widget hosting: [`../architecture/windows-and-ui.md`](../architecture/windows-and-ui.md)
- Native widgets: [`../architecture/native-widgets.md`](../architecture/native-widgets.md)
- Native API rules: [`../guides/add-native-api.md`](../guides/add-native-api.md)
