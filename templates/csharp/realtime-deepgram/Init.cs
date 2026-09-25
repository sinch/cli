namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on Deepgram's Voice Agent API.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton(new RealtimeAgentInfo("deepgram"));
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseDeepgram());
        }
    }
}
