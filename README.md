# Proton Companion

A private, unofficial local Windows utility for managing and understanding Proton Suite organization. Mail is the first module; future modules may support Drive, Calendar, Pass and other products through their respective supported interfaces.

## Developer preview: Mail inventory and controlled filter merging

- Opens the **official** Proton Account settings in a dedicated Microsoft WebView2 profile. The user signs in on Proton's own sign-in page; the app never handles the password or extracts cookies, authentication headers, tokens or keys.
- Read current settings: ordered filters and enabled status, visible custom folders and labels; read definitions: opens each exact Sieve editor, retrieves its complete editor value and cancels without saving. Filters are not applied to messages. The prototype requires English settings controls, and stops if their structure changes.
- Local in-memory inventory with separate filter/folder/label views. Exact-script duplicate candidates, repeated names and a conservative adjacent, same-action Sieve merge preview are flagged for review. A selected compatible enabled group can be merged only after a dedicated confirmation. The parser supports a narrow pure-condition and idempotent-action subset; unsupported extensions, different status/actions, missing definitions and intervening rules block a candidate. The draft combines equivalent actions behind anyof conditions while preserving the original ordered range. The tool does not retrieve message bodies or access other Proton modules.
- WebView2 profile is user-local under LocalAppData. This is a normal Proton browser session with the access of the signed-in account; do not share the profile or commit account data. The app does not provide a limited-scope Proton token. No private account identifiers, filter exports, screenshots or profiles belong in this repository. Quit/sign out from Proton as desired.
- This is an experimental UI reader, not an official Proton API integration or affiliated product. Proton may change the settings UI. Do not bypass authentication or weaken security protections if sign-in fails.

## Build and use

Windows, .NET 9 SDK/Desktop Runtime and Microsoft Edge WebView2 Runtime are required for this developer preview. Migrate to a supported .NET LTS toolchain before release.

~~~powershell
dotnet build src/ProtonCompanion/ProtonCompanion.csproj -c Release
.\src\ProtonCompanion\bin\Release\net9.0-windows\ProtonCompanion.exe
~~~

In Proton connection, sign in on the official page. Open Filters and read current settings or read definitions. Open Folders / labels, expand any nested folders you need to inventory, and click Read current settings. Inventory is held in memory unless a user-confirmed merge creates an encrypted recovery file. A count of visible folders does not prove all collapsed descendants were read. Do not edit the official settings during a scan.

## Merge and recovery

On Merge review, select an enabled candidate and choose **Merge selected rules...**. The confirmation shows the exact group, position and effect. On acceptance the companion refreshes the complete ordered inventory and verifies each definition against the preview, stores a Windows current-user DPAPI-encrypted recovery file in the application local-data directory, and edits the first rule in place through Proton's official Sieve editor. Proton's Save validates the Sieve script. After reloading and verifying the saved script, name, state and other filters, it disables each redundant original (never deletes it). A final reload verifies all definitions and states. The merge never applies rules to existing messages.

Use **Restore from backup...** to select an encrypted recovery file. The companion requires the current account and filter inventory to match the saved original or expected partial/completed merge states; it re-enables original rules before restoring the first rule, then verifies the original inventory. Any mismatch or UI change stops the process without blind retries. If a write is uncertain, inspect the official editor and refresh before proceeding. The recovery file contains private settings, is encrypted for the current Windows user, and must never be committed. There is no atomic server transaction; avoid changing filters in other sessions while merging. Only active, contiguous, same-action groups supported by the narrow parser are eligible. This version does not delete originals or promise equivalence for unsupported syntax or other side effects.

## Validation

Use executable flags --self-test (route boundaries, duplicate-analysis synthetic fixtures) and --ui-smoke (synthetic inventory on the real WinForms window). The self-test includes transaction-state and encrypted-recovery checks. --stage-proof tests the real editor staging and discard path without pressing Save or disabling a rule. --live-proof is an explicit opt-in developer check that uses the already authenticated dedicated profile to read the current filters and visible folders/labels, with a count-only local proof receipt. It will not save or apply a filter. On Dec. 26, 2026, the dedicated signed-in profile was verified end-to-end: 17 ordered filters, 17 complete Sieve definitions, 4 visible custom folders and 9 labels. The post-scan filter IDs, names, enabled states and order matched the baseline. No rule was saved, applied or deleted. A subsequent live merge review recognized 10 of 17 scripts, with seven unsupported extension sets, and proposed one 10-to-1 adjacent enabled group. No merge was applied or server-validated. The subsequent controlled editor staging proof successfully staged the 10-member draft, discarded it, reloaded all 17 definitions and verified the complete original inventory was unchanged. Collapsed descendants, broader semantic overlap, actual Save, disable and restore remain unverified.

Official references: [Proton filter management](https://proton.me/support/email-inbox-filters), [Sieve](https://proton.me/support/sieve-advanced-custom-filters), [folders and labels](https://proton.me/support/using-folders-labels), [Proton WebClients settings source](https://github.com/ProtonMail/WebClients/tree/main/packages/mail-settings). The implementation uses the displayed UI, not undocumented network endpoints or session tokens.

## Roadmap

1. Prove sign-in and read-only inventory, all ordered definitions and visible folder/label metadata; verify no live changes. Test reconnect and changed UI handling without weakening auth.
2. Improve presentation using UI Polish Playbook and Fluent design guidance (clear state labels, adaptive layouts, proper light/dark and accessible controls).
3. Initial dry-run adjacent equivalent-action merge preview implemented; live 10-to-1 candidate verified within its narrow parser subset. Extend to boolean overlap, ordering and conflicting actions, missing destination references and unreferenced folders/labels. Unsupported Sieve syntax is an explicit unknown. Validate the draft using Proton before modifying existing rules.
4. Controlled merge/recovery implemented; live Save, disable and restore still require an expressly approved live proof. Retire a duplicate only after verified replacement and user approval. No automated existing-message application.
5. Expand to other Proton products only after each supported connection and scoped access model is proven. Package on a supported runtime and test clean install before a release.
