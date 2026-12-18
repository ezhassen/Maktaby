# Maktaby Privacy Policy

**Effective date:** December 18, 2026

Maktaby is an open-source Windows desktop organizer developed by Ezz Hassan.

Privacy is an important part of Maktaby's design. The application does not collect, sell, or share users' personal information with the developer or any Maktaby-operated service.

This document explains what information stays on your device, when the application communicates with external services, and how third-party components may handle information.

## 1. Data Collection

Maktaby does not implement:

- Telemetry or usage analytics.
- User tracking or behavioral profiling.
- Advertising or advertising identifiers.
- Automatic collection or transmission of crash reports.
- User accounts or registration.
- A centralized backend or developer-operated data collection service.

The developer does not receive users' personal information, application usage statistics, or diagnostic reports through Maktaby.

## 2. Local Data Storage

Maktaby stores application data locally on your Windows device. In normal (Release) builds the app-data folder is
`%LocalAppData%\Maktaby\`; Debug builds use `%LocalAppData%\Maktaby\Debug\`.

This includes:

- **Settings and preferences:** `UserSettings.json`, `AppJSettings.json` (including a local app-identity GUID that is never transmitted, launch-on-startup preference and log level).
- **Desktop layout:** `boxes.snapshot.json` (boxes, tabs, positions, sizes and the shortcuts/files/folders they contain).
- **Widgets:** `UserWidgets\` (source files, manifests, thumbnails and per-widget settings), `WidgetSettings\` (per-placed-widget settings) and `WidgetDrafts\` (in-progress native-widget drafts, deleted on Cancel).
- **Live wallpaper configurations** and other application preferences.
- **AI assistant conversations:** `AiConversations\` — one JSON file per widget (`web:<slug>` / `native:<slug>`). Text only; attached images are not persisted, and history is capped at the latest 60 messages.
- **WebView caches:** `EBWebView\` and `EBWebView.Previews\` — WebView2/Chromium user-data caches created by the Microsoft Edge WebView2 runtime for web widgets and previews.
- **Application logs and diagnostic information:** daily files under `%TEMP%\Maktaby\` (`Maktaby<date>.log`), accessible through the application's log viewer. They stay local and are not uploaded automatically.
- **Locally generated backups:** when you explicitly export a `.dbe1` backup, it is written wherever you choose and contains `boxes.snapshot.json`, `UserSettings.json`, `UserWidgets\` and `WidgetSettings\`. It does not contain the API key, AI conversations, logs or WebView caches.
- **API key:** stored only in Windows Credential Manager (see [API Key Handling](#4-api-key-handling)).

Boxes reference files and shortcuts on your PC (and files you drag into Maktaby). Maktaby reads the metadata and icons needed to display them locally; it does not upload your files.

Maktaby does not automatically upload this information to the developer or a centralized server.

## 3. Network Communications

Maktaby works locally without an internet connection for its core features. Some optional features and built-in components communicate with external services as described below. Maktaby does not proxy these requests and does not operate a server that receives them.

### Weather Widget

The built-in weather widget communicates with external weather services to retrieve weather information:

- When no city is configured, it asks `ipwho.is` for an approximate location based on your connection's IP address (latitude, longitude and city name), once per process, and caches it in memory.
- If you enter a city name instead, the city is geocoded through Open-Meteo's geocoding API (`geocoding-api.open-meteo.com`).
- The forecast is requested from Open-Meteo (`api.open-meteo.com`) using the resulting coordinates.

These requests go to those services, not to any Maktaby-operated server. The services receive standard connection information (such as your IP address and user agent) and the location/coordinates needed to return the forecast, and process it under their own privacy policies. You can avoid IP-based detection by setting a city manually.

### AI Widget Assistant (Preview)

Maktaby provides an optional AI-powered widget creation assistant.

This feature follows a Bring Your Own Key (BYOK) model. Users configure their own OpenAI-compatible API endpoint, model and API key in **Settings → AI Assistant (Preview)** (or in the editor's **Connection** section). Supported configurations include hosted providers and local AI services such as Ollama and LM Studio.

When the user explicitly sends a prompt:

- The prompt and relevant conversation context are sent to the configured AI provider.
- The widget draft files being edited (HTML/CSS/JS or C# source and manifest fields) and tool results such as compilation diagnostics or preview errors are sent so the assistant can work on the widget.
- Preview screenshots are transmitted only when the user explicitly attaches them with **Attach preview** and presses **Send**.
- The AI provider processes the submitted information according to its own privacy policy and terms.

The assistant never saves or places a widget and never runs native widget code on its own. **Stop** cancels a reply; **Cancel** discards the draft.

AI conversations are stored locally on the user's device. Maktaby does not operate an AI proxy or receive AI requests through a developer-controlled server.

When a local AI endpoint is configured, communication takes place with that endpoint rather than a hosted AI provider.

### Application Updates

Maktaby periodically checks GitHub Releases for available application updates.

These checks occur at startup, periodically while the application is running (every 6 hours), or when manually initiated by the user.

When an update is requested, the application downloads the corresponding release installer and verifies its SHA-256 checksum before installation. Portable builds skip the in-app updater.

These operations communicate with GitHub infrastructure (`api.github.com` / `github.com`). GitHub may process standard connection information, such as IP addresses, according to its own privacy policy.

### Web Widgets and Live Wallpapers

Maktaby supports HTML, CSS and JavaScript widgets, as well as web-based live wallpapers.

These features run using Microsoft WebView2. A web widget's manifest includes a network permission (`AllowNetwork`) that is exposed in the widget editor; web content may communicate with external websites and services depending on its implementation and permissions.

Maktaby does not control the data collection or privacy practices of external websites, scripts or services used by that content.

Users should review and trust web content before using it.

### Native Widgets

Maktaby supports native widgets developed using C# and WPF.

Native widgets execute with the privileges of the current Windows user and may access local resources or network services according to their own code. Maktaby asks for your explicit trust approval once per content hash before running a user native widget and fails closed if the content is edited.

Only install or execute native widgets from sources you trust.

The privacy practices of third-party widgets depend on their individual implementations.

## 4. API Key Handling

- The AI provider API key is stored only as a Windows Credential Manager generic credential named `Maktaby/AI/ApiKey`. It is **not** stored in Maktaby settings files, application logs, AI conversation files or backups.
- The key is transmitted only to the configured AI provider endpoint, as an HTTP `Authorization: Bearer` header on your AI requests.
- Save or replace the key with **Save key**; remove it with **Clear** in Settings (or delete it in Windows Credential Manager). The editor's **Connection** section can also save or replace the key.
- Local endpoints that ignore API keys may accept any placeholder value, but if saved it is still handled the same way.

## 5. Consent Controls, Retention and Deletion

### Your choices and consent

- **AI assistant:** opt-in by configuration; sends only on **Send**; **Attach preview** attaches the preview locally and sends nothing until you press **Send**; **Remove** drops an attachment; **New chat** deletes that widget's conversation history.
- **Native widgets:** explicit trust confirmation once per content hash before plugin code runs; Save is explicit; AI **Run preview** launches an isolated child process only after your consent.
- **Web widgets:** network permission is declared in the manifest and can be set in the editor.
- **Updates and startup:** installing an update requires your action; launch-on-startup is an optional checkbox.
- **Local data:** you can delete any of the folders or files listed above at any time.

### Retention and deletion

We do not keep copies of your data on any server. Data sent to a third-party AI provider, weather service or website is retained by that third party according to your agreement with it and its policy; Maktaby cannot delete data held by those services.

On your PC, data is kept until you delete it:

- **AI conversations:** use **New chat** in the editor to delete the current widget's conversation file, or delete `%LocalAppData%\Maktaby\AiConversations\`.
- **API key:** use **Clear** in Settings, or remove `Maktaby/AI/ApiKey` from Windows Credential Manager.
- **Widgets and settings:** use the gallery to delete user widgets, or delete the relevant files under `%LocalAppData%\Maktaby\`.
- **Logs:** delete `%TEMP%\Maktaby\`.
- **Everything:** exit Maktaby, then delete `%LocalAppData%\Maktaby\` (and `%LocalAppData%\Maktaby\Debug\` for Debug builds), `%TEMP%\Maktaby\` and the credential above. Uninstalling Maktaby removes the installed program files and startup entry; local app-data folders may remain until you delete them manually.

## 6. Third-Party Components and Services

Maktaby uses third-party libraries, frameworks and platform components, including:

- Microsoft .NET.
- Microsoft WebView2.
- Windows system APIs and services.
- Open-Meteo and ipwho.is (built-in weather widget).
- Other open-source libraries documented in the project repository.

These components may have their own diagnostic, operational or data-processing behavior. Such behavior is governed by the respective providers' privacy policies and settings, not by Maktaby.

Relevant privacy resources:

- [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement)
- [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)
- [OpenAI Privacy Policy](https://openai.com/policies/privacy-policy/)
- [Open-Meteo Privacy Policy](https://open-meteo.com/en/terms)
- [ipwho.is](https://ipwho.is/)

Users should also consult the privacy policies of their selected AI provider, weather service and any other third-party services they use.

## 7. Data Sharing and Selling

The Maktaby developer does not sell, rent or share users' personal information.

Maktaby does not operate a centralized service that receives or stores user data.

Information submitted directly to third-party services through optional features is subject to those services' respective privacy policies.

## 8. Children's Privacy

Maktaby does not knowingly collect personal information from children or any other users.

The application does not require account creation or registration.

## 9. Changes to This Policy

This privacy policy may be updated when application functionality or data-handling practices change. Updates will be published in the official Maktaby GitHub repository ([`PRIVACY.md`](PRIVACY.md)) with the effective date above, and in the copy shipped in the app's About window.

## 10. Contact

For privacy-related questions, concerns or requests, please contact the developer through:

- **GitHub Repository:** <https://github.com/ezhassen/Maktaby>
- **Issue Tracker:** <https://github.com/ezhassen/Maktaby/issues>

---

**Developer:** Ezz Hassan  
**Application:** Maktaby  
**License:** Apache License 2.0  
**Official Website:** <https://ezhassen.github.io/Maktaby/>
