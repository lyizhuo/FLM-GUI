using FlaUI.Core.AutomationElements;

namespace FlmConsole.UiTests;

/// <summary>
/// Drives the real window: navigation, page content, and interaction flow.
/// </summary>
[Collection("ui")]
public class ShellUiTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _fixture;

    public ShellUiTests(AppFixture fixture)
    {
        _fixture = fixture;
        _fixture.Start();
    }

    [Fact]
    public void Window_ShowsProductTitle()
    {
        Assert.Equal("FLM Console", _fixture.Window.Title);
    }

    [Fact]
    public void Navigation_HasAllSevenPages()
    {
        string[] expected =
        [
            "总览", "模型库", "语音转写", "对话",
            "服务与 API", "存储与路径", "设置",
        ];

        foreach (var label in expected)
        {
            Assert.True(_fixture.FindNavigationButton(label) is not null, $"导航项缺失：{label}");
        }
    }

    [Theory]
    [InlineData("模型库", "模型库")]
    [InlineData("语音转写", "语音转写")]
    [InlineData("对话", "对话")]
    [InlineData("存储与路径", "存储与路径")]
    [InlineData("设置", "设置")]
    public void Navigation_SwitchesPageHeading(string navLabel, string expectedHeading)
    {
        var button = _fixture.FindNavigationButton(navLabel);
        Assert.NotNull(button);
        button!.Click();

        // The page heading in the top bar carries the page name.
        AppFixture.WaitUntil(
            () => _fixture.FindAllByName(expectedHeading).Length > 0,
            TimeSpan.FromSeconds(10),
            $"切换到“{navLabel}”后未找到标题“{expectedHeading}”");
    }

    [Fact]
    public void ModelsPage_ListsCatalogEntries()
    {
        var nav = _fixture.FindNavigationButton("模型库");
        Assert.NotNull(nav);
        nav!.Click();

        // Cards render one model tag each as a monospace TextBlock. Some tag
        // appears with a colon, which is unique to model cards in this view.
        AppFixture.WaitUntil(
            () => _fixture.Window.FindAllDescendants()
                .Any(e => e.ControlType == FlaUI.Core.Definitions.ControlType.Text
                          && e.Name.Contains(':')
                          && e.Name.Length > 3
                          && e.Name.Length < 48),
            TimeSpan.FromSeconds(25),
            "模型库未渲染任何模型卡片");
    }

    [Fact]
    public void ModelsPage_HasGroupingAndSearch()
    {
        var nav = _fixture.FindNavigationButton("模型库");
        nav!.Click();

        AppFixture.WaitUntil(
            () => _fixture.FindByName("按功能") is not null && _fixture.FindByName("按厂商") is not null,
            TimeSpan.FromSeconds(15),
            "模型库缺少分组切换");

        // The refresh control is icon-only, so it is found by its automation name.
        var refresh = _fixture.Window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))
            .FirstOrDefault(b => b.Properties.HelpText.ValueOrDefault == "刷新目录");
        Assert.True(refresh is not null, "缺少刷新目录按钮");
    }

    [Fact]
    public void AsrPage_ShowsStreamingNotice()
    {
        var nav = _fixture.FindNavigationButton("语音转写");
        nav!.Click();

        AppFixture.WaitUntil(
            () => _fixture.Window.FindAllDescendants()
                .Any(e => e.ControlType == FlaUI.Core.Definitions.ControlType.Text
                          && e.Name.Contains("R2T2", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15),
            "语音转写页缺少流式说明");
    }

    [Fact]
    public void ChatPage_HasSamplingParametersButton()
    {
        var nav = _fixture.FindNavigationButton("对话");
        nav!.Click();

        AppFixture.WaitUntil(
            () => _fixture.FindByName("采样参数") is not null,
            TimeSpan.FromSeconds(15),
            "对话页缺少采样参数入口");
    }

    [Fact]
    public void SettingsPage_ShowsInstalledVersion()
    {
        var nav = _fixture.FindNavigationButton("设置");
        nav!.Click();

        // The page loads the version from flm asynchronously.
        AppFixture.WaitUntil(
            () => _fixture.Window.FindAllDescendants()
                .Any(e => e.ControlType == FlaUI.Core.Definitions.ControlType.Text
                          && e.Name.StartsWith('v') && e.Name.Length > 4 && char.IsDigit(e.Name[1])),
            TimeSpan.FromSeconds(20),
            "设置页未显示 FLM 版本");
    }

    [Fact]
    public void SettingsPage_HasUpdateCheck()
    {
        var nav = _fixture.FindNavigationButton("设置");
        nav!.Click();

        AppFixture.WaitUntil(
            () => _fixture.FindByName("检查更新") is not null,
            TimeSpan.FromSeconds(15),
            "设置页缺少检查更新按钮");
    }
}
