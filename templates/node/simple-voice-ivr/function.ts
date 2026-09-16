/**
 * Simple Voice IVR on Voice API v2.
 *
 * `voiceWebhook` receives every `call.*` event the Voice service delivers to the function
 * root. The menu resolves 1 and 2 on the platform, so a valid selection never costs a
 * round trip; `manage` catches any input the platform does hand back.
 */

import { commands, onCall } from '@sinch/functions-runtime';

const companyName = process.env.COMPANY_NAME || 'Your Company';

export const voiceWebhook = onCall({
  incoming: () =>
    commands()
      .answer()
      .menu('main', (menu) =>
        menu
          .prompt(`Welcome to ${companyName}. Press 1 for yes, or press 2 for no.`)
          .repeatPrompt('Please press 1 for yes, or 2 for no.')
          .inputTimeout(5)
          .repeatCount(2)
          .maxLength(1)
          .match('1', (c) => c.say('You pressed yes. Thank you, goodbye.').hangup())
          .match('2', (c) => c.say('You pressed no. Thank you, goodbye.').hangup())
          .onFail((c) => c.say('No input received. Goodbye.').hangup())
      )
      .build(),

  manage: () => commands().say('Sorry, I did not get that. Goodbye.').hangup().build(),

  completed: (event) => {
    console.info(`Call ended: ${event.event}`, event.call);
  },
});

/**
 * Root route. `home` is the TypeScript-friendly alias for the `default` export, so `GET /` on the
 * deployed function answers 200 instead of erroring on a missing handler. `POST /` with a `call.*`
 * body is routed to `voiceWebhook` on the event, not the path, so the two do not collide.
 */
export const home = async () => ({
  message: `Welcome to ${companyName}`,
  voice: 'v2',
});
