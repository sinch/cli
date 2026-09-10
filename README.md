# Sinch CLI

[![npm version](https://img.shields.io/npm/v/@sinch/cli.svg)](https://www.npmjs.com/package/@sinch/cli)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

The Sinch CLI builds, tests and deploys [Sinch Functions](https://developers.sinch.com/docs/functions) from your terminal, and manages the Sinch resources those functions use: phone numbers, voice services, SIP trunks, conversation apps.

This repository is the public home for the CLI: [releases](https://github.com/sinch/cli/releases), the [changelog](CHANGELOG.md), the [issue tracker](https://github.com/sinch/cli/issues) and the roadmap. The source is not published here.

## Install

```
npm install -g @sinch/cli
sinch --help
```

Requires Node.js 20 or later. `@sinch/cli` is a small launcher; npm picks the binary for your platform (Linux x64 and arm64, macOS Intel and Apple Silicon, Windows x64) as an optional dependency, so do not install with `--omit=optional`. Update later with `sinch upgrade`.

Standalone binaries for each platform are attached to every [release](https://github.com/sinch/cli/releases), with a `SHA256SUMS` file. They are not code-signed yet, so macOS and Windows block the first run until you allow it. Signing is on the roadmap.

## Quick start

```
sinch auth login                      # authenticate once, credentials go to your OS keychain
sinch functions init                  # pick a template, scaffold a project
cd my-function
sinch functions dev                   # run locally, hot reload, optional tunnel for webhooks
sinch functions deploy                # build and deploy to Sinch
sinch functions logs <id> --follow    # stream logs from the deployed function
```

## What it does

| Area | Commands | What for |
|---|---|---|
| Functions | `sinch functions init / dev / deploy / list / logs / status / delete` | The full lifecycle of a serverless function, Node.js or C#, from template to production |
| Secrets and env | `sinch secrets`, `sinch env` | Secrets in your OS keychain locally, injected into the function on deploy |
| Templates | `sinch templates list` | Browse starter templates: IVRs, call forwarding, SMS autoresponders, chatbots, AI voice agents |
| Numbers | `sinch numbers` | Search, rent and configure phone numbers, with pickers for the service plan, campaign and voice app |
| Voice | `sinch voice v2 calls / services` | Voice API v2: place and inspect calls, manage the services that route inbound calls |
| SIP | `sinch sip trunks / endpoints` | Elastic SIP trunking |
| Conversation | `sinch conversations` | Conversation API apps and webhooks |
| Fax, porting | `sinch fax`, `sinch porting` | Fax services and number porting |
| Profiles | `sinch config profile`, `--profile <name>` | Several Sinch projects or accounts side by side |
| CI | `--json`, `--non-interactive` | Scriptable output and no prompts for pipelines |

Every command has `--help`. Full reference: [Sinch Functions documentation](https://developers.sinch.com/docs/functions).

## Roadmap

The roadmap board is published here at launch. Until then, open a feature request and we will place it.

Columns, in the order things move through them:

- **Researching**: we are thinking about it. Designs are open, and this is the best time to tell us how you would want it to work.
- **Coming soon**: scoped and scheduled, a release or two out.
- **Working on it**: in progress.
- **Shipped**: released. The issue links the release it landed in.

There are no dates on the roadmap. Entries are intentions, not commitments, and can change.

## Issues

Open an issue for CLI bugs and feature requests. Vote with a thumbs-up reaction rather than a "+1" comment.

Issues are triaged by the CLI team into our internal tracker. The public issue stays the place where we talk to you about it, and we close it with a note when the fix ships.

**Not a CLI issue?** Questions about Sinch products themselves (SMS, Numbers, Voice, Conversation API, billing, account access) are answered faster elsewhere:

- Product documentation: https://developers.sinch.com/
- Sinch Functions documentation: https://developers.sinch.com/docs/functions
- Support: https://www.sinch.com/support/

Function templates have their own repository: [sinch/functions-templates](https://github.com/sinch/functions-templates).

## Security

Do not report security issues in the issue tracker. See [SECURITY.md](SECURITY.md).

## Source code

The CLI source is not hosted in this repository. This repository carries releases, the changelog, issues and the roadmap, so there is nothing to open a pull request against.

## License

The contents of this repository are under the [MIT License](LICENSE).
