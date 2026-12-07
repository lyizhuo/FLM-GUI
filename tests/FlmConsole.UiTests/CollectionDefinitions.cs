namespace FlmConsole.UiTests;

/// <summary>
/// Groups tests that talk to one live flm server. FLM runs one generation at a
/// time on the NPU, so parallel requests queue up and can trip timeouts; this
/// collection makes them run one after another.
/// </summary>
[CollectionDefinition("live-server")]
public class LiveServerCollection : ICollectionFixture<LiveServerFixture>
{
}

/// <summary>
/// Placeholder so the collection has a fixture; the real checks create their
/// own short-lived clients instead of holding shared state.
/// </summary>
public sealed class LiveServerFixture
{
}
