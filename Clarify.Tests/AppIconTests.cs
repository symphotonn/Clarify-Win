using System.Drawing;
using System.Resources;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class AppIconTests
{
    /// <summary>The tray loads the icon from the app's resources; it must be there, with the small
    /// sizes the tray uses at each display scaling and the large one for the taskbar and Start.</summary>
    [Fact]
    public void TheAppIcon_IsBuiltIn_WithSmallAndLargeSizes()
    {
        var assembly = typeof(App).Assembly;
        var resources = new ResourceManager(assembly.GetName().Name + ".g", assembly);
        using var stream = resources.GetStream("assets/clarify.ico");
        Assert.NotNull(stream);

        using var copy = new MemoryStream();
        stream!.CopyTo(copy);
        foreach (var size in new[] { 16, 20, 24, 32, 48 })
        {
            copy.Position = 0;
            using var icon = new Icon(copy, size, size);
            Assert.Equal(size, icon.Width);
        }

        // The 256 px image (Start, large taskbar, Explorer): .NET's Icon reads only up to 128, so
        // look for it in the file's directory, where a width of 0 means 256.
        var bytes = copy.ToArray();
        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.Contains(Enumerable.Range(0, count), i => bytes[6 + i * 16] == 0);
    }
}
