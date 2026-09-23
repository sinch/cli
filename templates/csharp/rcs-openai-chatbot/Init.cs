// using Microsoft.Extensions.Configuration;
// using Microsoft.Extensions.DependencyInjection;
// using SinchFunctions.Runtime;
// using SinchFunctions.Utils;

// =============================================================================
// OPTIONAL: Uncomment this class to customize your Sinch Function
// =============================================================================
// The platform controls the application entry point (Main method).
// Use this Init class to add custom services or configure the application.
//
// public class FunctionInit : ISinchFunctionInit
// {
//     /// <summary>
//     /// Configure additional services. Called after platform services are registered.
//     /// </summary>
//     public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
//     {
//         // Add your custom services here
//         // services.AddScoped<IMyService, MyService>();
//         // services.AddHttpClient<IExternalApi, ExternalApiClient>();
//     }
//
//     /// <summary>
//     /// Configure the application. Called after platform middleware is registered.
//     /// </summary>
//     public void ConfigureApp(SinchWebApplication app)
//     {
//         // Customize the landing page (shown when visiting the function URL in a browser)
//         // app.LandingPageEnabled = true;
//
//         // Serve static files from wwwroot folder
//         // app.UseStaticFiles();
//
//         // Add custom endpoints
//         // app.MapGet("/custom", () => "Hello from custom endpoint!");
//     }
// }
