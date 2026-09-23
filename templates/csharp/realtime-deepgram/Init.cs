namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on Deepgram's Voice Agent API.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration) =>
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseDeepgram());
    }
}
