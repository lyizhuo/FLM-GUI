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
            iconLeft: 2480, iconTop: 1512,
            iconRight: 2512, iconBottom: 1544,
            menuWidth: 260, menuHeight: 180,
            Monitor, BottomTaskbarWork);

        Assert.Equal(2252, placement.X);
        Assert.Equal(1324, placement.Y);
        Assert.True(placement.Y + 180 <= BottomTaskbarWork.Bottom,
            "菜单底部必须位于任务栏上方");
    }

    [Fact]
    public void BottomTaskbar_ClampsToTheRightEdge()
    {
        var placement = TrayMenuPositioner.ComputePosition(
            iconLeft: 2520, iconTop: 1512,
            iconRight: 2552, iconBottom: 1544,
            menuWidth: 260, menuHeight: 180,
            Monitor, BottomTaskbarWork);

        Assert.Equal(2292, placement.X);
        Assert.True(placement.X + 260 <= Monitor.Right);
    }

    [Fact]
    public void RightTaskbar_OpensToTheLeftOfTheTaskbar()
    {
        var monitor = new TrayMenuPositioner.ScreenRect(0, 0, 2560, 1600);
        var work = new TrayMenuPositioner.ScreenRect(0, 0, 2480, 1600);

        var placement = TrayMenuPositioner.ComputePosition(
            iconLeft: 2480, iconTop: 1450,
            iconRight: 2512, iconBottom: 1482,
            menuWidth: 260, menuHeight: 180,
            monitor, work);

        Assert.Equal(2212, placement.X);
        Assert.Equal(1270, placement.Y);
        Assert.True(placement.X + 260 <= work.Right,
            "菜单右边界必须位于右侧任务栏左侧");
    }

    [Fact]
    public void AutoHideTaskbar_OpensAboveTheCursor()
    {
        var placement = TrayMenuPositioner.ComputePosition(
            iconLeft: 2480, iconTop: 1512,
            iconRight: 2512, iconBottom: 1544,
            menuWidth: 260, menuHeight: 180,
            Monitor, Monitor);

        Assert.Equal(2252, placement.X);
        Assert.Equal(1324, placement.Y);
        Assert.True(placement.Y + 180 <= 1512);
    }

    [Fact]
    public void BottomTaskbar_AnchorsToTheTrayButtonRect()
    {
        var placement = TrayMenuPositioner.ComputePosition(
            iconLeft: 2480, iconTop: 1504,
            iconRight: 2544, iconBottom: 1600,
            menuWidth: 260, menuHeight: 180,
            Monitor, BottomTaskbarWork);

        Assert.Equal(2544, placement.X + 260);
        Assert.Equal(1504 - 8, placement.Y + 180);
        Assert.True(placement.Y >= BottomTaskbarWork.Top);
    }

    [Fact]
    public void OverflowTrayIcon_OpensAboveTheIconRatherThanTheTaskbar()
    {
        // Windows 11 overflow flyout: the tray button is well above the
        // taskbar top, so anchoring to work.Bottom would leave a gap.
        var placement = TrayMenuPositioner.ComputePosition(
            iconLeft: 2480, iconTop: 1100,
            iconRight: 2544, iconBottom: 1196,
            menuWidth: 260, menuHeight: 180,
            Monitor, BottomTaskbarWork);

        Assert.Equal(2544, placement.X + 260);
        Assert.Equal(1100 - 8, placement.Y + 180);
    }

    [Fact]
    public void BottomTaskbar_RealTrayButtonRect_OpensAtTheIcon()
    {
        // Probe on this machine: Shell_NotifyIconGetRect returned
        // left=1918 top=1504 right=1982 bottom=1600 on a 2560x1600 desktop.
        var placement = TrayMenuPositioner.ComputePosition(
            iconLeft: 1918, iconTop: 1504,
            iconRight: 1982, iconBottom: 1600,
            menuWidth: 238, menuHeight: 132,
            Monitor, BottomTaskbarWork);

        Assert.Equal(1982, placement.X + 238);
        Assert.Equal(1504 - 8, placement.Y + 132);
        Assert.True(placement.Y + 132 <= BottomTaskbarWork.Bottom);
    }
}
