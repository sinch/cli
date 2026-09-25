namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on OpenAI's GPT-Live API.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton(new RealtimeAgentInfo("openai"));
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseOpenAi());
        }
    }
}
