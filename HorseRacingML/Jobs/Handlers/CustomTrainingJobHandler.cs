using System;
using System.Text.Json;
using System.Threading.Tasks;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HorseRacingML.Jobs
{
    public sealed class CustomTrainingJobHandler : IBackgroundJobHandler
    {
        public BackgroundJobKind Kind => BackgroundJobKind.CustomTraining;

        public async Task ExecuteAsync(JobExecutionContext context)
        {
            context.Payload.TryGetValue("batchJson", out var batchJson);
            var batch = string.IsNullOrWhiteSpace(batchJson)
                ? new MLParameterBatch()
                : (JsonSerializer.Deserialize<MLParameterBatch>(batchJson) ?? new MLParameterBatch());

            var service = context.Services.GetRequiredService<TrainingOrchestrationService>();
            service.ProgressSink = context.Report;
            context.Report("Custom training started", 0);
            await service.RunCustomTrainingAsync(batch, context.CancellationToken);
            if (!service.LastTrainingRunSucceeded)
            {
                throw new InvalidOperationException(
                    "Training finished without producing a model; see the application log for the reason.");
            }

            context.Report("Custom training finished", 100);
        }
    }
}
