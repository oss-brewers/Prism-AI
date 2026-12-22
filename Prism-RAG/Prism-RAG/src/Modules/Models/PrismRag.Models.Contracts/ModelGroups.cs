namespace PrismRag.Models.Contracts;

/// <summary>
/// A model group of the workspace (FR-MOD-013): an ordered list of chat models used as a failover chain. A call goes to
/// the first member; when it is unavailable, limiting calls or too slow before its answer begins, the next is tried.
/// </summary>
/// <param name="Id">The group's id.</param>
/// <param name="Name">Its name, unique in the workspace.</param>
/// <param name="Reference">The reference that names it wherever a model is named, <c>name@workspace@group</c>.</param>
/// <param name="Description">What it is for, if anything is said.</param>
/// <param name="Members">The members' references, <c>model@instance@provider</c>, in the order they are tried.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it was last changed.</param>
public sealed record ModelGroupResponse(Guid Id, string Name, string Reference, string? Description, IReadOnlyList<string> Members, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A new model group.</summary>
/// <param name="Name">Its name: 1 to 100 characters, without <c>@</c>.</param>
/// <param name="Members">Its members, in the order they are tried: one to ten chat models of the workspace's instances.</param>
/// <param name="Description">What it is for.</param>
public sealed record CreateModelGroupRequest(string Name, IReadOnlyList<string> Members, string? Description = null);

/// <summary>A change to a model group; what is left out is kept, and members given replace the old ones in their order.</summary>
/// <param name="Name">A new name.</param>
/// <param name="Description">A new description.</param>
/// <param name="Members">The members in their new order.</param>
public sealed record UpdateModelGroupRequest(string? Name = null, string? Description = null, IReadOnlyList<string>? Members = null);

/// <summary>A member to add to a model group.</summary>
/// <param name="Model">The model, <c>model@instance@provider</c>.</param>
/// <param name="Position">Where it goes, from 0 for the first; at the end when not given.</param>
public sealed record AddModelGroupMemberRequest(string Model, int? Position = null);

/// <summary>What is left on the account of a provider instance (FR-MOD-015), where its provider says.</summary>
/// <param name="Supported">False when the provider has no way to tell, so that the balance is not shown.</param>
/// <param name="Amount">The amount left, when the provider said.</param>
/// <param name="Currency">The ISO 4217 code of its currency, or the provider's name for its credits.</param>
public sealed record AccountBalanceResponse(bool Supported, decimal? Amount = null, string? Currency = null);

/// <summary>Documents to rank against a query with a rerank model of the workspace (FR-MOD-018).</summary>
/// <param name="Model">The model, <c>model@instance@provider</c>.</param>
/// <param name="Query">The query.</param>
/// <param name="Documents">The documents, one to fifty, none of them empty.</param>
/// <param name="TopN">Return only the best this many.</param>
public sealed record PlaygroundRerankRequest(string Model, string Query, IReadOnlyList<string> Documents, int? TopN = null);

/// <summary>How relevant one document of a test rerank is.</summary>
/// <param name="Index">Its position in the request.</param>
/// <param name="Document">Its text.</param>
/// <param name="Score">Its relevance, from 0 to 1.</param>
public sealed record PlaygroundRerankScore(int Index, string Document, double Score);

/// <summary>The documents of a test rerank, the most relevant first, and what the call used.</summary>
/// <param name="Model">The model that ranked them.</param>
/// <param name="Results">The documents and their scores, best first.</param>
/// <param name="Usage">What the call used: its duration; a reranker reports no tokens.</param>
public sealed record PlaygroundRerankResponse(string Model, IReadOnlyList<PlaygroundRerankScore> Results, PlaygroundUsage Usage);
