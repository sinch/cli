using SinchFunctions.Utils;
using SinchFunctions.Models;
using SinchFunctions.Voice.V2;
using Microsoft.AspNetCore.Mvc;

namespace SinchFunctions
{
    /// <summary>
    /// Simple Voice IVR Template - C# Version
    ///
    /// A "Press 1 for Yes, Press 2 for No" menu on Voice API v2.
    ///
    /// Voice v2 delivers call.* events to the function root and SinchVoiceController routes them
    /// through Handlers. The menu resolves inside the call: each match carries its own commands,
    /// so the call.menu event is a notification rather than a decision point.
    /// </summary>
    public class FunctionController : SinchVoiceController
    {
        /// <summary>
        /// Initialize controller with context, configuration, and logger
        /// </summary>
        public FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
            : base(context, configuration, logger)
        {
        }

        private bool Verbose => Configuration["VERBOSE"] == "true";

        protected override CallHandlers Handlers => new()
        {
            Incoming = _ =>
            {
                var companyName = Configuration["COMPANY_NAME"] ?? "Your Company";

                return Task.FromResult<Plan?>(new CommandBuilder()
                    .Answer()
                    .Menu("main", menu => menu
                        .Prompt($"Welcome to {companyName}. Press 1 for yes, press 2 for no.")
                        .RepeatPrompt("Press 1 for yes, or press 2 for no.")
                        .InputTimeout(5)
                        .RepeatCount(2)
                        .MaxLength(1)
                        .Match("1", flow => flow
                            .Say("You pressed yes. Thanks for calling. Goodbye.")
                            .Hangup())
                        .Match("2", flow => flow
                            .Say("You pressed no. Thanks for calling. Goodbye.")
                            .Hangup())
                        .OnFail(flow => flow
                            .Say("Sorry, no valid selection. Goodbye.")
                            .Hangup()))
                    .Build());
            },

            Manage = request =>
            {
                if (Verbose)
                {
                    Logger.LogInformation("Menu {MenuName} collected {Input}",
                        request.Menu?.MenuName, request.Menu?.Input);
                }

                return Task.FromResult<Plan?>(null);
            },

            Completed = request =>
            {
                if (Verbose)
                {
                    Logger.LogInformation("Call ended on {Event}", request.Event);
                }

                return Task.FromResult<Plan?>(null);
            }
        };

        /// <summary>
        /// ICE - the Voice v1 incoming call callback, still required by the base class.
        /// This function is v2-only, so it answers 200 and does nothing.
        /// </summary>
        public override Task<IActionResult> Ice([FromBody] IceCallbackModel callbackData) =>
            Task.FromResult<IActionResult>(Ok());
    }
}
