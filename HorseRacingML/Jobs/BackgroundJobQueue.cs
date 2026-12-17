using System;
using System.Collections.Generic;
using System.Threading.Channels;

namespace HorseRacingML.Jobs
{
    public sealed class BackgroundJobQueue
    {
        private readonly Channel<BackgroundJobRequest> _generalChannel =
            Channel.CreateUnbounded<BackgroundJobRequest>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private readonly Channel<BackgroundJobRequest> _trainingChannel =
            Channel.CreateUnbounded<BackgroundJobRequest>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private readonly BackgroundJobStore _store;

        public BackgroundJobQueue(BackgroundJobStore store)
        {
            _store = store;
        }

        /// <summary>
        /// TensorFlow training jobs are CPU/GPU heavy and serialised by
        /// HyperparameterTrainer's process-wide gate, so they run on their own
        /// lane. Everything else (weather/BHA/racing backfills, scraping,
        /// market scans) runs on the general lane and is not blocked behind a
        /// multi-hour training run.
        /// </summary>
        internal static bool UsesTrainingLane(BackgroundJobKind kind)
            => kind is BackgroundJobKind.TrainAI
                or BackgroundJobKind.CustomTraining
                or BackgroundJobKind.SimulatorPrepare;

        public bool TryEnqueue(
            BackgroundJobKind kind,
            string displayName,
            IReadOnlyDictionary<string, string?> payload)
        {
            var record = _store.TryCreate(kind, displayName);
            if (record is null)
            {
                return false;
            }

            var request = new BackgroundJobRequest(record.Id, kind, displayName, payload);
            var writer = UsesTrainingLane(kind)
                ? _trainingChannel.Writer
                : _generalChannel.Writer;
            if (!writer.TryWrite(request))
            {
                _store.MarkFailed(record.Id, "The background job queue is unavailable.");
                _store.Release(record.Id);
                return false;
            }

            return true;
        }

        public ChannelReader<BackgroundJobRequest> Reader => _generalChannel.Reader;

        public ChannelReader<BackgroundJobRequest> GeneralReader => _generalChannel.Reader;

        public ChannelReader<BackgroundJobRequest> TrainingReader => _trainingChannel.Reader;
    }
}
