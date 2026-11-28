using System;
using System.Collections.Generic;

namespace llamaStarter;

public class AppConfig
{
    public string ServerPath { get; set; } = string.Empty;
    public string SelectedSetId { get; set; } = string.Empty;
    public List<InstanceSet> Sets { get; set; } = new();

    // Legacy fallback for backward compatibility with previous flat config format
    public List<InstanceConfig>? Instances { get; set; }
}

public class InstanceSet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Default Set";
    public List<InstanceConfig> Instances { get; set; } = new();
}

public class InstanceConfig
{
    public int Id { get; set; }
    public string ModelPath { get; set; } = string.Empty;
    public string Port { get; set; } = "8080";
    public string Ctx { get; set; } = "4096";
    public string Ngl { get; set; } = "99";
    public string MmprojPath { get; set; } = string.Empty;
    public string ExtraArgs { get; set; } = string.Empty;
}