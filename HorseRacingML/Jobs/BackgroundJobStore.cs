using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace HorseRacingML.Jobs
{
    public sealed class BackgroundJobStore
    {
        internal const int MaxRetainedJobs = 200;
        private readonly ConcurrentDictionary<Guid, BackgroundJobRecord> _jobs = new();
        private readonly ConcurrentDictionary<BackgroundJobKind, Guid> _active = new();
        private long _sequence;

        /// <summary>
        /// Creates a queued job and reserves its kind atomically. Returns null
        /// when a job of the same kind is already queued or running.
        /// </summary>
        public BackgroundJobRecord? TryCreate(BackgroundJobKind kind, string displayName)
        {
            var record = new BackgroundJobRecord
            {
                Sequence = Interlocked.Increment(ref _sequence),
                Kind = kind,
                DisplayName = displayName,
                Status = BackgroundJobStatus.Queued,
                CancellationTokenSource = new CancellationTokenSource()
            };

            if (!_active.TryAdd(kind, record.Id))
            {
                record.CancellationTokenSource.Dispose();
                return null;
            }

            if (!_jobs.TryAdd(record.Id, record))
            {
                _active.TryRemove(kind, out _);
                record.CancellationTokenSource.Dispose();
                return null;
            }

            return record;
        }

        public bool HasActiveOrQueued(BackgroundJobKind kind)
        {
            return _active.ContainsKey(kind);
        }

        public void MarkRunning(Guid id)
        {
            if (_jobs.TryGetValue(id, out var record))
            {
                record.Status = BackgroundJobStatus.Running;
                record.StartedUtc = DateTime.UtcNow;
                _active[record.Kind] = id;
            }
        }

        public void Report(Guid id, string? message, int? progress)
        {
            if (_jobs.TryGetValue(id, out var record))
            {
                record.Message = message;
                // Message-only updates must not wipe the last known
                // percentage; several long jobs report stage text between
                // percentage milestones.
                if (progress.HasValue)
                {
                    record.Progress = progress;
                }
            }
        }

        public void MarkSucceeded(Guid id, string? message = null)
        {
            if (_jobs.TryGetValue(id, out var record))
            {
                record.Status = BackgroundJobStatus.Succeeded;
                record.Message = message ?? record.Message;
                record.CompletedUtc = DateTime.UtcNow;
            }
        }

        public void MarkFailed(Guid id, string? error)
        {
            if (_jobs.TryGetValue(id, out var record))
            {
                record.Status = BackgroundJobStatus.Failed;
                record.Error = error;
                record.CompletedUtc = DateTime.UtcNow;
            }
        }

        public void MarkCancelled(Guid id)
        {
            if (_jobs.TryGetValue(id, out var record))
            {
                record.Status = BackgroundJobStatus.Cancelled;
                record.CompletedUtc = DateTime.UtcNow;
            }
        }

        public void Release(Guid id)
        {
            if (_jobs.TryGetValue(id, out var record))
            {
                _active.TryRemove(record.Kind, out _);
                record.CancellationTokenSource?.Dispose();
                record.CancellationTokenSource = null;
            }

            PruneCompleted();
        }

        private void PruneCompleted()
        {
            if (_jobs.Count <= MaxRetainedJobs)
            {
                return;
            }

            var stale = _jobs.Values
                .Where(job => job.Status is BackgroundJobStatus.Succeeded
                    or BackgroundJobStatus.Failed
                    or BackgroundJobStatus.Cancelled)
                .OrderByDescending(job => job.Sequence)
                .Skip(MaxRetainedJobs)
                .Select(job => job.Id)
                .ToList();
            foreach (var id in stale)
            {
                _jobs.TryRemove(id, out _);
            }
        }

        public void RequestCancel(Guid id)
        {
            if (!_jobs.TryGetValue(id, out var record) ||
                (record.Status != BackgroundJobStatus.Queued &&
                 record.Status != BackgroundJobStatus.Running))
            {
                return;
            }

            try
            {
                record.CancellationTokenSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The job finished between the status check and the cancel call.
            }
        }

        public BackgroundJobRecord? Get(Guid id)
        {
            _jobs.TryGetValue(id, out var record);
            return record;
        }

        /// <summary>
        /// The job currently executing on the worker, if any. A queued job is
        /// waiting behind this one.
        /// </summary>
        public BackgroundJobRecord? GetRunningJob()
        {
            return _jobs.Values
                .Where(job => job.Status == BackgroundJobStatus.Running)
                .OrderBy(job => job.Sequence)
                .FirstOrDefault();
        }

        /// <summary>
        /// One-based position of a queued job in the waiting line. Position
        /// one is the next job to start. Returns zero when the job is not
        /// queued.
        /// </summary>
        public int GetQueuePosition(Guid id)
        {
            var job = Get(id);
            if (job is null || job.Status != BackgroundJobStatus.Queued)
            {
                return 0;
            }

            var waiting = _jobs.Values
                .Where(item => item.Status == BackgroundJobStatus.Queued)
                .OrderBy(item => item.Sequence)
                .ToList();
            var index = waiting.FindIndex(item => item.Id == id);
            return index < 0 ? 0 : index + 1;
        }

        public IReadOnlyList<BackgroundJobRecord> List()
        {
            return _jobs.Values.OrderByDescending(job => job.Sequence).ToList();
        }
    }
}
