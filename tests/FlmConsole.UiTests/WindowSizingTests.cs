using System.Windows;
using FlmConsole.App.Controls;
using System.Windows.Controls;

namespace FlmConsole.UiTests;

/// <summary>
/// The startup-size policy: it must fit the work area at any DPI, restore a
/// still-valid saved size, and discard one saved on a larger display.
/// </summary>
public class WindowSizingTests
{
    // The developer machine reports 1280x752 DIPs with 200% scaling; that is
    // exactly the case where the old 1240x820 default fell off the screen.
    private static readonly Size LaptopWorkArea = new(1280, 752);

    [Fact]
    public void Default_FitsNormalDesktop()
    {
        var size = WindowSizing.Resolve(LaptopWorkArea, null);

        Assert.Equal(new Size(1100, 720), size);
    }

    [Fact]
    public void SavedSize_IsRestoredWhenItStillFits()
    {
        var saved = new Size(1000, 700);

        var size = WindowSizing.Resolve(LaptopWorkArea, saved);

        Assert.Equal(saved, size);
    }

    [Fact]
    public void SavedSize_LargerThanScreen_FallsBackToDefault()
    {
        // This is the old default; a user upgrading must not open it again.
        var old = new Size(1240, 820);

        var size = WindowSizing.Resolve(LaptopWorkArea, old);

        Assert.Equal(WindowSizing.DefaultSize, size);
        Assert.True(size.Width <= LaptopWorkArea.Width);
        Assert.True(size.Height <= LaptopWorkArea.Height);
    }

    [Fact]
    public void TinyScreen_ShrinksProportionallyInsideWorkArea()
    {
        var workArea = new Size(1024, 600);

        var size = WindowSizing.Resolve(workArea, null);

        Assert.True(size.Width <= workArea.Width);
        Assert.True(size.Height <= workArea.Height);
        Assert.True(size.Width < WindowSizing.DefaultSize.Width);
        Assert.Equal(
            WindowSizing.DefaultSize.Width / WindowSizing.DefaultSize.Height,
            size.Width / size.Height,
            precision: 2);
    }

    [Fact]
    public void VerySmallScreen_StillReturnsUsableSize()
    {
        var workArea = new Size(800, 600);

        var size = WindowSizing.Resolve(workArea, null);

        Assert.True(size.Width > 0);
        Assert.True(size.Height > 0);
        Assert.True(size.Width <= workArea.Width);
        Assert.True(size.Height <= workArea.Height);
    }

    [Fact]
    public void SavedSize_BelowDesignMinimum_FallsBackToDefault()
    {
        // A corrupt/hand-edited settings.json with a 200x150 window must not
        // open a tiny unusable window or lower MinWidth to match it.
        var size = WindowSizing.Resolve(LaptopWorkArea, new Size(200, 150));

        Assert.Equal(WindowSizing.DefaultSize, size);
    }

    [Fact]
    public void SavedSize_JustBelowDesignMinimum_FallsBackToDefault()
    {
        var size = WindowSizing.Resolve(LaptopWorkArea, new Size(899, 600));

        Assert.Equal(WindowSizing.DefaultSize, size);
    }

    [Fact]
    public void SavedSize_WithNaN_FallsBackToDefault()
    {
        var size = WindowSizing.Resolve(LaptopWorkArea, new Size(double.NaN, 700));

        Assert.Equal(WindowSizing.DefaultSize, size);
    }

    [Fact]
    public void SavedSize_BelowMinimumOnTinyScreen_StillFitsWorkArea()
    {
        var workArea = new Size(800, 600);
        var size = WindowSizing.Resolve(workArea, new Size(400, 300));

        Assert.NotEqual(new Size(400, 300), size);
        Assert.True(size.Width > 0 && size.Height > 0);
        Assert.True(size.Width <= workArea.Width);
        Assert.True(size.Height <= workArea.Height);
    }

    [Fact]
    public void Apply_PlacesRealWindowInsideCurrentWorkArea()
    {
        Exception? failure = null;

        // Window is a WPF DispatcherObject and requires STA; the test host is
        // MTA. Nothing is shown, so this does not touch the desktop.
        var thread = new Thread(() =>
        {
            try
            {
                var workArea = SystemParameters.WorkArea;
                if (workArea.Width <= 0 || workArea.Height <= 0)
                {
                    return;
                }

                var window = new Window();
                WindowSizing.Apply(window);

                Assert.True(window.Width <= workArea.Width);
                Assert.True(window.Height <= workArea.Height);
                Assert.InRange(window.Left, workArea.Left, workArea.Right - window.Width);
                Assert.InRange(window.Top, workArea.Top, workArea.Bottom - window.Height);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
