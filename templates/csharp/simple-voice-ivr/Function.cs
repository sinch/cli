namespace SinchFunctions
{
    /// <summary>A "Press 1 for Yes, Press 2 for No" menu on Voice API v2.</summary>
    public class FunctionController(FunctionContext context, IConfiguration configuration, ILogger<FunctionController> logger)
        : SinchVoiceController(context, configuration, logger)
    {
        private bool Verbose => Configuration["VERBOSE"] == "true";

        protected override CallFlow OnIncoming(Call call, CommandBuilder builder)
        {
            return builder.Answer().Menu("main", new MenuOptions
            {
                Prompt = $"Welcome to {Configuration["COMPANY_NAME"] ?? "Your Company"}. Press 1 for yes, press 2 for no.",
                RepeatPrompt = "Press 1 for yes, or press 2 for no.",
                InputTimeout = 5,
                RepeatCount = 2,
                MaxLength = 1,
                Options =
                {
                    ["1"] = c => c.Say("You pressed yes. Thanks for calling. Goodbye.").Hangup(),
                    ["2"] = c => c.Say("You pressed no. Thanks for calling. Goodbye.").Hangup()
                },
                OnFail = c => c.Say("Sorry, no valid selection. Goodbye.").Hangup()
            });
        }

        protected override CallFlow OnMenu(Call call, MenuInput? menu, CommandBuilder builder)
        {
            if (Verbose)
            {
                Logger.LogInformation("Menu {MenuName} collected {Input}", menu?.MenuName, menu?.Input);
            }

            return CallFlow.None;
        }

        protected override void OnCompleted(string eventName, Call call)
        {
            if (Verbose)
            {
                Logger.LogInformation("Call ended on {Event}", eventName);
            }
        }
    }
}
