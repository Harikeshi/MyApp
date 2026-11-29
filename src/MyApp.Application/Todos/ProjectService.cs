using MyApp.Application.Abstractions;
using MyApp.Application.Common;
using MyApp.Domain.Todos;

namespace MyApp.Application.Todos;

public class ProjectService(
    IProjectRepository projects,
    IUserDirectory users,
    ITasksUnitOfWork unitOfWork,
    ICurrentUser user,
    TimeProvider clock)
{
    private const string UnknownUser = "Пользователь";
    private const int MinSearchLength = 2;
    private const int SearchLimit = 10;

    /// <summary>Проекты, в которых пользователь владелец или ответственный.</summary>
    public async Task<IReadOnlyList<ProjectResponse>> ListAsync(CancellationToken ct)
    {
        var list = await projects.ListVisibleAsync(user.Id, ct);
        var names = await NamesAsync(list, ct);
        return list.Select(p => ToResponse(p, names)).ToList();
    }

    public async Task<Outcome<ProjectResponse>> CreateAsync(
        string name, IReadOnlyCollection<string> memberIds, CancellationToken ct)
    {
        var members = await ValidMembersAsync(memberIds, ct);
        if (members is null) return Outcome<ProjectResponse>.Invalid("Некоторые ответственные не найдены.");

        var project = new Project(user.Id, name, clock.GetUtcNow().UtcDateTime);
        project.SetMembers(members);

        projects.Add(project);
        await unitOfWork.SaveChangesAsync(ct);

        return Outcome<ProjectResponse>.Ok(await ToResponseAsync(project, ct));
    }

    /// <summary>Название и ответственные. Только владелец.</summary>
    public async Task<Outcome<ProjectResponse>> UpdateAsync(
        int id, string name, IReadOnlyCollection<string> memberIds, CancellationToken ct)
    {
        var project = await projects.FindVisibleAsync(id, user.Id, ct);
        if (project is null) return Outcome<ProjectResponse>.NotFound();
        if (project.OwnerId != user.Id)
            return Outcome<ProjectResponse>.Forbidden("Менять проект может только его владелец.");

        var members = await ValidMembersAsync(memberIds, ct);
        if (members is null) return Outcome<ProjectResponse>.Invalid("Некоторые ответственные не найдены.");

        project.Rename(name);
        project.SetMembers(members);
        await unitOfWork.SaveChangesAsync(ct);

        return Outcome<ProjectResponse>.Ok(await ToResponseAsync(project, ct));
    }

    /// <summary>Удаляет проект вместе с его задачами (внешний ключ Todos.ProjectId ... ON DELETE CASCADE). Только владелец.</summary>
    public async Task<Outcome<bool>> DeleteAsync(int id, CancellationToken ct)
    {
        var project = await projects.FindVisibleAsync(id, user.Id, ct);
        if (project is null) return Outcome<bool>.NotFound();
        if (project.OwnerId != user.Id)
            return Outcome<bool>.Forbidden("Удалить проект может только его владелец.");

        projects.Remove(project);
        await unitOfWork.SaveChangesAsync(ct);
        return Outcome<bool>.Ok(true);
    }

    // ---------- разделы (branches) проекта ----------
    // Разделы создаёт и меняет владелец проекта; задачи в разделы кладёт любой участник (см. TodoService).

    public async Task<Outcome<ProjectResponse>> AddBranchAsync(int projectId, string name, CancellationToken ct)
    {
        var (project, failure) = await OwnedProjectAsync(projectId, ct);
        if (project is null) return failure!.Value;

        if (project.Branches.Count >= Project.MaxBranches)
            return Outcome<ProjectResponse>.Invalid($"В проекте не может быть больше {Project.MaxBranches} разделов.");

        project.AddBranch(name);
        await unitOfWork.SaveChangesAsync(ct);
        return Outcome<ProjectResponse>.Ok(await ToResponseAsync(project, ct));
    }

    public async Task<Outcome<ProjectResponse>> RenameBranchAsync(int projectId, int branchId, string name, CancellationToken ct)
    {
        var (project, failure) = await OwnedProjectAsync(projectId, ct);
        if (project is null) return failure!.Value;
        if (!project.RenameBranch(branchId, name)) return Outcome<ProjectResponse>.NotFound();

        await unitOfWork.SaveChangesAsync(ct);
        return Outcome<ProjectResponse>.Ok(await ToResponseAsync(project, ct));
    }

    /// <summary>Задачи удаляемого раздела остаются в проекте, без раздела.</summary>
    public async Task<Outcome<ProjectResponse>> DeleteBranchAsync(int projectId, int branchId, CancellationToken ct)
    {
        var (project, failure) = await OwnedProjectAsync(projectId, ct);
        if (project is null) return failure!.Value;
        if (!project.RemoveBranch(branchId)) return Outcome<ProjectResponse>.NotFound();

        await unitOfWork.SaveChangesAsync(ct);
        return Outcome<ProjectResponse>.Ok(await ToResponseAsync(project, ct));
    }

    private async Task<(Project? Project, Outcome<ProjectResponse>? Failure)> OwnedProjectAsync(int projectId, CancellationToken ct)
    {
        var project = await projects.FindVisibleAsync(projectId, user.Id, ct);
        if (project is null) return (null, Outcome<ProjectResponse>.NotFound());
        if (project.OwnerId != user.Id)
            return (null, Outcome<ProjectResponse>.Forbidden("Менять разделы может только владелец проекта."));
        return (project, null);
    }

    /// <summary>Поиск пользователей для списка ответственных (себя в результатах нет).</summary>
    public async Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string? query, CancellationToken ct)
    {
        var q = query?.Trim() ?? "";
        if (q.Length < MinSearchLength) return [];

        var found = await users.SearchAsync(q.Length > 100 ? q[..100] : q, SearchLimit + 1, ct);
        return found.Where(u => u.Id != user.Id).Take(SearchLimit).ToList();
    }

    /// <summary>Список ответственных без повторов и без себя; null, если какого-то пользователя не существует.</summary>
    private async Task<List<string>?> ValidMembersAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var wanted = ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Where(id => id != user.Id)
            .Distinct()
            .ToList();
        if (wanted.Count == 0) return wanted;
        if (wanted.Count > Project.MaxMembers) return null;

        var existing = await users.ExistingIdsAsync(wanted, ct);
        return wanted.All(existing.Contains) ? wanted : null;
    }

    private async Task<IReadOnlyDictionary<string, string>> NamesAsync(IEnumerable<Project> list, CancellationToken ct)
    {
        var ids = list.SelectMany(p => p.Members.Select(m => m.UserId).Append(p.OwnerId)).Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<string, string>() : await users.GetNamesAsync(ids, ct);
    }

    private async Task<ProjectResponse> ToResponseAsync(Project p, CancellationToken ct) =>
        ToResponse(p, await NamesAsync([p], ct));

    private ProjectResponse ToResponse(Project p, IReadOnlyDictionary<string, string> names) => new(
        p.Id,
        p.Name,
        p.OwnerId,
        names.GetValueOrDefault(p.OwnerId, UnknownUser),
        p.OwnerId == user.Id,
        p.Members
            .Select(m => new UserInfo(m.UserId, names.GetValueOrDefault(m.UserId, UnknownUser)))
            .OrderBy(m => m.Name)
            .ToList(),
        p.Branches
            .OrderBy(b => b.SortOrder).ThenBy(b => b.Id)
            .Select(b => new BranchResponse(b.Id, b.Name))
            .ToList());
}
