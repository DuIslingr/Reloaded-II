namespace Reloaded.Mod.Loader.Tests.Loader;

public class LoaderApiTests : IDisposable
{
    private static Random _random = new Random();
    private Mod.Loader.Loader _loader;
    private TestEnvironmoent _testEnvironmoent;

    public LoaderApiTests()
    {
        _testEnvironmoent = new TestEnvironmoent();

        _loader = new Mod.Loader.Loader(true);
        _loader.LoadForAppConfig(Mod.Loader.Loader.FindThisApplication(_loader.LoaderConfig, out _));
    }

    public void Dispose()
    {
        _testEnvironmoent?.Dispose();
        _loader?.Dispose();
    }

    [Fact]
    public void ModifyController()
    {
        // This also tests object sharing between load contexts.
        var testModBInstance = _loader.Manager.GetLoadedMods().First(x => x.ModConfig.ModId == _testEnvironmoent.TestModConfigB.ModId);
        var testModAInstance = _loader.Manager.GetLoadedMods().First(x => x.ModConfig.ModId == _testEnvironmoent.TestModConfigA.ModId);

        var testModB = (ITestModB)testModBInstance.Mod;
        var testModA = (ITestModA)testModAInstance.Mod;

        // Ask Mod B to modify controller from Mod A
        int random = _random.Next(0, int.MaxValue); // Note: Value in controller is initialized negative.
        testModB.ModifyControllerValueFromTestModA(random);

        int newValue = testModA.GetControllerValue();
        Assert.Equal(random, newValue);
    }

    [Fact]
    public void RemoveController()
    {
        _loader.Manager.LoaderApi.RemoveController<IController>();
        Assert.Null(_loader.Manager.LoaderApi.GetController<IController>());
    }

    [Fact]
    public void AutoDisposeController()
    {
        _loader.UnloadMod(_testEnvironmoent.TestModConfigA.ModId);
        Assert.Null(_loader.Manager.LoaderApi.GetController<IController>());
    }

    [Fact]
    public void UsePlugin()
    {
        var testModB = (ITestModB)_loader.Manager.GetLoadedMods().First(x => x.ModConfig.ModId == _testEnvironmoent.TestModConfigB.ModId).Mod;
        int random = _random.Next(0, int.MaxValue / 2);

        int expected = random * 2;
        int actual = testModB.UsePluginFromTestModA(random);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void AutoDisposePlugin()
    {
        // Get Mod B
        var testModB = (ITestModB)_loader.Manager.GetLoadedMods().First(x => x.ModConfig.ModId == _testEnvironmoent.TestModConfigB.ModId).Mod;

        // Unload Mod A
        _loader.UnloadMod(_testEnvironmoent.TestModConfigA.ModId);

        // Weak reference in TestModB (Plugin from TestModA) should be invalid now.
        Assert.Throws<NullReferenceException>(() => testModB.UsePluginFromTestModA(0));
    }

    [Fact]
    public void RepeatedInterfaceDiscoveryCreatesFreshInstances()
    {
        var first = _loader.Manager.LoaderApi.MakeInterfaces<ITestModAPlugin>();
        var second = _loader.Manager.LoaderApi.MakeInterfaces<ITestModAPlugin>();
        Assert.NotEmpty(first);
        Assert.Equal(first.Length, second.Length);
        for (var i = 0; i < first.Length; i++)
        {
            Assert.True(first[i].TryGetTarget(out var a));
            Assert.True(second[i].TryGetTarget(out var b));
            Assert.NotSame(a, b);
        }
    }

    [Fact]
    public void RepeatedInterfaceDiscoveryDoesNotRetainUnloadedPlugins()
    {
        var first = _loader.Manager.LoaderApi.MakeInterfaces<ITestModAPlugin>();
        var second = _loader.Manager.LoaderApi.MakeInterfaces<ITestModAPlugin>();
        Assert.NotEmpty(first);
        _loader.UnloadMod(_testEnvironmoent.TestModConfigA.ModId);
        Assert.All(first.Concat(second), reference => Assert.False(reference.TryGetTarget(out _)));
    }

    [Fact]
    public void InterfaceDiscoveryWhileAModUnloadsSkipsThatMod()
    {
        var api = _loader.Manager.LoaderApi;
        WeakReference<ITestModAPlugin>[] discovered = null;
        Action<Reloaded.Mod.Interfaces.Internal.IModV1, Reloaded.Mod.Interfaces.Internal.IModConfigV1> discover = (_, config) =>
        {
            if (config.ModId == _testEnvironmoent.TestModConfigA.ModId)
                discovered = api.MakeInterfaces<ITestModAPlugin>();
        };

        api.ModUnloading += discover;
        try { _loader.UnloadMod(_testEnvironmoent.TestModConfigA.ModId); }
        finally { api.ModUnloading -= discover; }

        Assert.NotNull(discovered);
        Assert.Empty(discovered);
    }

    [Fact]
    public void GetController_Skips_A_Controller_That_Is_Not_The_Requested_Type()
    {
        // Arrange: a controller registered under an interface.
        var api   = _loader.Manager.LoaderApi;
        var owner = _loader.Manager.GetLoadedMods().First(x => x.ModConfig.ModId == _testEnvironmoent.TestModConfigA.ModId).Mod;
        var controller = new SampleControllerA();
        api.AddOrReplaceController<ISampleController>(owner, controller);

        // Act + Assert: another implementation of the interface is not this controller.
        Assert.Null(api.GetController<SampleControllerB>());
        Assert.True(api.GetController<SampleControllerA>().TryGetTarget(out var found));
        Assert.Same(controller, found);
    }

    public interface ISampleController { }
    public class SampleControllerA : ISampleController { }
    public class SampleControllerB : ISampleController { }
}
