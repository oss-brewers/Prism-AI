namespace Prism.Agents;

/// <summary>The settings of the stores, under <c>Prism:Agents:Stores</c> (design 02, section 11).</summary>
public sealed class StoresOptions
{
    /// <summary>The in-memory stores (<c>Prism:Agents:Stores:InMemory</c>).</summary>
    public InMemoryStoreOptions InMemory { get; set; } = new();
}
