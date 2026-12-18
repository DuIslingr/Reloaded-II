namespace Reloaded.Mod.Loader.Tests.Loader;

public class LnlServerHost : IAsyncLifetime, IDisposable
{
    private static Random _random = new Random();
    private Mod.Loader.Loader _loader;
    private TestEnvironmoent _testEnvironment;
    private LiteNetLibServer _host;
    private LiteNetLibClient _client;
    private const int RequestTimeout = 20000;
    private int _disposed;

    public LnlServerHost()
    {
        try
        {
            _testEnvironment = new TestEnvironmoent();

            _loader = new Mod.Loader.Loader(true);
            _loader.LoadForAppConfig(Mod.Loader.Loader.FindThisApplication(_loader.LoaderConfig, out _));

            _host = LiteNetLibServer.Create(_loader.Logger, _loader.Manager.LoaderApi, new Utils.Server.Configuration.Config());
            _client = new LiteNetLibClient(IPAddress.Loopback, "", _host.Host.Manager.LocalPort, tryReconnectOnConnectionLoss: false);
        }
        catch { Dispose(); throw; }
    }

    public async Task InitializeAsync()
    {
        // Connect is asynchronous; requests must not race its handshake.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!_client.IsConnected && watch.ElapsedMilliseconds < 5000) await Task.Delay(10);
        Assert.True(_client.IsConnected, $"Owned loopback fixture did not connect to port {_host.Host.Manager.LocalPort} within five seconds.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _client?.Host.Dispose();
        _host?.Dispose();
        _loader?.Dispose();
        _testEnvironment?.Dispose();
    }

    public Task DisposeAsync() { Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Reconnects_To_The_Port_Given_On_Reconnect()
    {
        // Arrange: a client connected to one server, told to reconnect to another.
        var config = new Utils.Server.Configuration.Config();
        var first  = LiteNetLibServer.Create(_loader.Logger, _loader.Manager.LoaderApi, config);
        var second = LiteNetLibServer.Create(_loader.Logger, _loader.Manager.LoaderApi, config);
        var firstDisposed = false;
        var client = new LiteNetLibClient(IPAddress.Loopback, "", first.Host.Manager.LocalPort, tryReconnectOnConnectionLoss: true);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!client.IsConnected && watch.ElapsedMilliseconds < 5000) await Task.Delay(10);
            Assert.True(client.IsConnected);

            var outcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.OverrideDetailsOnReconnect += () => (null, second.Host.Manager.LocalPort);
            client.OnConnected += _ => outcome.TrySetResult(true);
            client.OnConnectionLost += _ => outcome.TrySetResult(false);

            // Act
            first.Dispose();
            firstDisposed = true;

            // Assert
            var completed = await Task.WhenAny(outcome.Task, Task.Delay(15000));
            Assert.True(completed == outcome.Task, "Client neither reconnected nor reported the connection as lost.");
            Assert.True(outcome.Task.Result, "Client gave up instead of reconnecting to the new port.");
        }
        finally
        {
            client.Host.Dispose();
            if (!firstDisposed)
                first.Dispose();
            second.Dispose();
        }
    }

    [Fact]
    public async Task LoadedModsCount()
    {
        var  response = await _client.GetLoadedModsAsync(RequestTimeout);
        Assert.True(response.IsSecond, response.IsFirst ? response.First.Message + "\n" + response.First.StackTrace : "Expected loaded-mod response.");

        int loadedMods = _loader.Manager.GetLoadedMods().Length;
        Assert.Equal(loadedMods, response.Second.Mods.Length);
    }

    [Fact]
    public async Task AssertLoadedMods()
    {
        var response = await _client.GetLoadedModsAsync();

        ModInstance[] localLoadedMods = _loader.Manager.GetLoadedMods();
        var remoteLoadedMods = response.Second.Mods;

        bool Equals(ModInstance instance, ServerModInfo info)
        {
            return instance.State == info.State &&
                   instance.ModConfig.ModId == info.ModId &&
                   instance.CanSuspend == info.CanSuspend &&
                   instance.CanUnload == info.CanUnload;
        }

        foreach (var remoteLoadedMod in remoteLoadedMods)
            Assert.Contains(localLoadedMods, instance => Equals(instance, remoteLoadedMod));
    }

    [Fact]
    public async Task LoadMod()
    { 
        await _client.LoadModAsync(_testEnvironment.TestModConfigC.ModId, RequestTimeout);

        // Should be loaded last.
        var loadedMods = _loader.Manager.GetLoadedMods();
        var testModC = (ITestHelper) loadedMods.First(x => x.ModConfig.ModId == _testEnvironment.TestModConfigC.ModId).Mod;
        Assert.Equal(_testEnvironment.TestModConfigC.ModId, testModC.MyId);

        // Check state consistency
        Assert.Equal(ModState.Running, loadedMods.First(x => x.ModConfig.ModId == _testEnvironment.TestModConfigC.ModId).State);
    }

    [Fact]
    public async Task LoadDuplicateMod()
    {
        bool receivedException = false;
        _client.OnReceiveException += response => { receivedException = true; };

        var loadDuplicate = await _client.LoadModAsync(_testEnvironment.TestModConfigA.ModId, RequestTimeout);
            
        Assert.True(loadDuplicate.IsFirst);
        Assert.True(loadDuplicate.First.IsException());
        Assert.True(receivedException);
    }

    [Fact]
    public async Task UnloadMod()
    {
        await _client.UnloadModAsync(_testEnvironment.TestModConfigB.ModId, RequestTimeout);

        // Should be loaded last.
        var loadedMods        = _loader.Manager.GetLoadedMods();
        ModInstance configB   = loadedMods.FirstOrDefault(x => x.ModConfig.ModId == _testEnvironment.TestModConfigB.ModId);

        Assert.Null(configB);
    }

    [Fact]
    public async Task SuspendMod()
    {
        await _client.SuspendModAsync(_testEnvironment.TestModConfigB.ModId, RequestTimeout);

        // Get instance for B
        var loadedMods = _loader.Manager.GetLoadedMods();
        ModInstance configB = loadedMods.FirstOrDefault(x => x.ModConfig.ModId == _testEnvironment.TestModConfigB.ModId);

        Assert.Equal(ModState.Suspended, configB.State);
    }

    [Fact]
    public async Task SuspendAndResumeMod()
    {
        // Suspend first.
        await SuspendMod();

        // Now resume.
        await _client.ResumeModAsync(_testEnvironment.TestModConfigB.ModId, RequestTimeout);

        // Get instance for B
        var loadedMods      = _loader.Manager.GetLoadedMods();
        ModInstance configB = loadedMods.FirstOrDefault(x => x.ModConfig.ModId == _testEnvironment.TestModConfigB.ModId);

        Assert.Equal(ModState.Running, configB.State);
    }

    [Fact]
    public async Task Request_Fails_Instead_Of_Waiting_When_Every_Key_Is_Pending()
    {
        Action<object> pending = _ => { };
        for (int x = 0; x <= ushort.MaxValue; x++)
            _client.GetValueCallback.TryAdd((ushort)x, pending);

        try
        {
            var request = _client.GetLoadedModsAsync(RequestTimeout);
            Assert.True(request.IsCompleted);

            var result = await request;
            Assert.True(result.IsFirst);
            Assert.True(result.First.IsException());
            Assert.Equal(ushort.MaxValue + 1, _client.GetValueCallback.Count);
        }
        finally
        {
            _client.GetValueCallback.Clear();
        }
    }
}
