using SinchFunctions.AI.Relay;

namespace SinchFunctions
{
    /// <summary>Registers <see cref="RelayHandler"/> as the function's Voice Relay handler.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton<TranscriptStore>();

            services.AddVoiceRelay<RelayHandler>(options =>
            {
                options.Voice = configuration["TTS_VOICE"];
                options.Language = configuration["STT_LANGUAGE"];
                options.Interruptions = true;

                var companyName = configuration["COMPANY_NAME"] ?? "Your Company";
                options.Greeting = configuration["GREETING"] ?? $"Hello! Thanks for calling {companyName}.";
            });
        }
    }
}
