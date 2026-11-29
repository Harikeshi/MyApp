namespace MyApp.Domain.Todos;

/// <summary>Раздел (branch) проекта: в проекте задачи группируются по разделам. Раздел принадлежит проекту.</summary>
public class Branch
{
    public const int MaxNameLength = 100;

    private Branch() { }                        // для EF Core

    public Branch(string name, int sortOrder)
    {
        Name = NormalizeName(name);
        SortOrder = sortOrder;
    }

    public int Id { get; private set; }
    public int ProjectId { get; private set; }
    public string Name { get; private set; } = "";

    /// <summary>Порядок разделов в проекте (по возрастанию).</summary>
    public int SortOrder { get; private set; }

    public void Rename(string name) => Name = NormalizeName(name);

    private static string NormalizeName(string? name)
    {
        var n = name?.Trim() ?? "";
        if (n.Length < 1 || n.Length > MaxNameLength)
            throw new ArgumentException(
                $"Название раздела должно содержать от 1 до {MaxNameLength} символов", nameof(name));
        return n;
    }
}
