using FlmConsole.App.Controls;

namespace FlmConsole.UiTests;

/// <summary>
/// The tray menu must open upward from the taskbar, not down into the corner.
/// Coordinates here are physical pixels, matching GetWindowRect/SetWindowPos.
/// </summary>
public class TrayMenuPositionerTests
{
    // 2560x1600 at 200%; the 96px taskbar leaves a 1504px work area. This is
    // the exact geometry where the menu used to land in the screen corner.
    private static readonly TrayMenuPositioner.ScreenRect Monitor = new(0, 0, 2560, 1600);
    private static readonly TrayMenuPositioner.ScreenRect BottomTaskbarWork = new(0, 0, 2560, 1504);

    [Fact]
    public void BottomTaskbar_OpensAboveTheTaskbar()
    {
        var placement = TrayMenuPositioner.ComputePosition(
            cursorX: 2510, cursorY: 1560,
            menuWidth: 260, menuHeight: 180,
            Monitor, BottomTaskbarWork);

        Assert.Equal(2262, placement.X);
        Assert.Equal(1316, placement.Y);
        Assert.True(placement.Y + 180 <= BottomTaskbarWork.Bottom,
            "菜单底部必须位于任务栏上方");
    }

    [Fact]
    public void BottomTaskbar_ClampsToTheRightEdge()
    {
        var placement = TrayMenuPositioner.ComputePosition(
            cursorX: 2555, cursorY: 1560,
            menuWidth: 260, menuHeight: 180,
            Monitor, BottomTaskbarWork);

        Assert.Equal(2300, placement.X);
        Assert.True(placement.X + 260 <= Monitor.Right);
    }

    [Fact]
    public void RightTaskbar_OpensToTheLeftOfTheTaskbar()
    {
        var monitor = new TrayMenuPositioner.ScreenRect(0, 0, 2560, 1600);
        var work = new TrayMenuPositioner.ScreenRect(0, 0, 2480, 1600);

        var placement = TrayMenuPositioner.ComputePosition(
            cursorX: 2510, cursorY: 1500,
            menuWidth: 260, menuHeight: 180,
            monitor, work);

        Assert.Equal(2212, placement.X);
        Assert.Equal(1332, placement.Y);
        Assert.True(placement.X + 260 <= work.Right,
            "菜单右边界必须位于右侧任务栏左侧");
    }

    [Fact]
    public void AutoHideTaskbar_OpensAboveTheCursor()
    {
        var placement = TrayMenuPositioner.ComputePosition(
            cursorX: 2510, cursorY: 1560,
            menuWidth: 260, menuHeight: 180,
            Monitor, Monitor);

        Assert.Equal(2262, placement.X);
        Assert.Equal(1372, placement.Y);
        Assert.True(placement.Y + 180 <= 1560);
    }
}
