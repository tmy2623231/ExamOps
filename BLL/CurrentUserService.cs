using System.Security.Claims;
using ExamOps.DAL.Repositories;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;

namespace ExamOps.BLL;

public sealed record AuditRequestInfo(string? TraceId, string? IpAddress, string? UserAgent);

public interface IUserPrincipalAccessor
{
    ClaimsPrincipal? CurrentPrincipal { get; }
    Task<ClaimsPrincipal?> ResolvePrincipalAsync();
    AuditRequestInfo GetRequestInfo();
}

public interface ICurrentUser
{
    long? Id { get; }
    string? DisplayName { get; }
    string? Username { get; }
    bool IsAuthenticated { get; }
    bool MustChangePassword { get; }
    Task LoadAsync();
    bool HasPermission(string permission);
    bool HasAnyPermission(params string[] permissions);
    bool HasRole(string roleCode);
    IReadOnlyList<RoleAssignmentData> Roles { get; }
    IReadOnlyList<DepartmentAccessData> Departments { get; }
    AuditContext GetAuditContext();
}

public sealed class CurrentUserService : ICurrentUser
{
    private readonly Func<long, Task<CurrentUserData?>> _getData;
    private readonly IUserPrincipalAccessor _principalAccessor;
    private CurrentUserData? _data;
    private Task? _loadTask;

    public CurrentUserService(AccessRepository repository, IUserPrincipalAccessor principalAccessor)
        : this(userId => repository.GetAsync(userId), principalAccessor)
    {
    }

    internal CurrentUserService(Func<long, Task<CurrentUserData?>> getData, IUserPrincipalAccessor principalAccessor)
    {
        _getData = getData;
        _principalAccessor = principalAccessor;
    }

    public long? Id => long.TryParse(_principalAccessor.CurrentPrincipal?.FindFirstValue("examops_user_id"), out var id) ? id : null;
    public string? DisplayName => _data?.DisplayName ?? _principalAccessor.CurrentPrincipal?.FindFirstValue(ClaimTypes.Name);
    public string? Username => _data?.Username ?? _principalAccessor.CurrentPrincipal?.FindFirstValue(ClaimTypes.NameIdentifier);
    public bool IsAuthenticated => Id.HasValue;
    public bool MustChangePassword => _data?.MustChangePassword ?? false;
    public IReadOnlyList<RoleAssignmentData> Roles => _data?.Roles ?? [];
    public IReadOnlyList<DepartmentAccessData> Departments => _data?.Departments ?? [];

    public async Task LoadAsync()
    {
        if (_loadTask is not null)
        {
            await _loadTask;
            return;
        }

        var loadTask = LoadCoreAsync();
        _loadTask = loadTask;
        try
        {
            await loadTask;
        }
        finally
        {
            if (ReferenceEquals(_loadTask, loadTask)) _loadTask = null;
        }
    }

    private async Task LoadCoreAsync()
    {
        var principal = await _principalAccessor.ResolvePrincipalAsync();
        if (!long.TryParse(principal?.FindFirstValue("examops_user_id"), out var userId))
        {
            _data = null;
            return;
        }
        var data = await _getData(userId);
        _data = data?.Status == "Active"
            ? data
            : data is null ? null : data with { Permissions = [], Roles = [], Departments = [] };
    }

    public bool HasPermission(string permission)
    {
        if (_data is null) throw new InvalidOperationException("CurrentUser.LoadAsync must be called first.");
        return _data.Permissions.Contains(permission, StringComparer.Ordinal);
    }

    public bool HasAnyPermission(params string[] permissions)
    {
        if (_data is null) throw new InvalidOperationException("CurrentUser.LoadAsync must be called first.");
        return permissions.Any(_data.Permissions.Contains);
    }

    public bool HasRole(string roleCode)
    {
        if (_data is null) throw new InvalidOperationException("CurrentUser.LoadAsync must be called first.");
        return _data.Roles.Any(x => x.Code == roleCode);
    }

    public AuditContext GetAuditContext()
    {
        var info = _principalAccessor.GetRequestInfo();
        return new AuditContext(Id, string.Join(",", _data?.Roles.Select(x => x.Code) ?? []),
            info.TraceId, info.IpAddress, info.UserAgent);
    }
}
