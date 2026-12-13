using System.Drawing;
using Reloaded.Mod.Loader.Logging;
using Reloaded.Mod.Loader.Logging.Interfaces;

namespace Reloaded.Mod.Loader.Tests.Loader;

public class LoggingTests : IDisposable
{
    private readonly string _logDirectory = Path.Combine(Path.GetTempPath(), $"reloaded-log-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_logDirectory))
            Directory.Delete(_logDirectory, true);
    }

    [Fact]
    public void LogWriter_Dispose_Writes_Buffered_Lines_And_Pending_Text()
    {
        // Arrange
        var logger = new Logger();
        var writer = new LogWriter(logger, _logDirectory);

        // Act: no explicit Flush, and the last text has no line ending.
        logger.WriteLine("complete line");
        logger.Write("partial text");
        writer.Dispose();

        // Assert
        var contents = File.ReadAllText(writer.FlushPath);
        Assert.Contains("complete line", contents);
        Assert.Contains("partial text", contents);
    }

    [Fact]
    public void LogWriter_Flush_After_Dispose_Does_Not_Throw()
    {
        // Arrange
        var logger = new Logger();
        var writer = new LogWriter(logger, _logDirectory);
        writer.Dispose();

        // Act + Assert: e.g. the exit hook saving the log after the crash handler closed it.
        writer.Flush();
        writer.Dispose();
    }

    [Fact]
    public void Console_Init_Wait_Returns_When_Console_Setup_Fails()
    {
        // Arrange: a console whose setup throws.
        var logger = new Logger();
        var proxy  = new Mock<IConsoleProxy>();
        proxy.Setup(x => x.SetBackColor(It.IsAny<Color>())).Throws(new IOException("No console."));
        proxy.Setup(x => x.Clear()).Throws(new IOException("No console."));
        var console = new Reloaded.Mod.Loader.Logging.Console(true, logger, proxy.Object);

        // Act
        var wait = Task.Run(() => console.WaitForConsoleInit());

        // Assert
        Assert.True(wait.Wait(TimeSpan.FromSeconds(10)), "WaitForConsoleInit kept waiting after console setup failed.");
        Assert.False(console.IsReady);
        logger.WriteLine("Logging still works without a console.");
    }
}
