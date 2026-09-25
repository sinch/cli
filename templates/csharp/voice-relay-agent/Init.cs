namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on Sinch Voice Relay, running the LLM loop in text.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton(new RealtimeAgentInfo("voice-relay", "gpt-5.4-nano"));
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseVoiceRelay(r => r.Model = "gpt-5.4-nano"));
        }
    }
}
