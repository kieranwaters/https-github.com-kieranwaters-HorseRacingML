using System.Threading.Tasks;
using HorseRacingML.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HorseRacingML.Jobs
{
    public sealed class AutomateBetsJobHandler : IBackgroundJobHandler
    {
        public BackgroundJobKind Kind => BackgroundJobKind.AutomateBets;

        public async Task ExecuteAsync(JobExecutionContext context)
        {
            var service = context.Services.GetRequiredService<MarketAutomationService>();
            await service.RunAutomatedBetsAsync(context);
        }
    }
}
