using Reloaded.Utils.Server;
using Reloaded.Utils.Server.Configuration;
using Reloaded.Mod.Interfaces;
using ServerConfig = Reloaded.Utils.Server.Configuration.Config;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class ExternalServerPasswordTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    public void ExternalListenerRemainsStoppedWhenPasswordIsMissing(string password)
    {
        var config = new ServerConfig();
        config.LiteNetLibConfig.AllowExternalConnections = true;
        config.LiteNetLibConfig.Password = password;
        using var server = LiteNetLibServer.Create(new Mock<ILogger>().Object, null, config);
        Assert.False(server.Host.Manager.IsRunning);
    }

    [Fact]
    public void LoopbackAndDisabledListenersPreserveTheirPasswordDefaults()
    {
        new LiteNetLibConfig().ValidateListenerOptions();
        new LiteNetLibConfig { Enable = false, AllowExternalConnections = true }.ValidateListenerOptions();
        new LiteNetLibConfig { AllowExternalConnections = true, Password = "owned-test-key" }.ValidateListenerOptions();
    }

    [Fact]
    public void InvalidExternalRestartStopsTheExistingLoopbackListener()
    {
        using var server = LiteNetLibServer.Create(new Mock<ILogger>().Object, null, new ServerConfig());
        Assert.True(server.Host.Manager.IsRunning);
        var invalid = new ServerConfig();
        invalid.LiteNetLibConfig.AllowExternalConnections = true;
        server.RestartWithConfig(invalid);
        Assert.False(server.Host.Manager.IsRunning);
    }
}
