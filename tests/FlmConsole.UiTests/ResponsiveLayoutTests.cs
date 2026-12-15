using System.Windows;
using System.Windows.Controls;
using FlmConsole.App.Controls;

namespace FlmConsole.UiTests;

/// <summary>
/// WPF has no AdaptiveTrigger, so the page layouts share these two panels.
/// The breakpoints are verified here instead of depending on a window being on
/// screen at a particular DPI.
/// </summary>
public class ResponsiveLayoutTests
{
    [Fact]
    public void ResponsiveColumns_StacksBelowTheBreakpoint() => RunOnSta(() =>
    {
        var panel = new ResponsiveColumns { Breakpoint = 760, Gap = 12 };
        var first = new Border();
        var second = new Border();
        panel.Children.Add(first);
        panel.Children.Add(second);

        panel.Measure(new Size(600, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 600, panel.DesiredSize.Height));

        var a = (FrameworkElement)first;
        var b = (FrameworkElement)second;
        Assert.Equal(600, a.ActualWidth, 0);
        Assert.Equal(0, a.TranslatePoint(new Point(0, 0), panel).Y, 0);
        Assert.True(b.TranslatePoint(new Point(0, 0), panel).Y >
                    a.TranslatePoint(new Point(0, 0), panel).Y);
    });

    [Fact]
    public void ResponsiveColumns_UsesWeightsOnWideScreens() => RunOnSta(() =>
    {
        var panel = new ResponsiveColumns
        {
            Breakpoint = 820,
            Gap = 14,
            FirstWeight = 2,
            SecondWeight = 1,
        };
        panel.Children.Add(new Border());
        panel.Children.Add(new Border());

        panel.Measure(new Size(1200, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 1200, panel.DesiredSize.Height));

        var first = (UIElement)panel.Children[0];
        var second = (UIElement)panel.Children[1];
        var a = (FrameworkElement)first;
        var b = (FrameworkElement)second;
        Assert.InRange(a.ActualWidth, 789, 792);
        Assert.InRange(b.ActualWidth, 394, 397);
        Assert.Equal(0, a.TranslatePoint(new Point(0, 0), panel).Y, 0);
        Assert.Equal(0, b.TranslatePoint(new Point(0, 0), panel).Y, 0);
    });

    [Fact]
    public void ResponsiveGrid_ReducesColumnsInsteadOfClipping() => RunOnSta(() =>
    {
        var panel = new ResponsiveGrid { MinItemWidth = 220, Gap = 10 };
        for (var i = 0; i < 4; i++)
        {
            panel.Children.Add(new Border());
        }

        panel.Measure(new Size(600, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 600, panel.DesiredSize.Height));

        var first = (FrameworkElement)panel.Children[0];
        var fourth = (FrameworkElement)panel.Children[3];
        Assert.Equal(2, (int)Math.Round((panel.ActualWidth + 10) / (first.ActualWidth + 10)));
        Assert.True(fourth.TranslatePoint(new Point(0, 0), panel).Y >
                    first.TranslatePoint(new Point(0, 0), panel).Y);
    });

    [Fact]
    public void ResponsiveGrid_KeepsTheCardWidthInAPartialLastRow() => RunOnSta(() =>
    {
        var panel = new ResponsiveGrid { MinItemWidth = 220, Gap = 10 };
        for (var i = 0; i < 4; i++)
        {
            panel.Children.Add(new Border());
        }

        // 800 DIP fits three 260-wide cells, so the fourth card wraps alone.
        panel.Measure(new Size(800, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 800, panel.DesiredSize.Height));

        var first = (FrameworkElement)panel.Children[0];
        var last = (FrameworkElement)panel.Children[3];
        Assert.Equal(first.ActualWidth, last.ActualWidth, 0);
        Assert.True(last.TranslatePoint(new Point(last.ActualWidth, 0), panel).X < 800);
    });

    [Fact]
    public void ResponsiveGrid_FirstItemWeight_KeepsRowInsideWidthAndWrapsAtZero() => RunOnSta(() =>
    {
        var panel = new ResponsiveGrid
        {
            MinItemWidth = 230,
            Gap = 6,
            FirstItemWeight = 5,
        };
        for (var i = 0; i < 4; i++)
        {
            panel.Children.Add(new Border { Height = 20 });
        }

        // 780 fits three 230-wide cells (usable 768): 5:1:1 gives the first
        // cell 548.57 and each following cell 109.71.
        panel.Measure(new Size(780, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 780, panel.DesiredSize.Height));

        var first = (FrameworkElement)panel.Children[0];
        var second = (FrameworkElement)panel.Children[1];
        var third = (FrameworkElement)panel.Children[2];
        var wrapped = (FrameworkElement)panel.Children[3];

        Assert.Equal(548.571, first.ActualWidth, 1);
        Assert.Equal(109.714, second.ActualWidth, 1);
        Assert.Equal(109.714, third.ActualWidth, 1);

        var secondX = second.TranslatePoint(new Point(0, 0), panel).X;
        Assert.Equal(first.ActualWidth + 6, secondX, 1);

        var thirdRight = third.TranslatePoint(new Point(third.ActualWidth, 0), panel).X;
        Assert.True(thirdRight <= 780 + 0.5, $"行总宽超出面板：{thirdRight}");
        Assert.Equal(548.571 + 6 + 109.714 + 6, third.TranslatePoint(new Point(0, 0), panel).X, 1);

        // The fourth child wraps to a new row: column 0 must start at x = 0 and
        // keep the non-first cell width rather than inheriting the first weight.
        Assert.Equal(0, wrapped.TranslatePoint(new Point(0, 0), panel).X, 0);
        Assert.True(wrapped.TranslatePoint(new Point(0, 0), panel).Y > 0);
        Assert.Equal(109.714, wrapped.ActualWidth, 1);
    });

