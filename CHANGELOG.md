# Changelog

Notable changes to the Sinch CLI, newest first. Versions are the npm releases of `@sinch/cli`.

## 0.6.1 (2026-09-08)

- Voice API v2 is now the default across the CLI. Voice commands and generated function templates target v2 unless you say otherwise.
- Fixed: a stored default application key no longer scaffolds the v1 voice key pair into templates that never asked for it.
- Fixed: `conversations webhooks create` returned 400, and `update` silently did nothing.
- Fixed: a dropped deploy stream left the CLI silent for five minutes and then exited 0. It now reports the disconnect and fails.

## 0.6.0 (2026-09-02)

- New: `sinch upgrade`, an opt-in self-update. Nothing runs unless you ask.
- New: `--json` on `sinch functions deploy`, with CI-friendly output for pipelines.
- The current Terms of Service version and effective date are shown when you accept them.
- Fixed: update notices could never fire because the latest dist-tag was not resolved.
- Fixed: a handler exiting non-zero is now captured as a failure event with the exception.

## 0.5.8 (2026-08-26)

- Fixed: the two template identity formats used by `templates list` and `functions init` are reconciled, so a name from the list works in `init`.
- Fixed: list filters were sent in the request body instead of the URL and did not filter.

## 0.5.7 (2026-08-24)

- New: Voice API v2 commands. `sinch voice v2 calls list / get / create` and `sinch voice v2 services` create, read, update and delete.
- New: a `VOICE_SERVICE_ID` picker and v2 service webhook wiring during `functions init`.

## 0.5.6 (2026-08-07)

- New: pick numbers from a searchable list in `numbers order create` instead of scrolling.
- Fixed: `deploy` ignored keychain secrets when the stored auth entry had the same name.
- Fixed: line endings pinned to LF so formatting no longer fails on Windows.
