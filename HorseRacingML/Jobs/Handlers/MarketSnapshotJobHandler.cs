using System.Threading.Tasks;
using HorseRacingML.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HorseRacingML.Jobs
{
    /// <summary>
    /// Report-only pre-off market scan used by the snapshot scheduler. It
    /// records RunnerFlow snapshots and reports value opportunities but never
    /// clicks Betfair bet buttons.
    /// </summary>
    public sealed class MarketSnapshotJobHandler : IBackgroundJobHandler
    {
        public BackgroundJobKind Kind => BackgroundJobKind.MarketSnapshot;

        public async Task ExecuteAsync(JobExecutionContext context)
        {
            var service = context.Services.GetRequiredService<MarketAutomationService>();
            await service.RunMarketSnapshotAsync(context);
        }
    }
}
