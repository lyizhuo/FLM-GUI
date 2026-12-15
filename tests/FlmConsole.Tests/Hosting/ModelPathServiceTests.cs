using FlmConsole.Core.Hosting;

namespace FlmConsole.Tests.Hosting;

public class ModelPathServiceTests
{
    private static ModelPathService CreateService() => new(NullLogger<ModelPathService>.Instance);

    [Fact]
    public void DefaultPath_IsDotFlmUnderTheUserProfile()
    {
        // Must stay in sync with FLM's own fallback: SHGetFolderPath(CSIDL_PROFILE) + "\.flm".
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".flm");

        Assert.Equal(expected, CreateService().DefaultPath);
    }

    [Fact]
    public void NormalizeEnvironmentValue_TreatsWhitespaceAsUnset()
    {
        Assert.Null(ModelPathService.NormalizeEnvironmentValue(null));
        Assert.Null(ModelPathService.NormalizeEnvironmentValue(string.Empty));
        Assert.Null(ModelPathService.NormalizeEnvironmentValue("   "));
        Assert.Null(ModelPathService.NormalizeEnvironmentValue("\t \r\n"));
    }

    [Fact]
    public void NormalizeEnvironmentValue_TrimsSurroundingWhitespace()
    {
        var path = Path.Combine(Path.GetTempPath(), "flm-models");

        Assert.Equal(path, ModelPathService.NormalizeEnvironmentValue("  " + path + "  "));
        Assert.Equal(path, ModelPathService.NormalizeEnvironmentValue(path));
    }

    [Fact]
    public void NormalizePath_TrimsInputAndReturnsFullPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "flm-path-test");
        var expected = Path.GetFullPath(Path.Combine(root, ".flm"));

        Assert.Equal(expected, ModelPathService.NormalizePath("  " + Path.Combine(root, ".flm") + "  "));
        Assert.Equal(
            expected + Path.DirectorySeparatorChar,
            ModelPathService.NormalizePath(expected + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void NormalizePath_RejectsModelsFolderInsideDotFlm()
    {
        var root = Path.Combine(Path.GetTempPath(), "flm-path-test");
        var models = Path.Combine(root, ".flm", "models");

        var exception = Assert.Throws<ModelPathException>(() => ModelPathService.NormalizePath(models));

        // Callers that only know InvalidOperationException can still show it.
        Assert.IsAssignableFrom<InvalidOperationException>(exception);
        Assert.Contains("models", exception.Message);
        Assert.Contains(".flm", exception.Message);
        Assert.Contains("父目录", exception.Message);
    }

    [Fact]
    public void NormalizePath_RejectsModelsFolderCaseInsensitivelyAndWithTrailingSeparator()
    {
        var root = Path.Combine(Path.GetTempPath(), "flm-path-test");
        var models = Path.Combine(root, ".FLM", "MODELS") + Path.DirectorySeparatorChar;

        Assert.Throws<ModelPathException>(() => ModelPathService.NormalizePath(models));
    }

    [Fact]
    public void NormalizePath_AllowsModelsFolderUnderOtherParents()
    {
        var root = Path.Combine(Path.GetTempPath(), "flm-path-test");

        // A base directory may legitimately be called "models" as long as its
        // parent is not .flm; FLM appends its own "models" below the base.
        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "models")),
            ModelPathService.NormalizePath(Path.Combine(root, "models")));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "datasets", "models")),
            ModelPathService.NormalizePath(Path.Combine(root, "datasets", "models")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizePath_RejectsEmptyInput(string path)
    {
        Assert.Throws<ModelPathException>(() => ModelPathService.NormalizePath(path));
    }

    [Fact]
    public void NormalizePath_WrapsInvalidPathCharacters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Raw ArgumentException would escape StorageViewModel's error handling.
        Assert.Throws<ModelPathException>(() => ModelPathService.NormalizePath("C:\\bad\0path"));
    }

    [Fact]
    public void IsModelsFolderOfDefault_OnlyMatchesTheDotFlmModelsFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "flm-path-test");

        Assert.True(ModelPathService.IsModelsFolderOfDefault(Path.Combine(root, ".flm", "models")));
        Assert.True(ModelPathService.IsModelsFolderOfDefault(
            Path.Combine(root, ".flm", "models") + Path.DirectorySeparatorChar));
        Assert.False(ModelPathService.IsModelsFolderOfDefault(Path.Combine(root, "models")));
        Assert.False(ModelPathService.IsModelsFolderOfDefault(Path.Combine(root, ".flm")));
        Assert.False(ModelPathService.IsModelsFolderOfDefault(Path.Combine(root, ".flm", "models-old")));
    }

    [Fact]
    public async Task SetPathAsync_RejectsTheModelsFolderBeforeTouchingTheFilesystem()
    {
        var service = CreateService();
        var models = Path.Combine(
            Path.GetTempPath(),
            "flm-path-test-" + Guid.NewGuid().ToString("N"),
            ".flm",
            "models");

        // Validation runs before the directory-exists check, so the caller gets
        // the fix suggestion rather than "目录不存在", and the registry is untouched.
        await Assert.ThrowsAsync<ModelPathException>(() => service.SetPathAsync(models));
    }

    [Fact]
    public async Task SetPathAsync_ReportsMissingDirectory()
    {
        var service = CreateService();
        var missing = Path.Combine(
            Path.GetTempPath(),
            "flm-missing-" + Guid.NewGuid().ToString("N"),
            "nope");

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => service.SetPathAsync(missing));
    }

    [Fact]
    public async Task SetPathAsync_HonoursCancellationBeforeValidating()
    {
        var service = CreateService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var task = service.SetPathAsync(Path.Combine(Path.GetTempPath(), "flm-any"), cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task ClearPathAsync_HonoursCancellationWithoutTouchingTheRegistry()
    {
        var service = CreateService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var task = service.ClearPathAsync(cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
