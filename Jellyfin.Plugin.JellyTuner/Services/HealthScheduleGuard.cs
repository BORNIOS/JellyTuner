using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.ScheduledTask;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.JellyTuner.Services;

/// <summary>
/// Keeps the channel health check scheduled. Jellyfin only applies a task's default triggers when it has no
/// saved trigger file; in production that file held an empty list, so the check never ran on its own and every
/// source added or edited since stayed unchecked ("–") while its channel was ON.
/// </summary>
public sealed class HealthScheduleGuard : IHostedService
{
    private const string HealthTaskKey = "JellyTunerChannelHealthCheck";
    private readonly ITaskManager _taskManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="HealthScheduleGuard"/> class.
    /// </summary>
    /// <param name="taskManager">Jellyfin task manager.</param>
    public HealthScheduleGuard(ITaskManager taskManager)
    {
        _taskManager = taskManager;
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Scheduled tasks are registered after hosted services start: look for the worker for a while.
        _ = Task.Run(
            async () =>
            {
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    if (TryRestore())
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);
                }
            },
            CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private bool TryRestore()
    {
        var worker = _taskManager.ScheduledTasks.FirstOrDefault(w => w.ScheduledTask.Key == HealthTaskKey);
        if (worker is null)
        {
            return false;
        }

        if (worker.Triggers.Count == 0)
        {
            worker.Triggers = worker.ScheduledTask.GetDefaultTriggers().ToArray();
            PluginLog.Warn("[HEALTH] La tarea de health check no tenía programación; se restauró el intervalo configurado (HealthCheckIntervalMinutes).");
        }

        return true;
    }
}
