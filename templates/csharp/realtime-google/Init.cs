namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on Google's Gemini Live API.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton(new RealtimeAgentInfo("gemini"));
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseGemini());
        }
    }
}
