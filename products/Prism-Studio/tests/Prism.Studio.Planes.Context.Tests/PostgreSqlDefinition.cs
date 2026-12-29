using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;
