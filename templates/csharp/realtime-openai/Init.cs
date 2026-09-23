namespace SinchFunctions
{
    /// <summary>Registers <see cref="RestaurantAgent"/> on OpenAI's GPT-Live API.</summary>
    public class FunctionInit : ISinchFunctionInit
    {
        public void ConfigureServices(IServiceCollection services, IConfiguration configuration) =>
            services.AddRealtimeAgent<RestaurantAgent>(agent => agent.UseOpenAi());
    }
}
