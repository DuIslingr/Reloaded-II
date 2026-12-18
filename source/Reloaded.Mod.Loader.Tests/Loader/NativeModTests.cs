using System.ComponentModel;
using System.Text;

namespace Reloaded.Mod.Loader.Tests.Loader;

public class NativeModTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"reloaded-native-{Guid.NewGuid():N}");

    public NativeModTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        NativeMod.SetDllDirectoryW(null);
        Directory.Delete(_directory, true);
    }

    [Fact]
    public void Restores_The_Dll_Directory_Set_By_The_Game()
    {
        // Arrange
        Assert.True(NativeMod.SetDllDirectoryW(_directory));

        // Act: any DLL will do; this one has no mod exports.
        _ = new NativeMod(Path.Combine(System.Environment.SystemDirectory, "version.dll"));

        // Assert
        var builder = new StringBuilder(1024);
        var length  = NativeMod.GetDllDirectoryW(builder.Capacity, builder);
        Assert.True(length > 0, "The DLL directory was cleared.");
        Assert.Equal(_directory, builder.ToString());
    }

    [Fact]
    public void Throws_When_The_Dll_Cannot_Be_Loaded()
    {
        // Arrange: a file that exists but is not a DLL.
        var path = Path.Combine(_directory, "NotADll.dll");
        File.WriteAllText(path, "not a PE file");

        // Act + Assert
        Assert.Throws<Win32Exception>(() => new NativeMod(path));
    }
}
