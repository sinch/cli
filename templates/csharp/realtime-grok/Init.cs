namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on xAI's Grok realtime API.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton(new RealtimeAgentInfo("grok"));
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseGrok());
        }
    }
}
