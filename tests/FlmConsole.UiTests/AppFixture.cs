using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace FlmConsole.UiTests;

/// <summary>
/// Launches the real application once per test class and exposes its window.
/// </summary>
public sealed class AppFixture : IDisposable
{
    private Application? _app;
    private UIA3Automation? _automation;

    public Window Window { get; private set; } = null!;

    public UIA3Automation Automation => _automation
        ?? throw new InvalidOperationException("Fixture is not started");

    public void Start()
    {
        var exe = ResolveExecutable();
        _automation = new UIA3Automation();
        _app = Application.Launch(exe);

        // Wait for the window to exist, then for the shell to finish wiring up.
        Window = _app.GetMainWindow(_automation, TimeSpan.FromSeconds(30))
                 ?? throw new InvalidOperationException("主窗口未出现");

        WaitUntil(() => FindNavigationButton("模型库") is not null, TimeSpan.FromSeconds(20));
    }

    /// <summary>Finds a navigation rail button by its label.</summary>
    public AutomationElement? FindNavigationButton(string label)
    {
        // Nav buttons host a Grid with an icon and a label TextBlock; match on the
        // descendant text so the icon font does not interfere.
        return Window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .FirstOrDefault(b => b.FindAllDescendants()
                .Any(t => t.ControlType == ControlType.Text && t.Name == label));
    }

    /// <summary>Finds an element whose automation name equals <paramref name="name"/>.</summary>
    public AutomationElement? FindByName(string name) =>
        Window.FindFirstDescendant(cf => cf.ByName(name));

    /// <summary>Finds all elements with the given automation name.</summary>
    public AutomationElement[] FindAllByName(string name) =>
        Window.FindAllDescendants(cf => cf.ByName(name));

    public AutomationElement? FindByAutomationId(string automationId) =>
        Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));

    public static void WaitUntil(Func<bool> condition, TimeSpan timeout, string? message = null)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(120);
        }

        throw new TimeoutException(message ?? $"条件在 {timeout.TotalSeconds:0}s 内未满足");
    }

    public void Dispose()
    {
        try
        {
            if (_app is { HasExited: false })
            {
                _app.Close();
                if (!_app.WaitWhileMainHandleIsMissing(TimeSpan.FromSeconds(5)))
                {
                    _app.Kill();
                }
            }
        }
        catch (Exception)
        {
            // The app may already be gone; nothing to do.
        }
        finally
        {
            _automation?.Dispose();
            _app?.Dispose();
        }
    }

    private static string ResolveExecutable()
    {
        // Walk up from the test binaries to the repository root, then into the app.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FlmConsole.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            throw new InvalidOperationException("找不到仓库根目录（FlmConsole.sln）");
        }

        var candidates = new[]
        {
            Path.Combine(dir.FullName, "src", "FlmConsole.App", "bin", "Debug", "net10.0-windows", "FlmConsole.exe"),
            Path.Combine(dir.FullName, "src", "FlmConsole.App", "bin", "Release", "net10.0-windows", "FlmConsole.exe"),
        };

        var exe = candidates.FirstOrDefault(File.Exists);
        return exe ?? throw new InvalidOperationException(
            "找不到 FlmConsole.exe，请先构建解决方案：dotnet build");
    }
}
