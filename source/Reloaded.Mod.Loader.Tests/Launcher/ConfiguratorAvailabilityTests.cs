using System.Collections.Concurrent;
using System.Diagnostics;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Launcher.Lib.Commands.Mod;
using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Launcher;

public class ConfiguratorAvailabilityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "reloaded-configurator-" + Guid.NewGuid().ToString("N"));

    public ConfiguratorAvailabilityTests() => Directory.CreateDirectory(_directory);

    private ConfigureModCommand Command(Func<bool>? inspect = null) => new(
        new PathTuple<ModConfig>(Path.Combine(_directory, "ModConfig.json"), new ModConfig { ModId = "owned-test", ModDll = "fixture.dll" }),
        null, new PathTuple<ApplicationConfig>(Path.Combine(_directory, "AppConfig.json"), new ApplicationConfig()), inspect)
        { SynchronizationContext = new SynchronizationContext() };

    [Fact]
    public async Task MetadataFindsInheritedConfiguratorWithoutRunningItsConstructorOrHoldingTheFile()
    {
        var path = Path.Combine(_directory, "fixture.dll");
        File.Copy(typeof(ConfiguratorAvailabilityTests).Assembly.Location, path);
        var command = Command();
        Assert.False(command.CanExecute(null));
        Assert.True(await command.Availability);
        Assert.True(command.CanExecute(null));
        Assert.Equal(0, ConstructorCalls);
        File.Move(path, path + ".moved");
    }

    [Fact]
    public void AssemblyWithoutConfiguratorReturnsFalse() =>
        Assert.False(ConfiguratorAvailability.HasManagedConfigurator(typeof(ModConfig).Assembly.Location));

    [Fact]
    public async Task MissingAssemblyDisablesButton() => Assert.False(await Command().Availability);

    [Fact]
    public async Task InvalidAssemblyDisablesButton()
    {
        File.WriteAllText(Path.Combine(_directory, "fixture.dll"), "not an assembly");
        Assert.False(await Command().Availability);
    }

    [Theory]
    [InlineData("{\"Configurations\":[{\"FileName\":\"Config.json\",\"Properties\":[]}]}", true)]
    [InlineData("{", false)]
    public async Task NativeAvailabilityValidatesSchemaWithoutCreatingUserSettings(string schema, bool expected)
    {
        File.WriteAllText(Path.Combine(_directory, "ConfigSchema.json"), schema);
        var before = Directory.GetFileSystemEntries(_directory);
        Assert.Equal(expected, await Command().Availability);
        Assert.Equal(before, Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task SlowInspectionRunsOnceOffCallerAndPostsNotificationToOwner()
    {
        var calls = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new QueuedContext();
        var command = Command(() => { Interlocked.Increment(ref calls); entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); return true; });
        command.SynchronizationContext = owner;
        var notified = false;
        command.CanExecuteChanged += (_, _) => notified = true;
        var watch = Stopwatch.StartNew();
        Assert.False(command.CanExecute(null));
        var elapsed = watch.Elapsed.TotalMilliseconds;
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        try
        {
            for (var i = 0; i < 100; i++) Assert.False(command.CanExecute(null));
            Assert.False(notified);
        }
        finally { release.Set(); }
        Assert.True(await command.Availability);
        Assert.Equal(1, calls);
        Assert.False(notified);
        owner.Drain();
        Assert.True(notified);
        Console.WriteLine($"CONFIGURATOR caller_ms={elapsed:F4} inspections={calls}");
    }

    [Fact]
    public async Task InspectionFailuresDisableButtonAndDoNotEscape()
    {
        var command = Command(() => throw new InvalidOperationException("owned fixture"));
        Assert.False(await command.Availability);
        Assert.False(command.CanExecute(null));
    }

    [Fact]
    public async Task IndependentInspectionsHaveAFourWorkerLimit()
    {
        var active = 0;
        var peak = 0;
        using var release = new ManualResetEventSlim();
        using var entered = new CountdownEvent(4);
        var tasks = Enumerable.Range(0, 12).Select(_ => ConfiguratorAvailability.InspectAsync(() =>
        {
            var count = Interlocked.Increment(ref active);
            int previous;
            do { previous = Volatile.Read(ref peak); }
            while (count > previous && Interlocked.CompareExchange(ref peak, count, previous) != previous);
            if (entered.CurrentCount > 0) entered.Signal();
            release.Wait(TimeSpan.FromSeconds(10));
            Interlocked.Decrement(ref active);
            return true;
        })).ToArray();
        try { Assert.True(entered.Wait(TimeSpan.FromSeconds(10))); Assert.Equal(4, peak); }
        finally { release.Set(); }
        Assert.All(await Task.WhenAll(tasks), Assert.True);
        Assert.Equal(4, peak);
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));
        internal void Drain() { while (_queue.TryDequeue(out var action)) action(); }
    }

    public static int ConstructorCalls;
    public abstract class ConfiguratorBase : IConfiguratorV1
    {
        protected ConfiguratorBase() { Interlocked.Increment(ref ConstructorCalls); throw new InvalidOperationException("Metadata inspection must never instantiate me."); }
        public void SetModDirectory(string path) { }
        public IConfigurable[] GetConfigurations() => Array.Empty<IConfigurable>();
        public bool TryRunCustomConfiguration() => false;
    }
    public sealed class ConfiguratorFixture : ConfiguratorBase { }

    public void Dispose() => Directory.Delete(_directory, true);
}
