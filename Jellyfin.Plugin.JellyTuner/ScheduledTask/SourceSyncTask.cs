using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyTuner.ScheduledTask;

/// <summary>
/// Sincroniza la guía EPG local: descarga las fuentes XMLTV, filtra por tvg-id de los canales,
/// enriquece con TMDB y escribe el archivo de guía fusionado (epg.xml) que Jellyfin consume como
/// proveedor XMLTV. Cadencia pesada (horas, default 24). Tras un sync exitoso encola el
/// "Refresh Guide" de Jellyfin para que re-importe la guía.
/// </summary>
public sealed class SourceSyncTask : IScheduledTask
{
    private readonly ILogger<SourceSyncTask> _logger;
    private readonly ITaskManager _taskManager;
    private readonly IServerConfigurationManager _serverConfig;

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceSyncTask"/> class.
    /// </summary>
    /// <param name="logger">Logger instance.</param>
    /// <param name="taskManager">Jellyfin task manager used to queue guide refreshes.</param>
    /// <param name="serverConfig">Server configuration (its UI language names the task).</param>
    public SourceSyncTask(
        ILogger<SourceSyncTask> logger,
        ITaskManager taskManager,
        IServerConfigurationManager serverConfig)
    {
        _logger = logger;
        _taskManager = taskManager;
        _serverConfig = serverConfig;
    }

    /// <inheritdoc/>
    public string Name => Plugin.IsSpanish(_serverConfig) ? "JellyTuner: Sincronizar EPG" : "JellyTuner: Sync EPG";

    /// <inheritdoc/>
    public string Description => Plugin.IsSpanish(_serverConfig)
        ? "Descarga las fuentes de guía, las filtra a tus canales y regenera la guía local (epg.xml)."
        : "Downloads the guide sources, filters them to your channels and rebuilds the local guide (epg.xml).";

    /// <inheritdoc/>
    public string Category => "JellyTuner";

    /// <inheritdoc/>
    public string Key => "JellyTunerSourceSync";

    /// <inheritdoc/>
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            _logger.LogWarning("[JellyTuner] SourceSyncTask: plugin not available.");
            return;
        }

        var sources = plugin.Configuration.Channels;
        if (sources.Count == 0)
        {
            _logger.LogInformation("[JellyTuner] SourceSyncTask: no sources configured, skipping.");
            progress.Report(100);
            return;
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("[JellyTuner] SourceSyncTask: processing {Count} channel(s).", sources.Count);
        }

        progress.Report(0);

        // ── EPG local + enriquecimiento TMDB ────────────────────────────────
        // Descarga las fuentes XMLTV, filtra por tvg-id de los canales, enriquece con TMDB
        // (si hay clave) y escribe la guía local fusionada que el plugin sirve a Jellyfin.
        if (plugin.Configuration.EpgSources?.Any(s => s.IsEnabled) == true)
        {
            _logger.LogInformation("[JellyTuner] SourceSyncTask: syncing local EPG guide.");
            bool synced = false;
            try
            {
                var epgResult = await plugin.EpgFilter.SyncLocalGuideAsync(cancellationToken).ConfigureAwait(false);

                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation(
                        "[JellyTuner] SourceSyncTask: EPG sync done. success={Success}, sources={Sources}, programmes={Programmes}",
                        epgResult.Success,
                        epgResult.Sources.Count,
                        epgResult.Sources.Sum(s => s.ProgrammesKept));
                }

                synced = epgResult.Success;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("[JellyTuner] SourceSyncTask: EPG sync cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[JellyTuner] SourceSyncTask: EPG sync failed.");
            }

            if (synced)
            {
                try
                {
                    plugin.SaveConfiguration();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[JellyTuner] SourceSyncTask: no se pudo guardar configuración tras el sync.");
                }

                if (plugin.Configuration.AutoRefreshGuideOnChange)
                {
                    PluginLog.Info("[JellyTuner] SourceSyncTask: EPG actualizada; encolando Refresh Guide de Jellyfin.");
                    GuideRefresh.Queue(_taskManager);
                }
            }
        }
        else
        {
            _logger.LogDebug("[JellyTuner] SourceSyncTask: no EPG sources enabled, skipping guide sync.");
        }

        progress.Report(100);
    }

    /// <inheritdoc/>
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        var hours = Plugin.Instance?.Configuration.SourceSyncIntervalHours ?? 24;
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(hours).Ticks
            }
        ];
    }
}
