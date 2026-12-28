using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Domain;

/// <summary>A setting's value for the whole platform.</summary>
internal sealed class PlatformSetting(string key, string value, DateTimeOffset updatedAt)
{
    public string Key { get; private set; } = key;

    /// <summary>The value, as JSON text.</summary>
    public string Value { get; private set; } = value;

    public DateTimeOffset UpdatedAt { get; private set; } = updatedAt;

    public void Change(string value, DateTimeOffset now)
    {
        Value = value;
        UpdatedAt = now;
    }
}

/// <summary>A setting's value for one workspace, which wins over the platform's.</summary>
internal sealed class WorkspaceSetting(TenantId tenantId, string key, string value, DateTimeOffset updatedAt) : ITenantOwned
{
    public TenantId TenantId { get; private set; } = tenantId;

    public string Key { get; private set; } = key;

    /// <summary>The value, as JSON text.</summary>
    public string Value { get; private set; } = value;

    public DateTimeOffset UpdatedAt { get; private set; } = updatedAt;

    public void Change(string value, DateTimeOffset now)
    {
        Value = value;
        UpdatedAt = now;
    }
}

/// <summary>Where an operation stands.</summary>
internal enum OperationStatus
{
    Running,
    Succeeded,
    Failed,
}

/// <summary>A long-running operation of a workspace, which a client follows until it ends.</summary>
internal sealed class Operation : ITenantOwned
{
    public Operation(Guid id, string kind, string? resource, UserId? createdBy, DateTimeOffset now)
    {
        Id = id;
        Kind = kind;
        Resource = resource;
        CreatedBy = createdBy;
        CreatedAt = now;
        UpdatedAt = now;
    }

    private Operation()
    {
        Kind = string.Empty;
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public string Kind { get; private set; }

    public OperationStatus Status { get; private set; }

    public int Progress { get; private set; }

    public string? Message { get; private set; }

    public string? Resource { get; private set; }

    /// <summary>The result, as JSON text, once it has succeeded.</summary>
    public string? Result { get; private set; }

    public string? ErrorCode { get; private set; }

    public string? ErrorMessage { get; private set; }

    public UserId? CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Records progress; an operation that has ended does not move again.</summary>
    public void Report(int percent, string? message, DateTimeOffset now)
    {
        if (Status == OperationStatus.Running)
        {
            Progress = Math.Clamp(percent, Progress, 100);
            Message = message ?? Message;
            UpdatedAt = now;
        }
    }

    /// <summary>Records progress with the result so far, which an operation that resumes reads back; an operation that has ended does not move again.</summary>
    public void Record(string? result, int percent, string? message, DateTimeOffset now)
    {
        if (Status == OperationStatus.Running)
        {
            Result = result;
            Report(percent, message, now);
        }
    }

    public void Complete(string? result, DateTimeOffset now)
    {
        if (Status == OperationStatus.Running)
        {
            Status = OperationStatus.Succeeded;
            Progress = 100;
            Result = result;
            UpdatedAt = now;
        }
    }

    public void Fail(Error error, DateTimeOffset now)
    {
        if (Status == OperationStatus.Running)
        {
            Status = OperationStatus.Failed;
            ErrorCode = error.Code;
            ErrorMessage = error.Message;
            UpdatedAt = now;
        }
    }
}
