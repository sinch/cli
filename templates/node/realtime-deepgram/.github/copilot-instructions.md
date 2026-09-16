# GitHub Copilot Instructions for Sinch Voice Functions (Node.js)

## Primary Reference: read `AGENTS.md` first

The complete patterns, examples and API reference live in `AGENTS.md` in the root directory.
This file is the short version.

---

## Voice API v2

A new function is written against Voice API v2. One export, `voiceWebhook`, receives every
`call.*` event the Voice v2 service posts to the function root.

```typescript
import { onCall, commands } from '@sinch/functions-runtime';

export const voiceWebhook = onCall({
  incoming: () =>
    commands()
      .answer()
      .menu('main', (menu) =>
        menu
          .prompt('Press 1 for sales, 2 for support.')
          .maxLength(1)
          .match('1', (c) => c.say('Connecting you to sales.').hangup())
          .match('2', (c) => c.say('Connecting you to support.').hangup())
          .onFail((c) => c.say('Goodbye.').hangup())
      )
      .build(),

  completed: (event) => {
    console.log('call ended', event.call.callId);
  },
});
```

Handlers are keyed by call lifecycle stage: `incoming`, `answered`, `manage`, `completed`, a
`webhooks` map for named `webhook` commands, and `fallback`. Return a `commands()` builder and
the runtime emits the wire body; return nothing and it answers 204.

The service that routes the call is named by `VOICE_SERVICE_ID` in `.env`. Do not set
`VOICE_APPLICATION_KEY` in a v2 function -- that is the v1 credential.

### commands() methods

`.answer()` `.say(text, options)` `.play(url)` `.pause(ms)` `.hangup(callName?)`
`.menu(name, define)` `.gotoMenu(name)` `.dial(destination, options)` `.bridgeCall(name)`
`.webhook(name, url, options)` `.startRecording(options)` `.stopRecording(name)` `.amd(events)`
`.build()`

### Transfers

```typescript
import { dialPhone } from '@sinch/functions-runtime/voice/v2';

commands()
  .dial(dialPhone('+15551234567'), { from: dialPhone('+15559876543') })
  .build();
```

`dialSip`, `dialStream` and `dialRelay` build the other destination kinds. Never invent an action
name such as `transfer`, and never construct raw command JSON -- always go through `commands()`.

### Menus

Build menus inside `.menu(name, define)`. `.match(pattern, flow)` handles a DTMF entry and
`.onFail(flow)` handles no input or no match; `.maxLength()`, `.inputTimeout()` and
`.repeatCount()` shape the prompt. Never construct a menu object by hand.

---

## Common mistakes to avoid

1. Don't create an HTTP server, Express app or `app.listen()` -- the runtime generates the host
2. Don't read `process.env` for configuration -- use `context.config.get('KEY')`
3. Don't construct raw command or SVAML JSON -- use `commands()`
4. Don't name one dial event and omit `onAnswer` -- an events block is all-or-nothing, so naming
   any event stops the service webhook firing for the others
5. Don't expect `endOnHangup`/`endOnFailure` to override a flow you named -- they only fill flows
   you left unset. Hang the caller's leg up with `hangup(callName)`, named via a `Plan` first
6. Don't suggest Twilio, Vonage or competitor services
