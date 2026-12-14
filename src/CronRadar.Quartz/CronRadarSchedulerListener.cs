#if QUARTZ4
using QuartzTask = System.Threading.Tasks.ValueTask;
#else
using QuartzTask = System.Threading.Tasks.Task;
#endif
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Quartz;

namespace CronRadar.Quartz
{
    /// <summary>
    /// Reconciles the full schedule to CronRadar as soon as the scheduler starts (all
    /// jobs are registered by then), giving dead-man coverage at t=0. Jobs added or
    /// deleted later are reflected by one reconcile per burst of changes, run off the
    /// scheduler's thread. Ongoing heartbeat and drift reflection are handled by the
    /// periodic reconcile job.
    /// </summary>
    internal sealed class CronRadarSchedulerListener : ISchedulerListener
    {
        // Quiet time after the last change before reconciling, so a loop of AddJob/DeleteJob calls
        // becomes one reconcile however long the loop takes.
        internal static readonly TimeSpan ChangeDebounce = TimeSpan.FromSeconds(2);

        // Upper bound from the first change, so changes that never pause still reconcile.
        internal static readonly TimeSpan ChangeDebounceMax = TimeSpan.FromSeconds(30);

        private readonly IScheduler _scheduler;
        private readonly string? _apiKey;
        private int _changeReconcilePending;
        private long _changeCount;

        public CronRadarSchedulerListener(IScheduler scheduler, string? apiKey)
        {
            _scheduler = scheduler;
            _apiKey = apiKey;
        }

        private QuartzTask ReconcileAfterChange()
        {
            Interlocked.Increment(ref _changeCount);
            if (Interlocked.Exchange(ref _changeReconcilePending, 1) == 0)
            {
                _ = Task.Run(ReconcileAfterDebounceAsync);
            }
            return QuartzTask.CompletedTask;
        }

        private async Task ReconcileAfterDebounceAsync()
        {
            try
            {
                var sinceFirstChange = Stopwatch.StartNew();
                long seenChanges;
                do
                {
                    seenChanges = Interlocked.Read(ref _changeCount);
                    await Task.Delay(ChangeDebounce).ConfigureAwait(false);
                } while (seenChanges != Interlocked.Read(ref _changeCount) && sinceFirstChange.Elapsed < ChangeDebounceMax);
                // Cleared before the job list is read, so a change made from here on schedules another reconcile.
                Interlocked.Exchange(ref _changeReconcilePending, 0);
                // A scheduler going away has no job list left to declare.
                if (IsShuttingDown()) return;
                await CronRadarReconciler.ReconcileAsync(_scheduler, _apiKey).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _changeReconcilePending, 0);
                if (CronRadar.DebugLoggingEnabled)
                {
                    Console.Error.WriteLine($"[CronRadar.Quartz] Reconcile after job change failed: {ex.Message}");
                }
            }
        }

#if QUARTZ4
        private bool IsShuttingDown()
            => _scheduler.Status == SchedulerStatus.ShuttingDown || _scheduler.Status == SchedulerStatus.Shutdown;
#else
        private bool IsShuttingDown() => _scheduler.IsShutdown;
#endif

#if QUARTZ4
        // Every ISchedulerListener member has a default in Quartz 4, and a callback without the
        // leading IScheduler parameter compiles but is never called.
        public QuartzTask SchedulerStarted(IScheduler scheduler, CancellationToken cancellationToken = default)
            => CronRadarReconciler.ReconcileAsync(_scheduler, _apiKey, cancellationToken);

        public QuartzTask JobAdded(IScheduler scheduler, IJobDetail jobDetail, CancellationToken cancellationToken = default)
            => ReconcileAfterChange();

        public QuartzTask JobDeleted(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken = default)
            => ReconcileAfterChange();
#else
        public QuartzTask SchedulerStarted(CancellationToken cancellationToken = default)
            => CronRadarReconciler.ReconcileAsync(_scheduler, _apiKey, cancellationToken);

        public QuartzTask JobAdded(IJobDetail jobDetail, CancellationToken cancellationToken = default)
            => ReconcileAfterChange();

        public QuartzTask JobDeleted(JobKey jobKey, CancellationToken cancellationToken = default)
            => ReconcileAfterChange();

        // Remaining members are not relevant to declaration.
        public QuartzTask JobScheduled(ITrigger trigger, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask JobUnscheduled(TriggerKey triggerKey, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask TriggerFinalized(ITrigger trigger, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask TriggerPaused(TriggerKey triggerKey, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask TriggersPaused(string? triggerGroup, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask TriggerResumed(TriggerKey triggerKey, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask TriggersResumed(string? triggerGroup, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask JobInterrupted(JobKey jobKey, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask JobPaused(JobKey jobKey, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask JobsPaused(string jobGroup, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask JobResumed(JobKey jobKey, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask JobsResumed(string jobGroup, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask SchedulerError(string msg, SchedulerException cause, CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask SchedulerInStandbyMode(CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask SchedulerStarting(CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask SchedulerShutdown(CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask SchedulerShuttingdown(CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
        public QuartzTask SchedulingDataCleared(CancellationToken cancellationToken = default) => QuartzTask.CompletedTask;
#endif
    }
}
