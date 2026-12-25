using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;
