namespace Reloaded.AutoIndexBuilder.Services;

/// <summary>
/// Service that maintains a queue of items to build, and builds them, reporting back.
/// </summary>
public class IndexBuilderService : IJob
{
    private const string JobSourceEntryKey = "source";

    private static SemaphoreSlim _blockConcurrencySema = new SemaphoreSlim(1);
    private static IndexBuilderService _instance = null!;
    private readonly Settings _settings;
    private readonly Logger _logger;
    private readonly Stats _stats;
    private readonly GitPusherService _gitPusherService;
    private readonly IMediator _mediator;
    private readonly IScheduler _scheduler;
    private readonly IServiceProvider _diContainer;

    // For quartz.
#pragma warning disable CS8618
    public IndexBuilderService() { }
#pragma warning restore CS8618

    public IndexBuilderService(Settings settings, Logger logger, Stats stats, GitPusherService gitPusherService, IMediator mediator, ISchedulerFactory schedulerFactory, IServiceProvider diContainer)
    {
        _instance = this;
        _settings = settings;
        _logger = logger;
        _stats = stats;
        _gitPusherService = gitPusherService;
        _mediator = mediator;
        _diContainer = diContainer;
        _scheduler = Task.Run(() => schedulerFactory.GetScheduler()).GetAwaiter().GetResult();
        _scheduler.Start();
    }

    /// <summary>
    /// Causes all scheduled tasks to run immediately.
    /// </summary>
    public async Task ForceRunAsync()
    {
        var keys = await _scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup());
        foreach (var key in keys)
            await _scheduler.TriggerJob(key);
    }

    /// <summary>
    /// Called after Discord is ready.
    /// </summary>
    public async Task InitAsync()
    {
        List<SourceEntry> sources;
        lock (_settings.Sources)
            sources = _settings.Sources.ToList();

        foreach (var source in sources)
        {
            if (!source.Enabled)
                continue;

            await ScheduleSource(source);
        }

        // A removal whose index wasn't published before the bot stopped.
        List<string> pending;
        lock (_settings.Sources)
            pending = _settings.PendingRemovals.ToList();

        if (pending.Count > 0)
        {
            try
            {
                await PublishRemovalsAsync($"Removed {string.Join(", ", pending)}");
            }
            catch (Exception e)
            {
                _logger.Error(e, "Failed to publish the index without removed sources {Sources}", pending);
            }
        }
    }

    /// <summary>
    /// Adds a source to the schedule, runs it immediately.
    /// </summary>
    public async Task ScheduleSource(SourceEntry source)
    {
        var jobData = new JobDataMap();
        jobData[JobSourceEntryKey] = source;

        var job = JobBuilder.Create<IndexBuilderService>()
            .WithIdentity(source.FriendlyName)
            .UsingJobData(jobData)
            .Build();

        var trigger = TriggerBuilder.Create()
            .WithIdentity(source.FriendlyName)
            .StartNow()
            .WithSimpleSchedule(x => x
                .WithIntervalInMinutes(source.MinutesBetweenRefresh)
                .RepeatForever())
            .Build();

        await _scheduler.ScheduleJob(job, trigger);
    }

    /// <summary>
    /// Removes a source from the scheduler without touching the published index.
    /// </summary>
    public Task UnscheduleSourceAsync(SourceEntry source) => _scheduler.DeleteJob(JobKey.Create(source.FriendlyName));

    /// <summary>
    /// Removes a source from the scheduler, then removes its packages from the index and publishes it.
    /// Remove the source from <see cref="Settings.Sources"/> (and add it to <see cref="Settings.PendingRemovals"/>) before calling this.
    /// </summary>
    public async Task RemoveSourceAsync(string friendlyName)
    {
        await _scheduler.DeleteJob(JobKey.Create(friendlyName));
        await PublishRemovalsAsync($"Removed {friendlyName}");
    }

    /// <summary>
    /// Removes the packages of sources that are no longer in <see cref="Settings.Sources"/> from the index, publishes it,
    /// then clears the <see cref="Settings.PendingRemovals"/> this covered.
    /// </summary>
    public async Task PublishRemovalsAsync(string commitMessage)
    {
        // Builds of the remaining sources clean up the index too, but if this was the last source there are none.
        await _blockConcurrencySema.WaitAsync();
        try
        {
            _gitPusherService.ResetToRemote();
            var indexApi = new IndexApi(_settings.GitRepoPath);
            var index    = await indexApi.GetOrCreateLocalIndexAsync();
            var removed  = await RemoveUnconfiguredSourcesAsync(index);
            _gitPusherService.Push(commitMessage);
            await _settings.ClearPendingRemovalsAsync(removed);
        }
        finally
        {
            _blockConcurrencySema.Release();
        }
    }

    /// <summary>
    /// Removes the packages of sources that are not configured from the index on disk.
    /// Returns the <see cref="Settings.PendingRemovals"/> this covers; clear them once the index is published.
    /// </summary>
    private async Task<List<string>> RemoveUnconfiguredSourcesAsync(Mod.Loader.Update.Index.Structures.Index index)
    {
        var cleanupBuilder = new IndexBuilder();
        List<string> removed;
        lock (_settings.Sources)
        {
            cleanupBuilder.Sources.AddRange(_settings.Sources);
            removed = _settings.PendingRemovals.ToList();
        }

        cleanupBuilder.RemoveNotInBuilder(index);
        await cleanupBuilder.WriteToDiskAsync(index);

        // The combined package and dependency lists still contain the removed sources' packages;
        // rebuild them from the sources that remain (empty lists if there are none).
        var allPackages = await index.GetPackagesFromAllSourcesAsync();
        allPackages.SortByIdAndThenName();
        await cleanupBuilder.WriteToDiskAsync(index.BaseUrl, allPackages, Routes.AllPackages);
        allPackages.RemoveNonDependencyInfo();
        await cleanupBuilder.WriteToDiskAsync(index.BaseUrl, allPackages, Routes.AllDependencies);
        return removed;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        await _blockConcurrencySema.WaitAsync();
        try
        {
            await _instance.ExecuteInternal(context);
        }
        finally
        {
            _blockConcurrencySema.Release();
        }
    }

    private async Task ExecuteInternal(IJobExecutionContext context)
    {
        // Pull from Git
        _gitPusherService.ResetToRemote();

        // Build
        var watch = Stopwatch.StartNew();
        var source = (SourceEntry)context.MergedJobDataMap[JobSourceEntryKey];

        // Create Index
        var builder  = new IndexBuilder();
        builder.Sources.Add(source);

        // Update Index
        var indexApi = new IndexApi(_settings.GitRepoPath);
        var index    = await indexApi.GetOrCreateLocalIndexAsync();
        index = await builder.UpdateAsync(index);

        // Delete Unused
        var removed = await RemoveUnconfiguredSourcesAsync(index);

        // Update Stats
        _stats.TotalBuilds += 1;
        _stats.BuildsSinceStarted += 1;
        await _stats.WriteAsync();

        // Notify others.
        await _mediator.Publish(new BuildFinishedNotification()
        {
            Entry = source,
            Runtime = watch.Elapsed,
        });

        // Push to git.
        _gitPusherService.Push(source.FriendlyName);
        await _settings.ClearPendingRemovalsAsync(removed);
    }
}