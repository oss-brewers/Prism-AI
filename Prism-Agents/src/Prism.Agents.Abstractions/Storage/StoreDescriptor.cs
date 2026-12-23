namespace Prism.Agents.Storage;

/// <summary>What a store says of itself (design 03, section 4): an identifier, and whether what it holds survives the process. The core
/// decides from the descriptor, never from the store's type.</summary>
/// <param name="Id">The store's identifier, such as <c>in-memory</c> or <c>postgresql</c>.</param>
/// <param name="Durable">Whether what the store holds survives the process.</param>
public sealed record StoreDescriptor(string Id, bool Durable);
