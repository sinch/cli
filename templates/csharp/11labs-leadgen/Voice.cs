using SinchFunctions.AI;
using SinchFunctions.AI.ElevenLabs;

namespace SinchFunctions
{
    /// <summary>Answers a caller ringing the campaign number back and bridges them to the same ElevenLabs agent.</summary>
    public class VoiceController(
        FunctionContext context,
        IConfiguration configuration,
        ILogger<VoiceController> logger,
        AgentState agentState)
        : SinchVoiceController(context, configuration, logger)
    {
        /// <summary>
        /// The Sinch number imported into ElevenLabs, in E.164, or null while there is none.
        /// Auto-configuration imports it and records it on startup; ELEVENLABS_SIP_NUMBER names it
        /// by hand when auto-configuration is off.
        /// </summary>
        internal static string? AgentNumber(IConfiguration configuration, AgentState state)
        {
            var number = configuration["ELEVENLABS_SIP_NUMBER"];

            return string.IsNullOrWhiteSpace(number) ? state.PhoneNumber : number.Trim();
        }

        protected override CallFlow OnIncoming(Call call, CommandBuilder builder)
        {
            var number = AgentNumber(Configuration, agentState);

            if (string.IsNullOrEmpty(number))
            {
                Logger.LogError(
                    "No ElevenLabs number available - leave ELEVENLABS_AUTO_CONFIGURE on, or set ELEVENLABS_SIP_NUMBER");

                return builder.Answer().Say("This service is not configured yet. Goodbye.").Hangup();
            }

            Logger.LogInformation("Inbound call - bridging to the ElevenLabs agent");

            return builder.Answer().DialAgent(AgentProvider.ElevenLabs, number);
        }

        protected override void OnCompleted(string eventName, Call call) =>
            Logger.LogInformation("Call finished: {Event}", eventName);
    }
}
