using System.Collections.Generic;

namespace LTools.Config;

/// <summary><c>configs/actiongroups.json</c>：用户自管的动作组（动作引用列表）。</summary>
public sealed class ActionGroupFile
{
    public int SchemaVersion { get; set; } = ConfigBundle.SchemaVersion;

    /// <summary>动作组列表；列表顺序就是管理页显示顺序。</summary>
    public List<ActionGroupDto> Groups { get; set; } = new();
}

/// <summary>一个动作组：只存动作 Id 引用，不存动作本体；有序、去重、无嵌套。</summary>
public sealed class ActionGroupDto
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>动作 Id 列表（顺序即组内顺序；同一动作最多出现一次）。</summary>
    public List<string> ActionIds { get; set; } = new();

    public string CreatedAt { get; set; } = "";

    public string UpdatedAt { get; set; } = "";

    public ActionGroupDto Clone() => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        ActionIds = new List<string>(ActionIds ?? new List<string>()),
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}
