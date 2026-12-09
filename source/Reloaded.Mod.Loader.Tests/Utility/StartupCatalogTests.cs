using System.Collections.Concurrent;
using Reloaded.Mod.Launcher.Lib.Utility;
using Reloaded.Mod.Loader.IO;
using Reloaded.Mod.Loader.IO.Services;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class StartupCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-startup-tests-" + Guid.NewGuid().ToString("N"));
    private readonly LoaderConfig _config;
    public StartupCatalogTests()
    {
        _config = new LoaderConfig
        {
            ApplicationConfigDirectory = Path.Combine(_root, "Apps"),
            ModConfigDirectory = Path.Combine(_root, "Mods"),
            ModUserConfigDirectory = Path.Combine(_root, "Users")
        };
        Directory.CreateDirectory(_config.GetApplicationConfigDirectory());
        Directory.CreateDirectory(_config.GetModConfigDirectory());
        Directory.CreateDirectory(_config.GetModUserConfigDirectory());
        var modFolder = Path.Combine(_config.GetModConfigDirectory(), "valid"); Directory.CreateDirectory(modFolder);
        IConfig<ModConfig>.ToPath(new() { ModId = "owned.mod", ModDependencies = new[] { "missing.mod" } }, Path.Combine(modFolder, ModConfig.ConfigFileName));
    }
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task DiscoveryDoesNotBlockOwnerAndReturnsCompleteCatalog()
    {
        using var owner = new OwnerContext();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        AddMalformedConfig();
        void Observe(string path, Exception _)
        {
            if (!path.StartsWith(_root, StringComparison.Ordinal)) return;
            started.TrySetResult(Environment.CurrentManagedThreadId);
            release.Wait(TimeSpan.FromSeconds(8));
        }
        ConfigReadDiagnostics.ReadFailed += Observe;
        var task = StartupConfigServices.CreateAsync(_config, owner);
        try
        {
            var discoveryThread = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(owner.ThreadId, discoveryThread); Assert.False(task.IsCompleted);
            var heartbeat = false; owner.Send(_ => heartbeat = true, null); Assert.True(heartbeat);
        }
        finally { release.Set(); ConfigReadDiagnostics.ReadFailed -= Observe; }
        using var services = await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(services.Mods.GetSnapshot()); Assert.Single(services.Users.GetSnapshot());
        owner.Send(_ => Assert.Same(services.Mods.Items.Single(), services.Mods.ItemsById["owned.mod"]), null);
    }

    [Fact]
    public async Task CancellationDisposesPartialCatalog()
    {
        using var owner = new OwnerContext(); using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AddMalformedConfig();
        void Observe(string path, Exception _)
        {
            if (!path.StartsWith(_root, StringComparison.Ordinal)) return;
            started.TrySetResult(); release.Wait(TimeSpan.FromSeconds(8));
        }
        ConfigReadDiagnostics.ReadFailed += Observe;
        var task = StartupConfigServices.CreateAsync(_config, owner, cancel.Token);
        try { await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel(); }
        finally { release.Set(); ConfigReadDiagnostics.ReadFailed -= Observe; }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(Directory.GetFiles(_config.GetModUserConfigDirectory(), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task PreCancellationStartsNoDiscovery()
    {
        using var owner = new OwnerContext(); using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartupConfigServices.CreateAsync(_config, owner, cancel.Token));
        Assert.Empty(Directory.GetFiles(_config.GetModUserConfigDirectory(), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void ExplicitSnapshotDependencyCheckAvoidsRedundantRefresh()
    {
        using var owner = new OwnerContext(); using var service = new CountingModService(_config, owner);
        Assert.Equal(0, service.Refreshes);
        Assert.False(service.GetMissingDependenciesFromSnapshot(Array.Empty<ModConfig>()).AllAvailable);
        Assert.Equal(0, service.Refreshes);
        Assert.False(service.GetMissingDependencies(Array.Empty<ModConfig>()).AllAvailable);
        Assert.Equal(1, service.Refreshes);
    }

    private void AddMalformedConfig()
    {
        var folder = Path.Combine(_config.GetModConfigDirectory(), "bad"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ModConfig.ConfigFileName), "{");
    }
    private sealed class CountingModService : ModConfigService
    {
        public int Refreshes;
        public CountingModService(LoaderConfig config, SynchronizationContext owner) : base(config, owner) { }
        public override void ForceRefresh() { Refreshes++; base.ForceRefresh(); }
    }
    private sealed class OwnerContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;
        public int ThreadId => _thread.ManagedThreadId;
        public OwnerContext()
        {
            _thread = new Thread(() => { SetSynchronizationContext(this); foreach (var action in _queue.GetConsumingEnumerable()) action(); }) { IsBackground = true };
            _thread.Start();
        }
        public override void Post(SendOrPostCallback callback, object? state) => _queue.Add(() => callback(state));
        public override void Send(SendOrPostCallback callback, object? state)
        {
            if (Environment.CurrentManagedThreadId == ThreadId) { callback(state); return; }
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ => { try { callback(state); done.SetResult(); } catch (Exception error) { done.SetException(error); } }, null);
            done.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }
        public void Dispose() { _queue.CompleteAdding(); Assert.True(_thread.Join(5000)); _queue.Dispose(); }
    }
}
