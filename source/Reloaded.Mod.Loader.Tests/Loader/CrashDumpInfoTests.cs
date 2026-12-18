using Reloaded.Mod.Loader.Logging.Structs;
using Reloaded.Mod.Loader.Utilities.Native;

namespace Reloaded.Mod.Loader.Tests.Loader;

public class CrashDumpInfoTests
{
    [Fact]
    public unsafe void Is_Created_Before_The_Loader_Finishes_Initializing()
    {
        // Arrange: a loader that has not loaded an application yet.
        var loader = new Mod.Loader.Loader(true);
        try
        {
            var record = new Kernel32.EXCEPTION_RECORD { ExceptionAddress = (UIntPtr)0x1234 };
            var pointers = new Kernel32.EXCEPTION_POINTERS { ExceptionRecord = &record };

            // Act
            var info = new CrashDumpInfo(loader, &pointers);

            // Assert
            Assert.Empty(info.EnabledMods);
            Assert.Empty(info.RunningMods);
            Assert.Equal("1234", info.CrashAddress);
        }
        finally
        {
            loader.Dispose();
        }
    }
}
