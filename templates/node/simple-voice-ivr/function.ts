/**
 * Simple Voice IVR on Voice API v2.
 *
 * `voiceWebhook` receives every `call.*` event the Voice service delivers to the function
 * root. The menu resolves 1 and 2 on the platform, so a valid selection never costs a
 * round trip; `manage` catches any input the platform does hand back.
 */

import { onCall, say } from '@sinch/functions-runtime/voice';

const companyName = process.env.COMPANY_NAME || 'Your Company';

export const voiceWebhook = onCall({
  incoming: (call, builder) =>
    builder.answer().menu('main', {
      prompt: `Welcome to ${companyName}. Press 1 for yes, or press 2 for no.`,
      repeatPrompt: 'Please press 1 for yes, or 2 for no.',
      inputTimeout: 5,
      repeatCount: 2,
      maxLength: 1,
      options: {
        '1': say('You pressed yes. Thank you, goodbye.').hangup(),
        '2': say('You pressed no. Thank you, goodbye.').hangup(),
      },
      onFail: say('No input received. Goodbye.').hangup(),
    }),

  manage: (call, builder) => builder.say('Sorry, I did not get that. Goodbye.').hangup(),

  completed: (call) => {
    console.info(`Call ended: ${call.event}`, call);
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
