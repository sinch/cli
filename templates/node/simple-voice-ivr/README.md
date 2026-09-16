# Simple Voice IVR

The fastest way to get a working voice menu on a phone number, written against Voice API v2.

## What the caller hears

1. The call is answered and the menu plays: "Welcome to *Your Company*. Press 1 for yes, or press 2 for no."
2. Press **1** and they hear "You pressed yes. Thank you, goodbye." before the call ends.
3. Press **2** and they hear "You pressed no. Thank you, goodbye." before the call ends.
4. Press anything else, or say nothing, and the prompt repeats twice, then "No input received. Goodbye."

## How a call reaches the function

An inbound call is routed by a **Voice v2 service**, named to the function by `VOICE_SERVICE_ID`
in `.env`. Because `template.json` declares that variable, `sinch functions init simple-voice-ivr`
lists the project's live Voice services and writes the one you pick into `.env` — with a single
service it takes that one without asking. `--non-interactive` never calls the API, so on that path
pass the id yourself or add it to `.env` by hand afterwards:

```bash
sinch functions init simple-voice-ivr --non-interactive --voice-service-id <id>
```

`sinch functions deploy` then points that service's webhook at the deployed function. Every
`call.*` event for the service is posted to the function root, so `voiceWebhook` is the only
export the platform needs — there are no per-event endpoints to configure. `test.http` posts the
same events to `/`. `GET /` sits outside the call flow: it answers a small JSON greeting from
the `home` export, which is what a browser or a health check sees.

## Configuration

| Variable | Description | Default |
|----------|-------------|---------|
| `COMPANY_NAME` | Company name in the greeting | `Your Company` |
| `VOICE_SERVICE_ID` | Voice v2 service that routes calls to this function | — |

## Key patterns

**One handler map**: `onCall` keys handlers by call lifecycle stage — `incoming`, `answered`,
`manage`, `completed`. Return a command list and the runtime emits the wire body; return nothing
and it answers `204`.

**Menu builder**: the whole IVR is one `menu` command. Because every branch is declared inside it,
the platform resolves the caller's choice without calling back — the function sees `call.incoming`
and `call.hangup` and nothing in between.

```typescript
commands()
  .answer()
  .menu('main', (menu) =>
    menu
      .prompt('Press 1 for yes, or press 2 for no.')
      .inputTimeout(5)
      .repeatCount(2)
      .maxLength(1)
      .match('1', (c) => c.say('You pressed yes.').hangup())
      .onFail((c) => c.say('No input received. Goodbye.').hangup())
  )
  .build();
```

**`manage` is the fall-through**: a menu that declares neither `match()` nor `onFail()` hands its
collected digits back as a `call.menu` event, and a named `webhook` command arrives the same way.
Both land in `manage`, which is why the template answers there even though this menu resolves
itself.

## Customizing

- Change the prompts and the branches in the `menu('main', ...)` block in `function.ts`
- Add options with another `.match()`; add a second menu with a further `.menu()` call and reach it
  from a match with `.gotoMenu()`
- To hand the caller to a person, replace a match body with `.dial('+15551234567')`
- Drop `.match()` and `.onFail()` from a menu to route the digits to `manage` and decide in code

Voice API v1 still works — its SDK namespace moved to `context.voice.v1` — but new functions
belong on v2.

## Resources

- [Sinch Functions documentation](https://developers.sinch.com/docs/functions)
- [Sinch Voice API Reference](https://developers.sinch.com/docs/voice-2.0/api-reference/voice)
