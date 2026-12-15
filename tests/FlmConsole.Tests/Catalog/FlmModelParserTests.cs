using FlmConsole.Core.Catalog;
using FlmConsole.Core.Models;

namespace FlmConsole.Tests.Catalog;

public class FlmModelParserTests
{
    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "flm-list-real.json");

    private static string LoadRealPayload() => File.ReadAllText(FixturePath);

    [Fact]
    public void ParseList_RealFixture_ReturnsEveryModel()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        // The captured v1.0.14 listing held 78 entries on this machine.
        Assert.Equal(78, models.Count);
        Assert.All(models, m => Assert.False(string.IsNullOrWhiteSpace(m.Tag)));
    }

    [Fact]
    public void ParseList_RealFixture_TagsAreUnique()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var duplicate = models.GroupBy(m => m.Tag, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);

        Assert.Null(duplicate);
    }

    [Fact]
    public void ParseList_RealFixture_MarksInstalledModels()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var installed = models.Where(m => m.IsInstalled).ToList();

        // Exactly one package was on disk when the fixture was captured.
        Assert.Single(installed);
        Assert.True(installed[0].IsSpeechRecognition);
    }

    [Fact]
    public void ParseList_RealFixture_WhisperIsAsrButNotStreaming()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var whisper = models.Single(m => m.Family == "whisper-v3");

        Assert.Equal(FlmModelKind.Asr, whisper.Kind);
        Assert.True(whisper.IsSpeechRecognition);
        // The catalog labels Whisper "realtime-transcription", but the server
        // only streams for the Qwen3-ASR engine, so this must stay false.
        Assert.False(whisper.SupportsStreamingTranscription);
        Assert.True(whisper.HasLabel("realtime-transcription"));
    }

    [Fact]
    public void ParseList_RealFixture_GptOssIsLlmWithReasoning()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var gptOss = models.First(m => m.Family == "gpt-oss");

        Assert.Equal(FlmModelKind.Llm, gptOss.Kind);
        Assert.False(gptOss.IsVision);
        Assert.Equal("OpenAI", gptOss.Lab);
    }

    [Fact]
    public void ParseList_RealFixture_GemmaIsVlmEvenWhenAudioCapable()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var gemma = models.First(m => m.Family.StartsWith("gemma4", StringComparison.OrdinalIgnoreCase)
                                      && m.IsSpeechRecognition);

        // A multimodal Gemma answers chat as well as audio, so it is not ASR-only.
        Assert.Equal(FlmModelKind.Vlm, gemma.Kind);
        Assert.True(gemma.IsVision);
    }

    [Fact]
    public void ParseList_RealFixture_NemotronLabIsNvidiaNotGoogle()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var nemotron = models.FirstOrDefault(m => m.Tag.StartsWith("nemotron", StringComparison.OrdinalIgnoreCase));

        if (nemotron is not null)
        {
            // Nemotron reuses Google's gemma4e engine; the tag prefix must win.
            Assert.Equal("NVIDIA", nemotron.Lab);
        }
    }

    [Fact]
    public void ParseList_RealFixture_EmbeddingModelIsEmbeddingKind()
    {
        var models = FlmModelParser.ParseList(LoadRealPayload());

        var embed = models.FirstOrDefault(m => m.Tag.StartsWith("embed-", StringComparison.OrdinalIgnoreCase));

        if (embed is not null)
        {
            Assert.Equal(FlmModelKind.Embedding, embed.Kind);
        }
    }

    [Fact]
    public void ParseList_MalformedInput_ReturnsEmptyInsteadOfThrowing()
    {
        Assert.Empty(FlmModelParser.ParseList(""));
        Assert.Empty(FlmModelParser.ParseList("   "));
        Assert.Empty(FlmModelParser.ParseList("not json at all"));
        Assert.Empty(FlmModelParser.ParseList("{\"models\": ["));
    }

    [Fact]
    public void ParseList_SkipsWarningsBeforeJsonBody()
    {
        var payload = LoadRealPayload();
        var withWarning = "[FLM] Warning: version check timed out\n" + payload;

        var models = FlmModelParser.ParseList(withWarning);

        Assert.Equal(78, models.Count);
    }

    [Fact]
    public void ParseList_EmptyModelArray_ReturnsEmpty()
    {
        Assert.Empty(FlmModelParser.ParseList("""{"models": []}"""));
    }

    [Fact]
    public void ParseList_TrailingLogLinesAfterJson_StillParses()
    {
        var withTrailing = LoadRealPayload() + "\n[FLM] update check timed out\n";

        var models = FlmModelParser.ParseList(withTrailing);

        Assert.Equal(78, models.Count);
    }

    [Fact]
    public void ParseList_WarningWithBracesAroundJson_StillParses()
    {
        var payload = "[FLM] Warning: {\"x\":1} ignored\n" + LoadRealPayload() + "\n[FLM] done\n";

        var models = FlmModelParser.ParseList(payload);

        Assert.Equal(78, models.Count);
    }

    [Fact]
    public void ParseList_NullModelEntry_IsSkipped()
    {
        const string payload = """
            {"models":[null,{"model":"qwen3:0.6b","name":"qwen3:0.6b","details":{"family":"qwen3"}},null]}
            """;

        var models = FlmModelParser.ParseList(payload);

        var model = Assert.Single(models);
        Assert.Equal("qwen3:0.6b", model.Tag);
    }

    [Fact]
    public void ParseList_BracesInsideStrings_DoNotBreakMatching()
    {
        const string payload = """{"models":[{"model":"weird:1b","name":"a } b","details":{"family":"x } y"}}]} trailing log""";

        var models = FlmModelParser.ParseList(payload);

        var model = Assert.Single(models);
        Assert.Equal("weird:1b", model.Tag);
        Assert.Equal("a } b", model.Name);
    }
}

public class ModelLabTests
{
    [Theory]
    [InlineData("qwen3.5:4b", "qwen3.5", "Alibaba")]
    [InlineData("llama3.2:1b", "llama3", "Meta")]
    [InlineData("gemma3:4b", "gemma3", "Google")]
    [InlineData("gpt-oss:20b", "gpt-oss", "OpenAI")]
    [InlineData("phi4-mini-it:4b", "phi4", "Microsoft")]
    [InlineData("lfm2:1.2b", "lfm2", "Liquid AI")]
    [InlineData("deepseek-r1:8b", "deepseek-r1", "DeepSeek")]
    [InlineData("r2t2:1.7b", "r2t2", "NetEase Youdao")]
    [InlineData("d3:mini", "d3", "FastFlowLM")]
    [InlineData("embed-gemma:300m", "embed-gemma", "Google")]
    public void Resolve_KnownModels_ReturnsExpectedLab(string tag, string family, string expected)
    {
        Assert.Equal(expected, ModelLab.Resolve(tag, family));
    }

    [Fact]
    public void Resolve_NemotronReusingGemmaEngine_IsNvidia()
    {
        // The family says gemma4e (Google's engine) but the model is NVIDIA's.
        Assert.Equal("NVIDIA", ModelLab.Resolve("nemotron3.5-bolt:e4b", "gemma4e"));
    }

    [Fact]
    public void Resolve_UnknownModel_IsOther()
    {
        Assert.Equal("Other", ModelLab.Resolve("mystery:1b", "mystery-family"));
    }
}
