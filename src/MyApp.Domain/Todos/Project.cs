namespace MyApp.Domain.Todos;

/// <summary>Проект: владелец, название и ответственные (участники). В проект входят задачи.</summary>
public class Project
{
    public const int MaxNameLength = 100;
    public const int MaxMembers = 50;
    public const int MaxBranches = 50;

    private readonly List<ProjectMember> _members = [];
    private readonly List<Branch> _branches = [];

    private Project() { }                       // для EF Core

    public Project(string ownerId, string name, DateTime createdAtUtc)
    {
        OwnerId = ownerId;
        Name = NormalizeName(name);
        CreatedAt = createdAtUtc;
    }

    public int Id { get; private set; }
    public string OwnerId { get; private set; } = "";
    public string Name { get; private set; } = "";
    public DateTime CreatedAt { get; private set; }

    /// <summary>Ответственные (без владельца).</summary>
    public IReadOnlyCollection<ProjectMember> Members => _members;

    /// <summary>Разделы проекта по порядку.</summary>
    public IReadOnlyCollection<Branch> Branches => _branches;

    /// <summary>Владелец или ответственный: такой пользователь видит проект и его задачи.</summary>
    public bool IsParticipant(string userId) => OwnerId == userId || _members.Any(m => m.UserId == userId);

    public void Rename(string name) => Name = NormalizeName(name);

    public bool HasBranch(int branchId) => _branches.Any(b => b.Id == branchId);

    public Branch AddBranch(string name)
    {
        if (_branches.Count >= MaxBranches)
            throw new InvalidOperationException($"В проекте не может быть больше {MaxBranches} разделов");

        var branch = new Branch(name, _branches.Count == 0 ? 0 : _branches.Max(b => b.SortOrder) + 1);
        _branches.Add(branch);
        return branch;
    }

    /// <summary>false — такого раздела в проекте нет.</summary>
    public bool RenameBranch(int branchId, string name)
    {
        var branch = _branches.FirstOrDefault(b => b.Id == branchId);
        branch?.Rename(name);
        return branch is not null;
    }

    /// <summary>Задачи удалённого раздела остаются в проекте без раздела (так настроен внешний ключ).</summary>
    public bool RemoveBranch(int branchId) => _branches.RemoveAll(b => b.Id == branchId) > 0;

    /// <summary>Заменяет список ответственных. Владелец и повторы отбрасываются.</summary>
    public void SetMembers(IEnumerable<string> userIds)
    {
        var wanted = userIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && id != OwnerId)
            .Select(id => id.Trim())
            .ToHashSet();
        if (wanted.Count > MaxMembers)
            throw new ArgumentException($"В проекте не может быть больше {MaxMembers} ответственных", nameof(userIds));

        _members.RemoveAll(m => !wanted.Contains(m.UserId));
        foreach (var id in wanted)
            if (_members.All(m => m.UserId != id))
                _members.Add(new ProjectMember(id));
    }

    private static string NormalizeName(string? name)
    {
        var n = name?.Trim() ?? "";
        if (n.Length < 1 || n.Length > MaxNameLength)
            throw new ArgumentException(
                $"Название проекта должно содержать от 1 до {MaxNameLength} символов", nameof(name));
        return n;
    }
}

public class ProjectMember
{
    private ProjectMember() { }                 // для EF Core

    public ProjectMember(string userId) => UserId = userId;

    public int ProjectId { get; private set; }
    public string UserId { get; private set; } = "";
}
