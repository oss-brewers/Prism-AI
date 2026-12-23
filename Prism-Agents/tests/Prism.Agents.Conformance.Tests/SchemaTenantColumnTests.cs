using System.Reflection;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-1.3: every record a store interface returns carries its tenant (TEN-1). The SQL half, a <c>tenant_id</c> column on every
/// tenant-owned table, is WP-3.1.</summary>
[Trait("Category", "Unit")]
public sealed class SchemaTenantColumnTests
{
    // Values the store returns that are not rows: wrappers of a read, results of a write, and the tenant's quota limits, which a call reads for
    // the tenant it names.
    private static readonly Type[] NotRows = [typeof(StepJournalView), typeof(RunAdmission), typeof(SessionAppendResult), typeof(AuditVerification), typeof(StoreDescriptor), typeof(QuotaLimit)];

    public static TheoryData<Type> Rows()
    {
        var stores = typeof(IRunStore).Assembly.GetExportedTypes().Where(t => t.IsInterface && t.Namespace == "Prism.Agents.Storage");
        var rows = new HashSet<Type>();
        foreach (var method in stores.SelectMany(s => s.GetMethods()).Where(m => !m.IsSpecialName))
        {
            foreach (var type in Unwrap(method.ReturnType))
            {
                rows.Add(type);
            }
        }

        // A row's lists of rows, such as a step's calls, and the step inside a journal view.
        rows.Add(typeof(StepRecord));
        foreach (var row in rows.ToList())
        {
            foreach (var property in row.GetProperties())
            {
                rows.UnionWith(Unwrap(property.PropertyType).Where(t => t.Namespace == "Prism.Agents.Storage" && t.Name.EndsWith("View", StringComparison.Ordinal)));
            }
        }

        var data = new TheoryData<Type>();
        foreach (var row in rows.Where(r => !NotRows.Contains(r)).OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            data.Add(row);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void Every_record_of_a_store_interface_carries_a_TenantId(Type row) =>
        row.GetProperties().Should().Contain(p => p.PropertyType == typeof(TenantId), $"{row.Name} is a record of a tenant-owned store (TEN-1)");

    [Fact]
    public void The_records_found_include_every_kind_of_row()
    {
        var rows = Rows().Select(r => r.Data.Name).ToList();
        rows.Should().Contain(["RunRecord", "StepRecord", "ToolCallView", "SessionRecord", "StoredMessage", "TenantRecord", "TenantSettingsVersion", "AuditRecord", "FileRecord"]);
    }

    private static IEnumerable<Type> Unwrap(Type type)
    {
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(ValueTask<>) || definition == typeof(Task<>) || definition == typeof(IAsyncEnumerable<>) || definition == typeof(Page<>)
                || definition == typeof(IReadOnlyList<>) || definition == typeof(Nullable<>))
            {
                return type.GetGenericArguments().SelectMany(Unwrap);
            }
        }

        return type.Namespace == "Prism.Agents.Storage" && !type.IsEnum && type.IsClass ? [type] : [];
    }
}