    [Fact]
    public void ResponsiveGrid_FirstItemWeight_TwoColumnsWrapWithoutOffset() => RunOnSta(() =>
    {
        var panel = new ResponsiveGrid
        {
            MinItemWidth = 230,
            Gap = 6,
            FirstItemWeight = 5,
        };
        for (var i = 0; i < 3; i++)
        {
            panel.Children.Add(new Border { Height = 20 });
        }

        // 500 fits two cells: usable 494 -> first 411.67, other 82.33.
        panel.Measure(new Size(500, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 500, panel.DesiredSize.Height));

        var first = (FrameworkElement)panel.Children[0];
        var second = (FrameworkElement)panel.Children[1];
        var wrapped = (FrameworkElement)panel.Children[2];

        Assert.Equal(411.667, first.ActualWidth, 1);
        Assert.Equal(82.333, second.ActualWidth, 1);
        Assert.Equal(411.667 + 6, second.TranslatePoint(new Point(0, 0), panel).X, 1);
        Assert.True(
            second.TranslatePoint(new Point(second.ActualWidth, 0), panel).X <= 500 + 0.5,
            "首项权重不能把行撑出面板");

        Assert.Equal(0, wrapped.TranslatePoint(new Point(0, 0), panel).X, 0);
        Assert.True(wrapped.TranslatePoint(new Point(0, 0), panel).Y > 0);
        Assert.Equal(82.333, wrapped.ActualWidth, 1);
    });

    [Fact]
    public void ResponsiveGrid_FirstItemWeight_DefaultWeightStillEven() => RunOnSta(() =>
    {
        var panel = new ResponsiveGrid { MinItemWidth = 220, Gap = 10 };
        for (var i = 0; i < 3; i++)
        {
            panel.Children.Add(new Border { Height = 10 });
        }

        panel.Measure(new Size(700, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 700, panel.DesiredSize.Height));

        var first = (FrameworkElement)panel.Children[0];
        var second = (FrameworkElement)panel.Children[1];
        var third = (FrameworkElement)panel.Children[2];

        Assert.Equal((700 - 20) / 3d, first.ActualWidth, 1);
        Assert.Equal(first.ActualWidth, second.ActualWidth, 1);
        Assert.Equal(first.ActualWidth, third.ActualWidth, 1);
        Assert.Equal(first.ActualWidth + 10, second.TranslatePoint(new Point(0, 0), panel).X, 1);
    });

    [Fact]
    public void ResponsiveColumns_SingleVisibleChildTakesFullWidth() => RunOnSta(() =>
    {
        var panel = new ResponsiveColumns { Breakpoint = 760, Gap = 14, FirstWeight = 2, SecondWeight = 1 };
        var first = new Border { Height = 20 };
        var hidden = new Border { Height = 20, Visibility = Visibility.Collapsed };
        panel.Children.Add(first);
        panel.Children.Add(hidden);

        panel.Measure(new Size(1200, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 1200, panel.DesiredSize.Height));

        Assert.Equal(1200, ((FrameworkElement)first).ActualWidth, 0);
        Assert.Equal(0, ((FrameworkElement)first).TranslatePoint(new Point(0, 0), panel).X, 0);
    });

    [Fact]
    public void ResponsiveColumns_InfiniteWidthDoesNotCollapse() => RunOnSta(() =>
    {
        var panel = new ResponsiveColumns { Breakpoint = 100, Gap = 14 };
        var first = new Border { Width = 100, Height = 20 };
        var second = new Border { Width = 80, Height = 20 };
        panel.Children.Add(first);
        panel.Children.Add(second);

        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.Equal(100 + 14 + 80, panel.DesiredSize.Width, 1);

        var desired = panel.DesiredSize;
        panel.Arrange(new Rect(0, 0, desired.Width, desired.Height));
        Assert.True(first.ActualWidth > 0, "无限宽度下不能塌成 0 宽");
        Assert.True(second.ActualWidth > 0, "无限宽度下不能塌成 0 宽");
    });

    [Fact]
    public void AutoFillPanel_SkipsCollapsedChildrenAndSurvivesInfiniteWidth() => RunOnSta(() =>
    {
        var panel = new AutoFillPanel { MinItemWidth = 200, Gap = 10 };
        var first = new Border { Height = 20 };
        var hidden = new Border { Height = 20, Visibility = Visibility.Collapsed };
        var last = new Border { Height = 20 };
        panel.Children.Add(first);
        panel.Children.Add(hidden);
        panel.Children.Add(last);

        panel.Measure(new Size(500, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 500, panel.DesiredSize.Height));

        // Two visible children fit two columns: (500 - 10) / 2 = 245 each.
        Assert.Equal(245, ((FrameworkElement)first).ActualWidth, 0);
        Assert.Equal(245, ((FrameworkElement)last).ActualWidth, 0);
        Assert.Equal(255, ((FrameworkElement)last).TranslatePoint(new Point(0, 0), panel).X, 0);
        Assert.Equal(0, ((FrameworkElement)hidden).ActualWidth, 0);

        var infinite = new AutoFillPanel { MinItemWidth = 200, Gap = 10 };
        infinite.Children.Add(new Border { Height = 20 });
        infinite.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(infinite.DesiredSize.Width > 0, "无限宽度下不能塌成 0 宽");
        Assert.Equal(200, infinite.DesiredSize.Width, 0);
    });

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
